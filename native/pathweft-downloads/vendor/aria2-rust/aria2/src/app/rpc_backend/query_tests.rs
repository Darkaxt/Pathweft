use super::files::build_file_infos;
use super::*;
use std::path::PathBuf;

#[test]
fn bitfield_hex_encoding_preserves_lowercase_wire_format() {
    assert_eq!(encode_bitfield_hex(&[]), "");
    assert_eq!(encode_bitfield_hex(&[0x00, 0x0f, 0xa5, 0xff]), "000fa5ff");
}

#[cfg(feature = "bittorrent")]
#[test]
fn pending_magnet_status_and_get_files_use_the_resolved_output_path() {
    let command =
        aria2_core::engine::bittorrent::magnet::download_command::MagnetDownloadCommand::new(
            aria2_core::request::request_group::GroupId::new(42),
            "magnet:?xt=urn:btih:abc123def45678901234567890abcdef12345678&dn=example.bin",
            &aria2_core::request::request_group::DownloadOptions::default(),
            Some("downloads"),
        )
        .expect("valid magnet link");
    let group = command.group();
    let expected_path = PathBuf::from("downloads").join("example.bin");
    let expected_path = expected_path.to_string_lossy().into_owned();

    let status = CoreRpcBackend::status_from_group(&group, &group.gid().to_hex_string());
    let status_json = serde_json::to_value(status).expect("status serializes");
    assert_eq!(status_json["files"][0]["path"], expected_path);
    assert_eq!(
        build_file_infos(&group, 0)[0].path,
        expected_path,
        "aria2.getFiles shares the active-task file projection"
    );
}

#[test]
fn pathweft_files_summary_for_36_downloads_of_14000_files_is_compact_and_fast() {
    use aria2_core::download::download_context::DownloadContext;
    use aria2_core::download::file_entry::FileEntry;
    use aria2_core::request::request_group::{DownloadOptions, GroupId, RequestGroup};
    use std::time::Instant;

    const NUM_GROUPS: usize = 36;
    const NUM_FILES: usize = 14_000;

    let mut groups = Vec::with_capacity(NUM_GROUPS);
    for g in 0..NUM_GROUPS {
        let group = RequestGroup::new(
            GroupId::new(1000 + g as u64),
            vec![format!("magnet:?xt=urn:btih:{g:040x}")],
            DownloadOptions {
                dir: Some("D:/Downloads".to_string()),
                ..Default::default()
            },
        );
        let mut ctx = DownloadContext::default();
        let mut entries = Vec::with_capacity(NUM_FILES);
        for f in 0..NUM_FILES {
            let mut fe = FileEntry::new(
                format!("D:/Downloads/Torrent/dir/file_{f:05}.bin"),
                1024,
                (f as u64) * 1024,
                vec![],
            );
            fe.set_requested(f == g);
            entries.push(fe);
        }
        ctx.set_file_entries(entries);
        group.set_download_context(Arc::new(ctx));
        groups.push(group);
    }

    let list_keys: Vec<String> = [
        "gid", "status", "totalLength", "completedLength", "dir", "pathweftFiles",
    ]
    .into_iter()
    .map(String::from)
    .collect();
    let summary_mode = StatusFileMode::from_keys(&list_keys);
    assert!(!summary_mode.include_files);
    assert!(summary_mode.include_summary);

    let t0 = Instant::now();
    let statuses: Vec<StatusInfo> = groups
        .iter()
        .map(|g| CoreRpcBackend::status_from_group_mode(g, &g.gid().to_hex_string(), summary_mode))
        .collect();
    let json = serde_json::to_vec(&statuses).unwrap();
    let elapsed = t0.elapsed();

    assert!(
        json.len() < 200 * 1024,
        "36-download summary list must be under 200 KB, got {} B",
        json.len()
    );
    assert!(
        elapsed.as_millis() < 200,
        "36-download summary list must be under 200 ms, got {elapsed:?}"
    );
    assert!(statuses[0].files.is_none());
    let summary = statuses[0].pathweft_files.as_ref().unwrap();
    assert_eq!(summary.count, NUM_FILES);
    assert_eq!(summary.selected_count, 1);
    assert_eq!(
        summary.first.as_ref().unwrap().path,
        "D:/Downloads/Torrent/dir/file_00000.bin"
    );
    assert_eq!(summary.selected.as_ref().unwrap().len(), 1);

    // 300 selected files: all 300 are returned in `selected` (no cut).
    let mut ctx_300 = DownloadContext::default();
    ctx_300.set_file_entries(
        (0..300)
            .map(|f| {
                let mut fe = FileEntry::new(
                    format!("D:/Downloads/Set/f{f:03}.bin"),
                    512,
                    (f as u64) * 512,
                    vec![],
                );
                fe.set_requested(true);
                fe
            })
            .collect(),
    );
    let g_300 = RequestGroup::new(
        GroupId::new(2000),
        vec!["magnet:?xt=urn:btih:0000000000000000000000000000000000002000".to_string()],
        DownloadOptions::default(),
    );
    g_300.set_download_context(Arc::new(ctx_300));
    let st_300 = CoreRpcBackend::status_from_group_mode(&g_300, "00000000000007d0", summary_mode);
    let sel = st_300.pathweft_files.as_ref().unwrap().selected.as_ref().unwrap();
    assert_eq!(sel.len(), 300);
    assert_eq!(sel[0].index, 1);
    assert_eq!(sel[299].path, "D:/Downloads/Set/f299.bin");

    // While waiting for file choice, `selected` is omitted, `first` is present, and `count` is 2.
    #[cfg(feature = "bittorrent")]
    {
        let mut g_choose = RequestGroup::new(
            GroupId::new(2001),
            vec!["magnet:?xt=urn:btih:0000000000000000000000000000000000002001".to_string()],
            DownloadOptions {
                pause_metadata: true,
                ..Default::default()
            },
        );
        g_choose.set_bt_metadata_data(vec![1, 2, 3]);
        g_choose.pause().unwrap();
        let mut ctx_choose = DownloadContext::default();
        ctx_choose.set_file_entries(vec![
            FileEntry::new("D:/Downloads/Wait/a.bin".into(), 100, 0, vec![]),
            FileEntry::new("D:/Downloads/Wait/b.bin".into(), 200, 100, vec![]),
        ]);
        g_choose.set_download_context(Arc::new(ctx_choose));
        assert!(g_choose.waits_for_choice());
        let st_choose =
            CoreRpcBackend::status_from_group_mode(&g_choose, "00000000000007d1", summary_mode);
        let choose_sum = st_choose.pathweft_files.as_ref().unwrap();
        assert!(choose_sum.selected.is_none());
        assert!(choose_sum.first.is_some());
        assert_eq!(choose_sum.count, 2);
    }

    // Without keys, pathweftFiles must not be populated and full files are returned.
    let full = CoreRpcBackend::status_from_group(&groups[0], &groups[0].gid().to_hex_string());
    assert!(full.pathweft_files.is_none());
    assert_eq!(full.files.as_ref().unwrap().len(), NUM_FILES);

    eprintln!(
        "issue-732-list-bench: summary_json={}B elapsed={elapsed:?}",
        json.len()
    );
}

