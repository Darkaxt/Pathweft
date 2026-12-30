use super::*;

#[tokio::test]
async fn server_stat_interval_persists_through_engine_maintenance() {
    let dir = tempfile::tempdir().expect("server-stat output directory");
    let path = dir.path().join("server-stat.json");
    let mut ctx = test_ctx(false);
    ctx.server_stat_man = Arc::new(ServerStatMan::new());
    ctx.server_stat_man
        .update_with_protocol("interval.example", "http", 1024, false);
    ctx.server_stat_save_path = Some(path.clone());
    ctx.server_stat_save_interval = Some(Duration::from_secs(60));
    ctx.server_stat_next_save = Some(Instant::now() - Duration::from_secs(1));

    run_deadline_maintenance(&mut ctx, &mut []).await;

    let content = tokio::fs::read_to_string(&path)
        .await
        .expect("server-stat interval must write its configured output");
    assert!(content.contains("interval.example"));
    assert!(
        ctx.server_stat_next_save
            .is_some_and(|deadline| deadline > Instant::now()),
        "server-stat interval must schedule its next save"
    );
}

#[tokio::test]
async fn server_stat_timeout_controls_stale_cleanup() {
    let dir = tempfile::tempdir().expect("server-stat input directory");
    let path = dir.path().join("stale-server-stat.json");
    let file = crate::selector::server_stat_man::ServerStatFile {
        version: "1.0".to_string(),
        saved_at: 1,
        servers: vec![crate::selector::server_stat::ServerStatSnapshot {
            host: "stale.example".to_string(),
            protocol: "http".to_string(),
            download_speed: 1,
            single_connection_avg_speed: 1,
            multi_connection_avg_speed: 0,
            last_updated: 1,
            status: 0,
            counter: 1,
            last_error_time: None,
            last_error_code: 0,
            consecutive_failures: 0,
        }],
    };
    tokio::fs::write(&path, serde_json::to_vec(&file).unwrap())
        .await
        .expect("write stale server-stat fixture");

    let mut ctx = test_ctx(false);
    ctx.server_stat_man = Arc::new(ServerStatMan::new());
    ctx.server_stat_man
        .load_from_file_async(&path)
        .await
        .expect("load stale server-stat fixture");
    ctx.server_stat_max_age = Some(Duration::from_secs(1));
    assert_eq!(ctx.server_stat_man.count(), 1);

    run_event_cleanup(&ctx).await;

    assert_eq!(
        ctx.server_stat_man.count(),
        0,
        "configured server-stat timeout must remove stale entries"
    );
}

#[tokio::test]
async fn inactivity_timeout_uses_max_tries_and_keeps_explicit_stops_terminal() {
    let ctx = test_ctx(false);
    let mut opts = crate::request::request_group::RequestGroupOptions::default();
    opts.max_tries = 2;
    let group = crate::request::request_group::RequestGroup::with_options(
        GroupId::new(8211),
        vec!["http://example.test/file.bin".to_string()],
        opts,
    );
    group.set_completed_length(512);
    let gid = ctx.group_man.add_group(group);
    ctx.group_man.fill_from_reserver();
    let active = ctx.group_man.find_group(gid).expect("active group");
    active.recover().inc_commands();

    // First stall: within max_tries (1 < 2), so it requeues as Waiting with partial progress intact.
    assert!(ctx.group_man.timeout_group(gid));
    let (tx, mut rx) = mpsc::unbounded_channel();
    tx.send((
        gid,
        1,
        TaskResult::Failed(Aria2Error::DownloadFailed("Download halted".to_string())),
    ))
    .unwrap();
    process_task_completions(&ctx, &mut rx, &mut Vec::new(), &mut HashSet::new()).await;

    assert_eq!(active.recover().status(), DownloadStatus::Waiting);
    assert!(!active.recover().is_halt_requested());
    assert_eq!(active.recover().completed_length(), 512);

    // Payload arrives before the next stall -> consecutive no-progress counter resets!
    active.recover().mark_active();
    active.recover().set_completed_length(1024);
    active.recover().inc_commands();
    assert!(ctx.group_man.timeout_group(gid));
    tx.send((
        gid,
        2,
        TaskResult::Failed(Aria2Error::DownloadFailed("Download halted".to_string())),
    ))
    .unwrap();
    process_task_completions(&ctx, &mut rx, &mut Vec::new(), &mut HashSet::new()).await;
    assert_eq!(
        active.recover().status(),
        DownloadStatus::Waiting,
        "stalls separated by payload progress must reset the retry counter"
    );

    // Next stall WITHOUT new payload: exhausts max_tries (2 >= 2), so it ends as timed out.
    active.recover().mark_active();
    active.recover().inc_commands();
    assert!(ctx.group_man.timeout_group(gid));
    tx.send((
        gid,
        3,
        TaskResult::Failed(Aria2Error::DownloadFailed("Download halted".to_string())),
    ))
    .unwrap();
    process_task_completions(&ctx, &mut rx, &mut Vec::new(), &mut HashSet::new()).await;
    assert!(matches!(
        active.recover().status(),
        DownloadStatus::Error(_)
    ));

    // max_tries = 0 never ends on inactivity timeout.
    let mut opts0 = crate::request::request_group::RequestGroupOptions::default();
    opts0.max_tries = 0;
    let group0 = crate::request::request_group::RequestGroup::with_options(
        GroupId::new(8210),
        vec!["http://example.test/unlimited.bin".to_string()],
        opts0,
    );
    let gid0 = ctx.group_man.add_group(group0);
    ctx.group_man.fill_from_reserver();
    let active0 = ctx.group_man.find_group(gid0).expect("active group0");
    for gen in 10..14 {
        active0.recover().mark_active();
        active0.recover().inc_commands();
        assert!(ctx.group_man.timeout_group(gid0));
        tx.send((
            gid0,
            gen,
            TaskResult::Failed(Aria2Error::DownloadFailed("Download halted".to_string())),
        ))
        .unwrap();
        process_task_completions(&ctx, &mut rx, &mut Vec::new(), &mut HashSet::new()).await;
        assert_eq!(active0.recover().status(), DownloadStatus::Waiting);
    }

    // Explicit user stop is not overwritten by timeout_group and stays terminal.
    let mut opts2 = crate::request::request_group::RequestGroupOptions::default();
    opts2.max_tries = 5;
    let group2 = crate::request::request_group::RequestGroup::with_options(
        GroupId::new(8212),
        vec!["http://example.test/file2.bin".to_string()],
        opts2,
    );
    let gid2 = ctx.group_man.add_group(group2);
    ctx.group_man.fill_from_reserver();
    let active2 = ctx.group_man.find_group(gid2).expect("active group2");
    active2.recover().inc_commands();
    active2.recover().request_halt(HaltReason::UserRequest);
    assert!(!ctx.group_man.timeout_group(gid2));
    tx.send((
        gid2,
        3,
        TaskResult::Failed(Aria2Error::DownloadFailed("Download halted".to_string())),
    ))
    .unwrap();
    process_task_completions(&ctx, &mut rx, &mut Vec::new(), &mut HashSet::new()).await;
    assert_eq!(active2.recover().status(), DownloadStatus::Removed);
}
