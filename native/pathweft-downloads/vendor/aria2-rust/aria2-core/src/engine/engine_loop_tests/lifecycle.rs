use super::*;

#[tokio::test]
async fn graceful_halt_exits_even_in_keep_alive_mode() {
    // Regression: `halt_requested` used to be write-only, so the exit
    // condition `(all_done && !keep_alive) || force_halt` could never fire
    // under `--enable-rpc` and `aria2.shutdown` hung forever.
    let (tx, rx) = crate::engine::engine_command::channel();
    let (_sd_tx, sd_rx) = tokio::sync::oneshot::channel();

    tx.send(EngineCommand::HaltAll {
        reason: HaltReason::ShutdownSignal,
    })
    .unwrap();

    run_until_exit(test_ctx(true), rx, sd_rx, Duration::from_secs(5)).await;
}

#[tokio::test]
async fn force_halt_exits_in_keep_alive_mode() {
    let (tx, rx) = crate::engine::engine_command::channel();
    let (_sd_tx, sd_rx) = tokio::sync::oneshot::channel();

    tx.send(EngineCommand::ForceHaltAll {
        reason: HaltReason::ShutdownSignal,
    })
    .unwrap();

    run_until_exit(test_ctx(true), rx, sd_rx, Duration::from_secs(5)).await;
}

#[tokio::test]
async fn force_halt_removes_reserved_groups_before_exit() {
    let ctx = test_ctx(true);
    let gid = ctx
        .group_man
        .add_group(
            vec!["http://example.com/queued-before-force-halt.bin".to_string()],
            DownloadOptions::default(),
        )
        .unwrap();
    let group_man = Arc::clone(&ctx.group_man);

    let (tx, rx) = crate::engine::engine_command::channel();
    let (_sd_tx, sd_rx) = tokio::sync::oneshot::channel();
    tx.send(EngineCommand::ForceHaltAll {
        reason: HaltReason::ShutdownSignal,
    })
    .unwrap();

    run_until_exit(ctx, rx, sd_rx, Duration::from_secs(5)).await;

    assert_eq!(group_man.count(), 0, "force halt must remove queued groups");
    assert!(group_man.find_group(gid).is_none());
    assert_eq!(group_man.stopped_results_len(), 1);
    let result = group_man
        .find_stopped_result(&gid.to_hex_string())
        .expect("queued force-halted group should have a stopped result");
    assert_eq!(result.status, DownloadStatus::Removed);
    assert_eq!(result.code, DownloadResultCode::Removed);
}

#[tokio::test]
async fn force_halt_wakes_file_allocation_waiter_before_protocol_timeout() {
    use crate::filesystem::file_allocation::AllocationStrategy;
    use crate::filesystem::file_allocation_man::enqueue_path;
    use tokio::sync::oneshot;

    let mut ctx = test_ctx(true);
    let file_alloc_man = Arc::new(tokio::sync::RwLock::new(FileAllocationMan::new()));
    ctx.file_alloc_man = Arc::clone(&file_alloc_man);
    let gid = GroupId::new(703);
    let path = std::env::temp_dir().join(format!(
        "aria2-force-halt-allocation-{}",
        std::process::id()
    ));
    let (done_tx, done_rx) = oneshot::channel();
    let allocation_task = tokio::spawn({
        let file_alloc_man = Arc::clone(&file_alloc_man);
        async move {
            let result = enqueue_path(
                &file_alloc_man,
                &path,
                4096,
                AllocationStrategy::Trunc,
                false,
                gid.value(),
            )
            .await;
            let _ = done_tx.send(result.is_err());
        }
    });

    tokio::time::timeout(Duration::from_secs(1), async {
        loop {
            if file_alloc_man.read().await.is_queued_gid(gid.value()) {
                break;
            }
            tokio::task::yield_now().await;
        }
    })
    .await
    .expect("allocation waiter should enter the queue");

    let (cmd_tx, mut cmd_rx) = crate::engine::engine_command::channel();
    cmd_tx
        .send(EngineCommand::ForceHaltAll {
            reason: HaltReason::ShutdownSignal,
        })
        .unwrap();
    let (completion_tx, _completion_rx) = mpsc::unbounded_channel();
    let mut running_downloads = vec![(
        gid,
        RunningDownload {
            _handle: allocation_task,
            shutdown: Some(CancellationToken::new()),
            generation: 1,
            last_activity: Instant::now(),
            timeout: None,
        },
    )];
    let mut halt_requested = false;
    let mut force_halt_requested = false;

    tokio::time::timeout(
        Duration::from_millis(500),
        process_engine_commands(
            &mut ctx,
            &mut cmd_rx,
            &mut running_downloads,
            &mut halt_requested,
            &mut force_halt_requested,
            &completion_tx,
        ),
    )
    .await
    .expect("force halt must wake allocation waiters before timeout");

    assert!(
        done_rx
            .await
            .expect("allocation task should report cancellation")
    );
    assert!(running_downloads.is_empty());
    assert!(!file_alloc_man.read().await.is_queued_gid(gid.value()));
}