/// Not to be copied: a page takes the items where they are.
#[derive(Debug, PartialEq)]
struct Item(usize);

#[test]
fn a_page_is_taken_in_place_and_a_negative_offset_pages_backwards() {
    let items: Vec<Item> = (0..5).map(Item).collect();
    for (offset, num, expected) in [
        (0, 2, vec![0, 1]),
        (3, 10, vec![3, 4]),
        (1, usize::MAX, vec![1, 2, 3, 4]),
        (5, 1, vec![]),
        (0, 0, vec![]),
        (-1, 2, vec![4, 3]),
        (-2, 2, vec![3, 2]),
        (-1, 10, vec![4, 3, 2, 1, 0]),
        (-5, 3, vec![0]),
        (-6, 1, vec![]),
    ] {
        let page: Vec<usize> = page_of(&items, offset, num)
            .into_iter()
            .map(|item| item.0)
            .collect();
        assert_eq!(page, expected, "offset {offset}, num {num}");
    }
    assert!(page_of::<Item>(&[], -1, 1).is_empty());
}

fn backend_with_downloads(count: u64) -> CoreRpcBackend {
    let group_man =
        Arc::new(aria2_core::request::request_group_man::RequestGroupMan::new());
    for gid in 1..=count {
        group_man
            .add_group_with_gid(
                aria2_core::request::request_group::GroupId::new(gid),
                vec![format!("https://example.test/{gid}.bin")],
                Default::default(),
            )
            .expect("added");
    }
    let (sender, _) = aria2_core::engine::engine_command::channel();
    CoreRpcBackend::new(
        group_man,
        sender,
        Arc::new(tokio::sync::RwLock::new(
            aria2_core::config::ConfigManager::new(),
        )),
        None,
        "test",
    )
}

fn statuses(result: Result<BackendResult, BackendError>) -> Vec<StatusInfo> {
    match result.expect("an answer").response {
        BackendResponse::Statuses(statuses) => statuses,
        other => panic!("no list: {other:?}"),
    }
}

fn stop(backend: &CoreRpcBackend, gid: u64) {
    backend
        .group_man
        .remove_group(aria2_core::request::request_group::GroupId::new(gid))
        .expect("removed");
}

#[test]
fn stopped_downloads_are_paged_in_both_directions() {
    let backend = backend_with_downloads(4);
    for gid in 1..=4 {
        stop(&backend, gid);
    }
    let keys = vec!["gid".to_string()];
    for (offset, num, expected) in [(1, 2, [2, 3]), (-1, 2, [4, 3])] {
        let page = statuses(backend.tell_stopped(offset, num, keys.clone()));
        let gids: Vec<_> = page.iter().map(|status| status.gid.clone()).collect();
        assert_eq!(gids, expected.map(|gid: u64| format!("{gid:016x}")));
        assert!(page.iter().all(|status| status.files.is_none()));
    }
    assert!(statuses(backend.tell_stopped(0, 1, Vec::new()))[0].files.is_some());
}

#[tokio::test]
async fn a_batch_answers_its_short_lists_from_the_snapshot() {
    use aria2_rpc::{BackendRequest, RpcBackend};

    let backend = backend_with_downloads(3);
    stop(&backend, 3);
    let short = vec!["gid".to_string(), "pathweftFiles".to_string()];
    let waiting = |keys: &[String]| BackendRequest::TellWaiting {
        offset: 0,
        num: 10,
        keys: keys.to_vec(),
    };
    let stopped = |keys: &[String]| BackendRequest::TellStopped {
        offset: -1,
        num: 10,
        keys: keys.to_vec(),
    };

    let snapshot = backend
        .capture_read_snapshot(StatusFileMode::from_keys(&short))
        .await
        .unwrap()
        .expect("a snapshot");
    assert!(
        snapshot
            .waiting
            .iter()
            .chain(&snapshot.stopped)
            .all(|status| status.files.is_none() && status.pathweft_files.is_some()),
        "no request asked for every file"
    );
    let totals = snapshot.global_stat.clone();
    assert_eq!((totals.num_waiting, totals.num_stopped), (2, 1));

    // What changes after the capture is not in this batch: its lists fit its totals.
    stop(&backend, 2);
    for (request, expected) in [(waiting(&short), 2), (stopped(&short), 1)] {
        let list = statuses(
            backend
                .execute_with_snapshot(request, Some(Arc::clone(&snapshot)))
                .await,
        );
        assert_eq!(list.len(), expected);
        assert!(list.iter().all(|status| status.pathweft_files.is_some()));
    }

    // Beside a complete list each answer keeps its own form.
    let both = StatusFileMode::from_keys(&short).with(StatusFileMode::full());
    let snapshot = backend.capture_read_snapshot(both).await.unwrap();
    for (keys, full) in [(&short[..], false), (&[][..], true)] {
        let list = statuses(
            backend
                .execute_with_snapshot(waiting(keys), snapshot.clone())
                .await,
        );
        assert_eq!(list.len(), 1);
        assert_eq!(list[0].files.is_some(), full);
        assert_eq!(list[0].pathweft_files.is_some(), !full);
    }
}