#[tokio::test]
async fn force_halt_joins_aborted_running_task_before_accounting_completion() {
    use std::sync::atomic::{AtomicBool, Ordering};

    struct TaskLifetime(Arc<AtomicBool>);

    impl Drop for TaskLifetime {
        fn drop(&mut self) {
            self.0.store(false, Ordering::Release);
        }
    }

    let mut ctx = test_ctx(true);
    let gid = ctx
        .group_man
        .add_group(
            vec!["http://example.com/force-halt-running.bin".to_string()],
            DownloadOptions::default(),
        )
        .unwrap();
    let group = ctx.group_man.fill_from_reserver().remove(0);
    group.recover().inc_commands();

    let task_live = Arc::new(AtomicBool::new(false));
    let task_started = Arc::new(tokio::sync::Notify::new());
    let task_live_guard = Arc::clone(&task_live);
    let task_started_signal = Arc::clone(&task_started);
    let handle = tokio::spawn(async move {
        task_live_guard.store(true, Ordering::Release);
        let _lifetime = TaskLifetime(task_live_guard);
        task_started_signal.notify_one();
        std::future::pending::<()>().await;
    });
    task_started.notified().await;
    let mut running_downloads = vec![(
        gid,
        RunningDownload {
            _handle: handle,
            shutdown: Some(CancellationToken::new()),
            generation: 41,
            last_activity: Instant::now(),
            timeout: None,
        },
    )];
    let (completion_tx, mut completion_rx) = mpsc::unbounded_channel();
    let (cmd_tx, mut cmd_rx) = crate::engine::engine_command::channel();
    cmd_tx
        .send(EngineCommand::ForceHaltAll {
            reason: HaltReason::ShutdownSignal,
        })
        .unwrap();
    let mut halt_requested = false;
    let mut force_halt_requested = false;

    process_engine_commands(
        &mut ctx,
        &mut cmd_rx,
        &mut running_downloads,
        &mut halt_requested,
        &mut force_halt_requested,
        &completion_tx,
    )
    .await;

    assert!(
        !task_live.load(Ordering::Acquire),
        "force halt must join the aborted command future before releasing its running-task owner"
    );

    let mut completed_generations = HashSet::new();
    let processed = process_task_completions(
        &ctx,
        &mut completion_rx,
        &mut running_downloads,
        &mut completed_generations,
    )
    .await;
    assert!(processed);
    assert!(running_downloads.is_empty());
    assert_eq!(completed_generations.get(&41), Some(&41));
    assert_eq!(
        ctx.group_man
            .find_group(gid)
            .unwrap()
            .recover()
            .num_commands(),
        0
    );
}

#[tokio::test]
async fn shutdown_signal_exits_in_keep_alive_mode() {
    // The Ctrl+C path sets `halt_requested` directly rather than going
    // through an EngineCommand, so it needs its own coverage.
    let (_tx, rx) = crate::engine::engine_command::channel();
    let (sd_tx, sd_rx) = tokio::sync::oneshot::channel();

    sd_tx.send(()).unwrap();

    run_until_exit(test_ctx(true), rx, sd_rx, Duration::from_secs(5)).await;
}

#[tokio::test]
async fn shutdown_signal_preserves_active_group_for_resume() {
    let ctx = test_ctx(true);
    let gid = ctx
        .group_man
        .add_group(
            vec!["http://example.com/shutdown-resume.bin".to_string()],
            DownloadOptions::default(),
        )
        .unwrap();
    ctx.group_man.fill_from_reserver();
    let group_man = Arc::clone(&ctx.group_man);

    // Deliver the shutdown signal before the first engine wait.
    // The group is already active but has no command, so the test isolates
    // the shutdown reason from protocol-specific cancellation behavior.
    let (sd_tx, sd_rx) = tokio::sync::oneshot::channel();
    sd_tx.send(()).unwrap();
    let (_cmd_tx, cmd_rx) = crate::engine::engine_command::channel();
    run_engine_loop(ctx, cmd_rx, sd_rx).await;

    let group = group_man
        .find_group(gid)
        .expect("group should remain visible");
    assert_eq!(
        group.recover().get_halt_reason(),
        HaltReason::ShutdownSignal
    );
    assert_ne!(
        group.recover().status(),
        DownloadStatus::Removed,
        "shutdown must not turn a resumable group into a user removal"
    );
    assert_eq!(
        group.recover().create_download_result().code,
        DownloadResultCode::InProgress
    );
}

#[tokio::test]
async fn keep_alive_without_halt_does_not_exit() {
    // The flip side: keep-alive must still hold the loop open when no halt
    // was requested, otherwise an idle RPC server would shut itself down.
    let (_tx, rx) = crate::engine::engine_command::channel();
    let (_sd_tx, sd_rx) = tokio::sync::oneshot::channel();

    let loop_fut = run_engine_loop(test_ctx(true), rx, sd_rx);
    assert!(
        tokio::time::timeout(Duration::from_millis(200), loop_fut)
            .await
            .is_err(),
        "keep-alive loop exited without a halt request"
    );
}

#[tokio::test]
async fn idle_loop_exits_without_keep_alive() {
    let (_tx, rx) = crate::engine::engine_command::channel();
    let (_sd_tx, sd_rx) = tokio::sync::oneshot::channel();

    run_until_exit(test_ctx(false), rx, sd_rx, Duration::from_secs(5)).await;
}

#[tokio::test]
async fn engine_cleanup_cancels_only_its_running_gids() {
    use crate::filesystem::file_allocation::AllocationStrategy;
    use crate::filesystem::file_allocation_man::FileAllocationEntry;
    use tokio::sync::oneshot;

    let mut ctx = test_ctx(false);
    let file_alloc_man = Arc::new(tokio::sync::RwLock::new(FileAllocationMan::new()));
    let (target_tx, target_rx) = oneshot::channel();
    let (other_tx, mut other_rx) = oneshot::channel();

    {
        let mut man = file_alloc_man.write().await;
        man.push_entry(FileAllocationEntry::single(
            701,
            std::path::PathBuf::from("/tmp/engine-cleanup-target"),
            100,
            AllocationStrategy::Trunc,
            false,
            target_tx,
        ));
        man.push_entry(FileAllocationEntry::single(
            702,
            std::path::PathBuf::from("/tmp/engine-cleanup-other"),
            100,
            AllocationStrategy::Trunc,
            false,
            other_tx,
        ));
    }
    ctx.file_alloc_man = Arc::clone(&file_alloc_man);

    let handle = tokio::spawn(async {});
    let mut running_downloads = vec![(
        GroupId::new(701),
        RunningDownload {
            _handle: handle,
            shutdown: Some(CancellationToken::new()),
            generation: 1,
            last_activity: Instant::now(),
            timeout: None,
        },
    )];

    on_end_of_run(&ctx, &mut running_downloads).await;

    assert!(target_rx.await.unwrap().is_err());
    assert!(other_rx.try_recv().is_err());
    file_alloc_man.write().await.cancel_all();
    assert!(other_rx.await.unwrap().is_err());
}