#[cfg(feature = "bittorrent")]
#[tokio::test]
async fn pause_metadata_status_restore_unpause_all_and_change_option() {
    use crate::app::App;
    use aria2_core::config::OptionValue;
    use aria2_core::engine::bittorrent::download::command::prepare_group_metadata;
    use aria2_core::request::request_group::{DownloadOptions, DownloadStatus, GroupId};
    use aria2_core::session::active_session::ActiveSessionManager;
    use std::collections::HashMap;

    let mut torrent = b"d8:announce0:4:infod6:lengthi4096e4:name8:test.bin12:piece lengthi4096e6:pieces20:".to_vec();
    torrent.extend_from_slice(&[0u8; 20]);
    torrent.extend_from_slice(b"ee");

    let temp_dir = tempfile::tempdir().expect("temp dir");
    let session_path = temp_dir.path().join("session.txt");

    let app = App::new();
    let gid = GroupId::new(901);
    let options = DownloadOptions {
        dir: Some(temp_dir.path().to_string_lossy().into_owned()),
        pause_metadata: true,
        ..DownloadOptions::default()
    };
    app.request_man
        .add_group_with_gid(
            gid,
            vec!["magnet:?xt=urn:btih:0000000000000000000000000000000000000901".to_string()],
            options.clone(),
        )
        .expect("add magnet");
    let group = app.request_man.find_group(gid).expect("group exists");
    prepare_group_metadata(
        Arc::clone(&group),
        &torrent,
        &options,
        options.dir.as_deref(),
        &[],
    )
    .expect("prepare metadata");
    {
        let mut g = group.recover_mut();
        g.set_bt_metadata_data(torrent.clone());
        g.pause().expect("pause");
    }

    // (a) tellStatus row has totalLength > 0 and pathweftChoose == "true"
    {
        let g = group.recover();
        let st = CoreRpcBackend::status_from_group(&g, &gid.to_hex_string());
        assert_eq!(st.total_length, Some(4096));
        assert_eq!(st.pathweft_choose.as_deref(), Some("true"));
    }

    // (b) save + restore preserves totalLength, paused state, and pathweftChoose
    ActiveSessionManager::new(session_path.clone())
        .save_session_of(&app.request_man)
        .await
        .expect("save session");

    let restored = App::new();
    restored
        .config
        .write()
        .await
        .set_global_option(
            "input-file",
            OptionValue::Str(session_path.to_string_lossy().into_owned()),
        )
        .await
        .expect("set input-file");
    assert_eq!(restored.restore_session().await.expect("restore"), 1);
    let r_group = restored.request_man.find_group(gid).expect("restored group");
    {
        let g = r_group.recover();
        assert_eq!(g.status(), DownloadStatus::Paused);
        assert!(g.waits_for_choice());
        let st = CoreRpcBackend::status_from_group(&g, &gid.to_hex_string());
        assert_eq!(st.total_length, Some(4096));
        assert_eq!(st.pathweft_choose.as_deref(), Some("true"));
    }

    // (c) unpauseAll skips waiting group; unpause(gid) starts it
    restored.request_man.unpause_all();
    assert_eq!(r_group.recover().status(), DownloadStatus::Paused);
    assert!(r_group.recover().waits_for_choice());

    restored.request_man.unpause_group(gid).expect("unpause single");
    assert_eq!(r_group.recover().status(), DownloadStatus::Waiting);
    assert!(!r_group.recover().waits_for_choice());

    // (g) changeOption pause-metadata=true on a paused torrent with known files
    restored.request_man.pause_group(gid).expect("pause again");
    assert!(!r_group.recover().waits_for_choice());
    restored
        .request_man
        .change_group_options(
            &gid.to_hex_string(),
            HashMap::from([("pause-metadata".to_string(), serde_json::json!("true"))]),
        )
        .expect("changeOption pause-metadata");
    assert!(r_group.recover().waits_for_choice());

    ActiveSessionManager::new(session_path.clone())
        .save_session_of(&restored.request_man)
        .await
        .expect("save after changeOption");

    // (d) restored entry saved with error/timeout status + pause-metadata=true still comes back paused and waiting
    let saved_text = std::fs::read_to_string(&session_path).expect("read session");
    let errored_text = saved_text
        .replace(" PAUSE=true\n", "")
        .replace(" STATUS=paused\n", " STATUS=error\n");
    assert!(!errored_text.contains("PAUSE=true") && errored_text.contains(" STATUS=error\n"));
    std::fs::write(&session_path, errored_text).expect("write modified session");

    let restored_again = App::new();
    restored_again
        .config
        .write()
        .await
        .set_global_option(
            "input-file",
            OptionValue::Str(session_path.to_string_lossy().into_owned()),
        )
        .await
        .expect("set input-file");
    assert_eq!(restored_again.restore_session().await.expect("restore again"), 1);
    let r2 = restored_again.request_man.find_group(gid).expect("restored again");
    let g2 = r2.recover();
    assert_eq!(g2.status(), DownloadStatus::Paused);
    assert!(g2.waits_for_choice());
    assert_eq!(g2.total_length(), 4096);
}