#[tokio::test]
async fn pause_and_remove_cancel_active_file_allocation_and_resume_finishes() {
    use crate::filesystem::file_allocation::AllocationStrategy;
    use crate::filesystem::file_allocation_man::{enqueue_path, test_manager};

    let temp = tempfile::tempdir().expect("temp dir");
    let target_size: u64 = 64 * 1024 * 1024;

    // Pause during active preallocation ends it cleanly, and resuming finishes the file.
    let mut ctx = test_ctx(true);
    // Not the shared one: tests that run beside this one can have the same GID.
    ctx.file_alloc_man = test_manager();
    let gid = ctx
        .group_man
        .add_group(
            vec!["http://example.com/big.bin".to_string()],
            DownloadOptions::default(),
        )
        .unwrap();
    ctx.group_man.fill_from_reserver();
    ctx.group_man.find_group(gid).unwrap().recover().inc_commands();

    let pause_path = temp.path().join("pause_alloc.bin");
    let alloc_task = tokio::spawn({
        let man = Arc::clone(&ctx.file_alloc_man);
        let path = pause_path.clone();
        async move {
            enqueue_path(&man, &path, target_size, AllocationStrategy::Prealloc, false, gid.value())
                .await
        }
    });

    tokio::time::timeout(Duration::from_secs(5), async {
        while !ctx.file_alloc_man.read().await.has_gid(gid.value()) {
            tokio::task::yield_now().await;
        }
    })
    .await
    .expect("allocation should start");

    let (cmd_tx, mut cmd_rx) = crate::engine::engine_command::channel();
    cmd_tx.send(EngineCommand::Pause { gid }).unwrap();
    let (completion_tx, mut completion_rx) = mpsc::unbounded_channel();
    let mut running_downloads = Vec::new();
    let mut halt_requested = false;
    let mut force_halt_requested = false;
    process_engine_commands(
        &mut ctx,
        &mut cmd_rx,
        &mut running_downloads,
        &mut halt_requested,
        &mut force_halt_requested,
        &completion_tx,
    )
    .await;

    let alloc_result = tokio::time::timeout(Duration::from_secs(5), alloc_task)
        .await
        .expect("pause must cancel allocation")
        .expect("task join");
    let err = alloc_result.expect_err("cancelled allocation returns error");
    completion_tx
        .send((gid, 1, TaskResult::Failed(err)))
        .unwrap();
    process_task_completions(&ctx, &mut completion_rx, &mut Vec::new(), &mut HashSet::new()).await;

    assert_eq!(
        ctx.group_man.find_group(gid).unwrap().recover().status(),
        DownloadStatus::Paused
    );
    let partial_len = std::fs::metadata(&pause_path).map(|m| m.len()).unwrap_or(0);
    assert!(partial_len < target_size, "allocation should stop before full size");

    // Resume finishes the remaining space.
    enqueue_path(
        &ctx.file_alloc_man,
        &pause_path,
        target_size,
        AllocationStrategy::Prealloc,
        false,
        gid.value(),
    )
    .await
    .expect("resumed allocation finishes");
    assert_eq!(std::fs::metadata(&pause_path).unwrap().len(), target_size);

    // Same for remove: cancels active allocation and ends as Removed.
    let remove_gid = ctx
        .group_man
        .add_group(
            vec!["http://example.com/big2.bin".to_string()],
            DownloadOptions::default(),
        )
        .unwrap();
    ctx.group_man.fill_from_reserver();
    ctx.group_man
        .find_group(remove_gid)
        .unwrap()
        .recover()
        .inc_commands();

    let remove_path = temp.path().join("remove_alloc.bin");
    let remove_task = tokio::spawn({
        let man = Arc::clone(&ctx.file_alloc_man);
        let path = remove_path.clone();
        async move {
            enqueue_path(
                &man,
                &path,
                target_size,
                AllocationStrategy::Prealloc,
                false,
                remove_gid.value(),
            )
            .await
        }
    });

    tokio::time::timeout(Duration::from_secs(5), async {
        while !ctx.file_alloc_man.read().await.has_gid(remove_gid.value()) {
            tokio::task::yield_now().await;
        }
    })
    .await
    .expect("remove allocation should start");

    cmd_tx
        .send(EngineCommand::RemoveDownload { gid: remove_gid })
        .unwrap();
    process_engine_commands(
        &mut ctx,
        &mut cmd_rx,
        &mut running_downloads,
        &mut halt_requested,
        &mut force_halt_requested,
        &completion_tx,
    )
    .await;

    let remove_result = tokio::time::timeout(Duration::from_secs(5), remove_task)
        .await
        .expect("remove must cancel allocation")
        .expect("task join");
    let err = remove_result.expect_err("cancelled allocation returns error");
    completion_tx
        .send((remove_gid, 1, TaskResult::Failed(err)))
        .unwrap();
    process_task_completions(&ctx, &mut completion_rx, &mut Vec::new(), &mut HashSet::new()).await;
    // The engine loop's next step moves an ended group to the results.
    ctx.group_man.remove_stopped_groups(Some(&ctx.event_hooks));

    assert_eq!(
        ctx.group_man
            .find_stopped_result(&remove_gid.to_hex_string())
            .expect("removed result")
            .status,
        DownloadStatus::Removed
    );
}

#[cfg(feature = "bittorrent")]
#[tokio::test]
async fn duplicate_info_hash_waits_for_turn_and_both_complete() {
    let ctx = test_ctx(false);
    ctx.group_man.set_max_concurrent(4);

    let mut torrent = b"d8:announce0:4:infod5:filesl\
        d6:lengthi4096e4:pathl5:a.binee\
        d6:lengthi4096e4:pathl5:b.binee\
        e4:name4:pair12:piece lengthi8192e6:pieces20:"
        .to_vec();
    torrent.extend_from_slice(&[0u8; 20]);
    torrent.extend_from_slice(b"ee");

    let temp = tempfile::tempdir().expect("temp dir");
    let dir1 = temp.path().join("d1").to_string_lossy().into_owned();
    let dir2 = temp.path().join("d2").to_string_lossy().into_owned();

    let gid1 = ctx
        .group_man
        .add_group(
            vec!["bt://0000000000000001".to_string()],
            DownloadOptions {
                dir: Some(dir1),
                select_file: Some("1".to_string()),
                ..DownloadOptions::default()
            },
        )
        .unwrap();
    let gid2 = ctx
        .group_man
        .add_group(
            vec!["bt://0000000000000002".to_string()],
            DownloadOptions {
                dir: Some(dir2),
                select_file: Some("2".to_string()),
                ..DownloadOptions::default()
            },
        )
        .unwrap();

    for gid in [gid1, gid2] {
        ctx.group_man
            .find_group(gid)
            .unwrap()
            .recover_mut()
            .set_bt_metadata_data(torrent.clone());
    }

    // First promotion starts only gid1; gid2 waits in the queue without failing.
    let first = ctx.group_man.fill_from_reserver();
    assert_eq!(first.len(), 1);
    assert_eq!(first[0].recover().gid(), gid1);
    assert_eq!(
        ctx.group_man.find_group(gid2).unwrap().recover().status(),
        DownloadStatus::Waiting
    );

    // Complete gid1 -> gid2 is promoted next and also completes.
    ctx.group_man.find_group(gid1).unwrap().recover().inc_commands();
    let (tx, mut rx) = mpsc::unbounded_channel();
    tx.send((gid1, 1, TaskResult::Success)).unwrap();
    process_task_completions(&ctx, &mut rx, &mut Vec::new(), &mut HashSet::new()).await;
    // The engine loop's next step moves an ended group to the results.
    ctx.group_man.remove_stopped_groups(Some(&ctx.event_hooks));
    assert_eq!(
        ctx.group_man
            .find_stopped_result(&gid1.to_hex_string())
            .expect("gid1 stopped")
            .status,
        DownloadStatus::Complete
    );

    let second = ctx.group_man.fill_from_reserver();
    assert_eq!(second.len(), 1);
    assert_eq!(second[0].recover().gid(), gid2);

    ctx.group_man.find_group(gid2).unwrap().recover().inc_commands();
    tx.send((gid2, 2, TaskResult::Success)).unwrap();
    process_task_completions(&ctx, &mut rx, &mut Vec::new(), &mut HashSet::new()).await;
    ctx.group_man.remove_stopped_groups(Some(&ctx.event_hooks));
    assert_eq!(
        ctx.group_man
            .find_stopped_result(&gid2.to_hex_string())
            .expect("gid2 stopped")
            .status,
        DownloadStatus::Complete
    );
}