#[cfg(feature = "bittorrent")]
#[tokio::test]
async fn wait_for_choice_restores_all_four_states_without_starting_any() {
    use crate::app::App;
    use aria2_core::config::OptionValue;
    use aria2_core::request::request_group::{DownloadOptions, DownloadStatus, GroupId};
    use aria2_core::session::active_session::ActiveSessionManager;

    let mut torrent = b"d8:announce0:4:infod6:lengthi4096e4:name8:test.bin12:piece lengthi4096e6:pieces20:".to_vec();
    torrent.extend_from_slice(&[0u8; 20]);
    torrent.extend_from_slice(b"ee");

    let temp_dir = tempfile::tempdir().expect("temp dir");
    let session_path = temp_dir.path().join("session.txt");

    let app = App::new();
    let gid1 = GroupId::new(911); // pause-metadata=true, known desc, not paused
    let gid2 = GroupId::new(912); // paused, pause-metadata=false, known desc, select-file=1
    let gid3 = GroupId::new(913); // paused, pause-metadata=true, no desc yet
    let gid4 = GroupId::new(914); // waiting, pause-metadata=false, known desc, select-file=1

    let base_dir = Some(temp_dir.path().to_string_lossy().into_owned());
    app.request_man
        .add_group_with_gid(
            gid1,
            vec!["magnet:?xt=urn:btih:0000000000000000000000000000000000000911".to_string()],
            DownloadOptions {
                dir: base_dir.clone(),
                pause_metadata: true,
                ..DownloadOptions::default()
            },
        )
        .unwrap();
    app.request_man
        .find_group(gid1)
        .unwrap()
        .recover_mut()
        .set_bt_metadata_data(torrent.clone());

    app.request_man
        .add_group_with_gid(
            gid2,
            vec!["magnet:?xt=urn:btih:0000000000000000000000000000000000000912".to_string()],
            DownloadOptions {
                dir: base_dir.clone(),
                pause_metadata: false,
                select_file: Some("1".to_string()),
                ..DownloadOptions::default()
            },
        )
        .unwrap();
    app.request_man
        .find_group(gid2)
        .unwrap()
        .recover_mut()
        .set_bt_metadata_data(torrent.clone());
    app.request_man.pause_group(gid2).unwrap();

    app.request_man
        .add_group_with_gid(
            gid3,
            vec!["magnet:?xt=urn:btih:0000000000000000000000000000000000000913".to_string()],
            DownloadOptions {
                dir: base_dir.clone(),
                pause_metadata: true,
                ..DownloadOptions::default()
            },
        )
        .unwrap();
    app.request_man.pause_group(gid3).unwrap();

    app.request_man
        .add_group_with_gid(
            gid4,
            vec!["magnet:?xt=urn:btih:0000000000000000000000000000000000000914".to_string()],
            DownloadOptions {
                dir: base_dir,
                pause_metadata: false,
                select_file: Some("1".to_string()),
                ..DownloadOptions::default()
            },
        )
        .unwrap();
    app.request_man
        .find_group(gid4)
        .unwrap()
        .recover_mut()
        .set_bt_metadata_data(torrent);

    ActiveSessionManager::new(session_path.clone())
        .save_session_of(&app.request_man)
        .await
        .expect("save session");

    // Without wait_for_choice: gid4 is waiting and gets promoted; gid2 does not wait for choice.
    let without = App::new();
    without
        .config
        .write()
        .await
        .set_global_option(
            "input-file",
            OptionValue::Str(session_path.to_string_lossy().into_owned()),
        )
        .await
        .unwrap();
    assert_eq!(without.restore_session().await.unwrap(), 4);
    assert!(!without.request_man.find_group(gid2).unwrap().recover().waits_for_choice());
    assert_eq!(
        without.request_man.find_group(gid4).unwrap().recover().status(),
        DownloadStatus::Waiting
    );
    let promoted = without.request_man.fill_from_reserver();
    assert_eq!(promoted.len(), 1);
    assert_eq!(promoted[0].recover().gid(), gid4);

    // With wait_for_choice: none is started, even with StartPermits enabled.
    let mut with_list = App::new();
    with_list.wait_for_choice(vec![
        gid1.to_hex_string(),
        gid2.to_hex_string(),
        gid3.to_hex_string(),
        gid4.to_hex_string(),
    ]);
    with_list
        .config
        .write()
        .await
        .set_global_option(
            "input-file",
            OptionValue::Str(session_path.to_string_lossy().into_owned()),
        )
        .await
        .unwrap();
    assert_eq!(with_list.restore_session().await.unwrap(), 4);

    for gid in [gid1, gid2, gid4] {
        let g = with_list.request_man.find_group(gid).unwrap();
        let g = g.recover();
        assert_eq!(g.status(), DownloadStatus::Paused);
        assert!(g.waits_for_choice());
        assert_eq!(g.total_length(), 4096);
        assert!(g.options().select_file.is_none());
    }
    {
        let g3 = with_list.request_man.find_group(gid3).unwrap();
        let g3 = g3.recover();
        assert_eq!(g3.status(), DownloadStatus::Paused);
        assert!(g3.options().pause_metadata);
        assert!(g3.options().select_file.is_none());
    }

    assert!(with_list.request_man.fill_from_reserver().is_empty());
    let permits = with_list.start_permits();
    permits.enable();
    for gid in [gid1, gid2, gid3, gid4] {
        permits.grant(gid);
    }
    assert!(with_list.request_man.fill_from_reserver().is_empty());
}

#[cfg(feature = "bittorrent")]
#[tokio::test]
async fn select_file_on_paused_and_waiting_shows_immediately_and_unpause_all_emits_only_changed() {
    use aria2_core::engine::bittorrent::download::command::prepare_group_metadata;
    use aria2_core::engine::engine_command::EngineCommand;
    use aria2_core::request::request_group::{DownloadOptions, DownloadStatus, GroupId};
    use aria2_rpc::backend::{BackendEvent, BackendRequest, RpcBackend};
    use std::collections::HashMap;

    let mut torrent = b"d8:announce0:4:infod5:filesl\
        d6:lengthi1024e4:pathl5:a.binee\
        d6:lengthi2048e4:pathl5:b.binee\
        d6:lengthi1024e4:pathl5:c.binee\
        e4:name5:three12:piece lengthi4096e6:pieces20:"
        .to_vec();
    torrent.extend_from_slice(&[0u8; 20]);
    torrent.extend_from_slice(b"ee");

    let group_man = Arc::new(aria2_core::request::request_group_man::RequestGroupMan::new());
    let (sender, mut receiver) = aria2_core::engine::engine_command::channel();
    let backend = CoreRpcBackend::new(
        Arc::clone(&group_man),
        sender,
        Arc::new(tokio::sync::RwLock::new(
            aria2_core::config::ConfigManager::new(),
        )),
        None,
        "test",
    );

    let gid_held = GroupId::new(921);
    let gid_queued = GroupId::new(922);
    let gid_plain = GroupId::new(923);

    for gid in [gid_held, gid_queued] {
        let opts = DownloadOptions {
            pause_metadata: gid == gid_held,
            index_out: Some("2=custom/second.bin".to_string()),
            ..DownloadOptions::default()
        };
        group_man
            .add_group_with_gid(gid, vec![format!("bt://{}", gid.to_hex_string())], opts.clone())
            .unwrap();
        let g = group_man.find_group(gid).unwrap();
        prepare_group_metadata(Arc::clone(&g), &torrent, &opts, None, &[]).unwrap();
        g.recover_mut().set_bt_metadata_data(torrent.clone());
    }
    group_man.pause_group(gid_held).unwrap();

    group_man
        .add_group_with_gid(
            gid_plain,
            vec!["https://example.test/plain.bin".to_string()],
            DownloadOptions::default(),
        )
        .unwrap();
    group_man.pause_group(gid_plain).unwrap();

    // #782: choosing file 2 of 3 on held (paused) and queued (waiting) shows only file 2 immediately,
    // even while another caller holds a clone of the context Arc, preserving index-out paths.
    let summary_mode = StatusFileMode::from_keys(&["pathweftFiles".to_string()]);
    for gid in [gid_held, gid_queued] {
        let _held_arc = group_man
            .find_group(gid)
            .unwrap()
            .recover()
            .get_download_context()
            .expect("context present");
        group_man
            .change_group_options(
                &gid.to_hex_string(),
                HashMap::from([("select-file".to_string(), serde_json::json!("2"))]),
            )
            .unwrap();
        let g = group_man.find_group(gid).unwrap();
        let g = g.recover();
        let files = build_file_infos(&g, 0);
        assert_eq!(files.len(), 3);
        assert!(!files[0].selected && files[1].selected && !files[2].selected);
        assert!(files[1].path.ends_with("second.bin"));

        if gid == gid_queued {
            let st = CoreRpcBackend::status_from_group_mode(&g, &gid.to_hex_string(), summary_mode);
            let sel = st.pathweft_files.as_ref().unwrap().selected.as_ref().unwrap();
            assert_eq!(sel.len(), 1);
            assert_eq!(sel[0].index, 2);
        }
    }

    // #765/#772: UnpauseAll emits DownloadStart only for gid_plain (not gid_held), and sends Wake.
    let res = backend.execute(BackendRequest::UnpauseAll).await.unwrap();
    assert_eq!(
        res.events,
        vec![BackendEvent::DownloadStart(gid_plain.to_hex_string())]
    );
    assert!(matches!(receiver.try_recv(), Ok(EngineCommand::Wake)));
    assert_eq!(
        group_man.find_group(gid_held).unwrap().recover().status(),
        DownloadStatus::Paused
    );
    assert_eq!(
        group_man.find_group(gid_plain).unwrap().recover().status(),
        DownloadStatus::Waiting
    );
}