#[tokio::test]
async fn pause_remove_or_choice_change_before_enqueue_skips_allocation() {
    use crate::filesystem::file_allocation::AllocationStrategy;
    use crate::filesystem::file_allocation_man::{enqueue_path_with_cancel, shared};
    use tokio::sync::Notify;

    let temp = tempfile::tempdir().expect("temp dir");
    let man = shared();

    for mode in ["pause", "remove", "choice"] {
        // A build without torrents and metalinks has no select-file option.
        if mode == "choice" && !cfg!(any(feature = "bittorrent", feature = "metalink")) {
            continue;
        }
        let ctx = test_ctx(false);
        let gid = ctx
            .group_man
            .add_group(
                vec!["http://example.com/pre.bin".to_string()],
                DownloadOptions::default(),
            )
            .unwrap();
        ctx.group_man.fill_from_reserver();
        let group = ctx.group_man.find_group(gid).unwrap();

        let entered = Arc::new(Notify::new());
        let proceed = Arc::new(Notify::new());
        let path = temp.path().join(format!("never_created_{mode}.bin"));
        let task = tokio::spawn({
            let man = Arc::clone(&man);
            let group = Arc::clone(&group);
            let entered = Arc::clone(&entered);
            let proceed = Arc::clone(&proceed);
            let path = path.clone();
            async move {
                let (cancel, notify) = {
                    let g = group.recover();
                    (
                        g.allocation_cancel_token(),
                        Arc::clone(&g.lifecycle_notify),
                    )
                };
                entered.notify_one();
                proceed.notified().await;
                enqueue_path_with_cancel(
                    &man,
                    &path,
                    1024 * 1024,
                    AllocationStrategy::Prealloc,
                    false,
                    gid.value(),
                    cancel,
                    Some(notify),
                )
                .await
            }
        });

        entered.notified().await;
        match mode {
            "pause" => ctx.group_man.pause_group(gid).unwrap(),
            "remove" => ctx.group_man.remove_group(gid).unwrap(),
            "choice" => ctx
                .group_man
                .change_group_options(
                    &gid.to_hex_string(),
                    std::collections::HashMap::from([
                        ("select-file".to_string(), serde_json::json!("2")),
                        ("pathweft-restart".to_string(), serde_json::json!("true")),
                    ]),
                )
                .unwrap(),
            _ => unreachable!(),
        }
        proceed.notify_one();

        let result = task.await.expect("task join");
        assert!(result.is_err(), "{mode} must cancel before admission");
        assert!(!path.exists(), "{mode} must not create file on disk");

        // After pause, resume + start() yields a fresh non-cancelled token and allocation succeeds.
        if mode == "pause" {
            ctx.group_man.unpause_group(gid).unwrap();
            group.recover_mut().start().unwrap();
            let (fresh_cancel, notify) = {
                let g = group.recover();
                (
                    g.allocation_cancel_token(),
                    Arc::clone(&g.lifecycle_notify),
                )
            };
            let new_path = temp.path().join("after_resume.bin");
            enqueue_path_with_cancel(
                &man,
                &new_path,
                4096,
                AllocationStrategy::Prealloc,
                false,
                gid.value(),
                fresh_cancel,
                Some(notify),
            )
            .await
            .expect("allocation after resume succeeds");
            assert_eq!(std::fs::metadata(&new_path).unwrap().len(), 4096);
        }
    }

    // A reservation queued behind another one returns at once on pause_all without any external cancel_gid.
    let local_man = Arc::new(tokio::sync::RwLock::new(FileAllocationMan::new()));
    let ctx = test_ctx(false);
    let blocker_gid = ctx
        .group_man
        .add_group(
            vec!["http://example.com/blocker.bin".to_string()],
            DownloadOptions::default(),
        )
        .unwrap();
    let queued_gid = ctx
        .group_man
        .add_group(
            vec!["http://example.com/queued.bin".to_string()],
            DownloadOptions::default(),
        )
        .unwrap();
    ctx.group_man.fill_from_reserver();
    let (blocker_cancel, blocker_notify) = {
        let g = ctx.group_man.find_group(blocker_gid).unwrap();
        let g = g.recover();
        (g.allocation_cancel_token(), Arc::clone(&g.lifecycle_notify))
    };
    let (queued_cancel, queued_notify) = {
        let g = ctx.group_man.find_group(queued_gid).unwrap();
        let g = g.recover();
        (g.allocation_cancel_token(), Arc::clone(&g.lifecycle_notify))
    };

    let _blocker_task = tokio::spawn({
        let man = Arc::clone(&local_man);
        let path = temp.path().join("blocker.bin");
        async move {
            let _ = enqueue_path_with_cancel(
                &man,
                &path,
                4096,
                AllocationStrategy::Trunc,
                false,
                blocker_gid.value(),
                blocker_cancel,
                Some(blocker_notify),
            )
            .await;
        }
    });
    let queued_task = tokio::spawn({
        let man = Arc::clone(&local_man);
        let path = temp.path().join("queued.bin");
        async move {
            enqueue_path_with_cancel(
                &man,
                &path,
                4096,
                AllocationStrategy::Trunc,
                false,
                queued_gid.value(),
                queued_cancel,
                Some(queued_notify),
            )
            .await
        }
    });
    tokio::time::timeout(Duration::from_secs(1), async {
        while !local_man.read().await.is_queued_gid(queued_gid.value()) {
            tokio::task::yield_now().await;
        }
    })
    .await
    .expect("queued entry enters queue");

    ctx.group_man.pause_all();
    assert!(
        tokio::time::timeout(Duration::from_secs(1), queued_task)
            .await
            .expect("pause_all must wake queued waiter without external cancel_gid")
            .expect("join")
            .is_err()
    );
    local_man.write().await.cancel_all();
}

#[cfg(feature = "bittorrent")]
#[tokio::test]
async fn bt_command_paused_between_construction_and_execute_stays_paused_without_allocation() {
    use crate::engine::bittorrent::download::command::BtDownloadCommand;
    use crate::engine::command::Command;

    let mut torrent =
        b"d8:announce0:4:infod6:lengthi16384e4:name8:race.bin12:piece lengthi16384e6:pieces20:"
            .to_vec();
    torrent.extend_from_slice(&[0u8; 20]);
    torrent.extend_from_slice(b"ee");

    let temp = tempfile::tempdir().expect("temp dir");
    let ctx = test_ctx(false);
    let options = DownloadOptions {
        dir: Some(temp.path().to_string_lossy().into_owned()),
        file_allocation: Some("prealloc".to_string()),
        ..DownloadOptions::default()
    };
    ctx.group_man
        .add_group(vec!["bt://0000000000000935".to_string()], options.clone())
        .unwrap();
    let promoted = ctx.group_man.fill_from_reserver();
    assert_eq!(promoted.len(), 1);
    let group = Arc::clone(&promoted[0]);

    let mut cmd = BtDownloadCommand::new_with_group_and_mappings(
        Arc::clone(&group),
        &torrent,
        &options,
        options.dir.as_deref(),
        &[],
    )
    .expect("construct BT command");

    // pause_all arrives between command construction and execute().
    ctx.group_man.pause_all();
    assert_eq!(group.recover().status(), DownloadStatus::Paused);

    let err = cmd.execute().await.expect_err("paused command must not start");
    assert!(err.to_string().contains("paused"));
    assert_eq!(group.recover().status(), DownloadStatus::Paused);
    assert!(!temp.path().join("race.bin").exists());
}

#[tokio::test]
async fn cancelled_running_allocation_returns_only_after_worker_releases_file() {
    use crate::filesystem::file_allocation::AllocationStrategy;
    use crate::filesystem::file_allocation_man::{enqueue_path_with_cancel, test_manager};

    let temp = tempfile::tempdir().expect("temp dir");
    // Its own manager: tests that run together can have the same GIDs.
    let man = test_manager();
    let ctx = test_ctx(false);
    let gid = ctx
        .group_man
        .add_group(
            vec!["http://example.com/running_cancel.bin".to_string()],
            DownloadOptions::default(),
        )
        .unwrap();
    ctx.group_man.fill_from_reserver();
    let (cancel, notify) = {
        let g = ctx.group_man.find_group(gid).unwrap();
        let g = g.recover();
        (g.allocation_cancel_token(), Arc::clone(&g.lifecycle_notify))
    };

    let path = temp.path().join("running_cancel.bin");
    let task = tokio::spawn({
        let man = Arc::clone(&man);
        let path = path.clone();
        async move {
            enqueue_path_with_cancel(
                &man,
                &path,
                64 * 1024 * 1024,
                AllocationStrategy::Prealloc,
                false,
                gid.value(),
                cancel,
                Some(notify),
            )
            .await
        }
    });

    tokio::time::timeout(Duration::from_secs(5), async {
        while !man.read().await.is_picked_gid(gid.value()) {
            tokio::task::yield_now().await;
        }
    })
    .await
    .expect("worker should pick running allocation");

    ctx.group_man.pause_group(gid).unwrap();
    assert!(
        tokio::time::timeout(Duration::from_secs(5), task)
            .await
            .expect("running allocation must stop on pause")
            .expect("join")
            .is_err()
    );
    // Worker must have closed the file and dropped the picked entry before returning.
    assert!(!man.read().await.is_picked_gid(gid.value()));
    if path.exists() {
        std::fs::remove_file(&path).expect("worker must have released file handle");
    }
}