#[cfg(feature = "bittorrent")]
#[tokio::test]
async fn unpause_chosen_respects_choice_hold_and_unpause_does_not_replay_over_later_pause() {
    use aria2_core::engine::bittorrent::download::command::prepare_group_metadata;
    use aria2_core::engine::engine_command::EngineCommand;
    use aria2_core::request::request_group::{DownloadOptions, DownloadStatus, GroupId, MetadataInfo};
    use aria2_rpc::backend::{BackendEvent, BackendRequest, BackendResponse, RpcBackend};

    let mut torrent =
        b"d8:announce0:4:infod6:lengthi4096e4:name8:hold.bin12:piece lengthi4096e6:pieces20:"
            .to_vec();
    torrent.extend_from_slice(&[0u8; 20]);
    torrent.extend_from_slice(b"ee");

    let group_man = Arc::new(aria2_core::request::request_group_man::RequestGroupMan::new());
    let (sender, mut receiver) = aria2_core::engine::engine_command::channel();
    let backend = CoreRpcBackend::new(
        Arc::clone(&group_man),
        sender,
        Arc::new(tokio::sync::RwLock::new(
            aria2_core::config::ConfigManager::new(),
        )),
        None,
        "test",
    );

    // Description and hold arrive before unpauseChosen -> left: true, still Paused, no DownloadStart.
    let gid_wait = GroupId::new(931);
    let opts = DownloadOptions {
        pause_metadata: true,
        ..DownloadOptions::default()
    };
    group_man
        .add_group_with_gid(
            gid_wait,
            vec!["magnet:?xt=urn:btih:0000000000000000000000000000000000000931".to_string()],
            opts.clone(),
        )
        .unwrap();
    let g_wait = group_man.find_group(gid_wait).unwrap();
    prepare_group_metadata(Arc::clone(&g_wait), &torrent, &opts, None, &[]).unwrap();
    {
        let mut g = g_wait.recover_mut();
        g.set_bt_metadata_data(torrent.clone());
        g.pause().unwrap();
    }

    let res = backend
        .execute(BackendRequest::UnpauseChosen {
            gid: gid_wait.to_hex_string(),
        })
        .await
        .unwrap();
    assert!(matches!(
        res.response,
        BackendResponse::UnpauseChosen { left: true, .. }
    ));
    assert!(res.events.is_empty());
    assert_eq!(g_wait.recover().status(), DownloadStatus::Paused);
    assert!(g_wait.recover().waits_for_choice());

    // Explicit aria2.unpause starts the waiting row and sends Wake (not a second Unpause).
    let res = backend
        .execute(BackendRequest::Unpause {
            gid: gid_wait.to_hex_string(),
        })
        .await
        .unwrap();
    assert_eq!(
        res.events,
        vec![BackendEvent::DownloadStart(gid_wait.to_hex_string())]
    );
    assert!(matches!(receiver.try_recv(), Ok(EngineCommand::Wake)));
    assert_eq!(g_wait.recover().status(), DownloadStatus::Waiting);

    // Calling unpauseChosen on a Waiting row returns left: false with no DownloadStart event.
    let res = backend
        .execute(BackendRequest::UnpauseChosen {
            gid: gid_wait.to_hex_string(),
        })
        .await
        .unwrap();
    assert!(matches!(
        res.response,
        BackendResponse::UnpauseChosen { left: false, .. }
    ));
    assert!(res.events.is_empty());

    // Pause after unpauseChosen: draining the queued Wake does not undo the pause.
    let gid_plain = GroupId::new(932);
    group_man
        .add_group_with_gid(
            gid_plain,
            vec!["https://example.test/plain.bin".to_string()],
            DownloadOptions::default(),
        )
        .unwrap();
    group_man.pause_group(gid_plain).unwrap();

    let res = backend
        .execute(BackendRequest::UnpauseChosen {
            gid: gid_plain.to_hex_string(),
        })
        .await
        .unwrap();
    assert!(matches!(
        res.response,
        BackendResponse::UnpauseChosen { left: false, .. }
    ));
    assert_eq!(
        res.events,
        vec![BackendEvent::DownloadStart(gid_plain.to_hex_string())]
    );
    group_man.pause_group(gid_plain).unwrap();
    // Queue holds only Wake, never a replayed EngineCommand::Unpause.
    assert!(matches!(receiver.try_recv(), Ok(EngineCommand::Wake)));
    assert_eq!(
        group_man.find_group(gid_plain).unwrap().recover().status(),
        DownloadStatus::Paused
    );

    // Unknown GID returns the same error as unpause.
    assert!(
        backend
            .execute(BackendRequest::UnpauseChosen {
                gid: "0000000000009999".to_string(),
            })
            .await
            .is_err()
    );

    // #788: single-file context keeps its sole entry requested even when select-file=2 is applied live.
    group_man
        .change_group_options(
            &gid_wait.to_hex_string(),
            std::collections::HashMap::from([("select-file".to_string(), serde_json::json!("2"))]),
        )
        .unwrap();
    let files = build_file_infos(&g_wait.recover(), 0);
    assert_eq!(files.len(), 1);
    assert!(files[0].selected);

    // #766: unpauseChosen on a metalink metadata group must not resume a related payload that waits for a choice.
    let gid_meta = GroupId::new(933);
    let gid_payload = GroupId::new(934);
    group_man
        .add_group_with_gid(
            gid_meta,
            vec!["https://example.test/meta.torrent".to_string()],
            DownloadOptions::default(),
        )
        .unwrap();
    group_man
        .add_group_with_gid(
            gid_payload,
            vec![format!("bt://{}", gid_meta.to_hex_string())],
            opts.clone(),
        )
        .unwrap();
    let g_meta = group_man.find_group(gid_meta).unwrap();
    let g_payload = group_man.find_group(gid_payload).unwrap();
    g_meta.recover().set_belongs_to_gid(gid_payload);
    // The two are related only when the payload names its metadata too.
    g_payload.recover().set_metadata_info(MetadataInfo::new(gid_meta, "https://example.test/meta.torrent"));
    prepare_group_metadata(Arc::clone(&g_payload), &torrent, &opts, None, &[]).unwrap();
    {
        let mut p = g_payload.recover_mut();
        p.set_bt_metadata_data(torrent);
        p.pause().unwrap();
    }
    group_man.pause_group(gid_meta).unwrap();

    let res = backend
        .execute(BackendRequest::UnpauseChosen {
            gid: gid_meta.to_hex_string(),
        })
        .await
        .unwrap();
    assert!(matches!(
        res.response,
        BackendResponse::UnpauseChosen { left: false, .. }
    ));
    assert_eq!(g_meta.recover().status(), DownloadStatus::Waiting);
    assert_eq!(g_payload.recover().status(), DownloadStatus::Paused);
    assert!(g_payload.recover().waits_for_choice());
}

/// #841: known from the description or from the magnet that was made of it, also when the description is lost later.
#[cfg(feature = "bittorrent")]
#[test]
fn a_private_torrent_is_told_and_saved_as_one() {
    use aria2_core::engine::bittorrent::download::command::prepare_group_metadata;
    use aria2_core::request::request_group::{DownloadOptions, GroupId, RequestGroup};
    use std::sync::{Arc, RwLock};

    const LOOKUPS: [&str; 4] = [
        "enable-dht",
        "enable-dht6",
        "enable-peer-exchange",
        "bt-enable-lpd",
    ];
    let magnet = "magnet:?xt=urn:btih:abc123def45678901234567890abcdef12345678";
    let marked = format!("{magnet}&x.private=1");
    for (uri, described, private) in [
        ("bt://1", Some("7:privatei1e"), true),
        ("bt://1", Some(""), false),
        (magnet, None, false),
        (marked.as_str(), None, true),
    ] {
        let options = DownloadOptions {
            enable_dht6: true,
            bt_enable_lpd: true,
            ..DownloadOptions::default()
        };
        let mut group = RequestGroup::new(GroupId::new(7), vec![uri.to_string()], options.clone());
        group.set_option_snapshot(LOOKUPS.map(|name| (name.to_string(), "true".into())).into());
        let group = Arc::new(RwLock::new(group));
        if let Some(more) = described {
            let hash = "h".repeat(20);
            let torrent = format!(
                "d8:announce18:http://127.0.0.1/a4:infod6:lengthi5e4:name1:f12:piece lengthi16384e6:pieces20:{hash}{more}ee"
            );
            prepare_group_metadata(Arc::clone(&group), torrent.as_bytes(), &options, None, &[])
                .unwrap();
        }
        let group = group.read().unwrap();
        let told = private.then_some("true");
        let live = CoreRpcBackend::status_from_group(&group, "7");
        assert_eq!(live.pathweft_private.as_deref(), told, "{uri}");
        let result = group.create_download_result();
        let ended = CoreRpcBackend::status_from_result_mode(&result, StatusFileMode::full());
        assert_eq!(ended.pathweft_private.as_deref(), told, "{uri}");

        let (typed, snapshot) = group.options_to_save();
        let typed = [
            typed.enable_dht,
            typed.enable_dht6,
            typed.enable_peer_exchange,
            typed.bt_enable_lpd,
        ];
        assert_eq!(typed, [!private; 4], "{uri}");
        let value = serde_json::json!((!private).to_string());
        for options in [&snapshot.unwrap(), result.option_snapshot().unwrap()] {
            assert!(
                LOOKUPS.iter().all(|name| options[*name] == value),
                "{uri}: {options:?}"
            );
        }
    }
}
