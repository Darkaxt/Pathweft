//! A session with torrent descriptions over restarts of the application.

use super::App;
use aria2_core::config::OptionValue;
use aria2_core::request::request_group::{DownloadOptions, GroupId, RequestGroup};
use aria2_core::session::bt_metadata_store::{
    BT_METADATA_DATA_KEY, BT_METADATA_REF_KEY, BtMetadata, torrents_dir_for_session,
};
use aria2_core::session::session_serializer::{group_to_entry, save_to_file_with_entries};
use aria2_core::util::rwlock_ext::RwLockRecover;
use std::path::Path;
use std::sync::{Arc, RwLock};
use tempfile::TempDir;

/// An application that reads and writes this session, as the service does.
async fn app_with(session: &Path) -> App {
    let app = App::new();
    for name in ["input-file", "save-session"] {
        app.config
            .write()
            .await
            .set_global_option(
                name,
                OptionValue::Str(session.to_string_lossy().into_owned()),
            )
            .await
            .expect("configure the session");
    }
    app
}

fn group(gid: u64, uri: &str, description: Option<&[u8]>) -> RequestGroup {
    let group = RequestGroup::new(
        GroupId::new(gid),
        vec![uri.to_string()],
        DownloadOptions::default(),
    );
    if let Some(description) = description {
        group.set_bt_metadata_data(description.to_vec());
    }
    group
}

fn held(app: &App, gid: u64) -> Arc<RwLock<RequestGroup>> {
    app.request_man
        .find_group(GroupId::new(gid))
        .expect("the download is in the list")
}

fn description(app: &App, gid: u64) -> Option<BtMetadata> {
    held(app, gid).recover().bt_metadata_data()
}

#[tokio::test]
async fn an_old_session_with_the_text_inside_is_changed_over_at_the_next_save() {
    let dir = TempDir::new().unwrap();
    let session = dir.path().join("session.txt");
    let bytes = vec![7u8; 1024 * 1024];
    let entries: Vec<_> = (1..=2)
        .map(|gid| {
            let group = group(gid, &format!("bt://{gid:016x}"), Some(&bytes));
            group_to_entry(&group).expect("an entry")
        })
        .collect();
    save_to_file_with_entries(&session, &entries).await.unwrap();
    let old = std::fs::read_to_string(&session).unwrap();
    assert!(old.contains(BT_METADATA_DATA_KEY) && old.len() > 4 * bytes.len());

    let app = app_with(&session).await;
    assert_eq!(app.restore_session().await.unwrap(), 2);
    let (first, second) = (description(&app, 1).unwrap(), description(&app, 2).unwrap());
    assert_eq!(&first[..], &bytes[..]);
    assert!(Arc::ptr_eq(&first.bytes(), &second.bytes()), "one copy in memory");
    assert_eq!(app.save_session_on_shutdown().await.unwrap(), Some(2));
    let new = std::fs::read_to_string(&session).unwrap();
    assert!(!new.contains(BT_METADATA_DATA_KEY));
    assert_eq!(new.matches(BT_METADATA_REF_KEY).count(), 2);
    assert!(new.len() < 10_000, "{} bytes", new.len());

    let app = app_with(&session).await;
    assert_eq!(app.restore_session().await.unwrap(), 2);
    for gid in [1, 2] {
        assert_eq!(description(&app, gid).as_deref(), Some(&bytes[..]));
    }
}

/// For a look at the peak memory of the process: 36 downloads that each have the same description of 3 MB, as 17 MB of text.
#[tokio::test]
#[ignore = "writes 610 MB; run it alone and read the peak memory"]
async fn an_old_session_of_610_mb_is_read_and_changed_over() {
    use std::io::Write;

    let dir = TempDir::new().unwrap();
    let session = dir.path().join("session.txt");
    {
        // In pieces, so that writing it does not count. The text is base64 of the list [7,200,200, … ,7].
        let mut file = std::io::BufWriter::new(std::fs::File::create(&session).unwrap());
        for gid in 1..=36 {
            write!(file, "bt://{gid:016x}\n GID={gid:016x}\n {BT_METADATA_DATA_KEY}=Wzcs").unwrap();
            for _ in 0..1_060_000 {
                file.write_all(b"MjAwLDIwMCwyMDAs").unwrap();
            }
            file.write_all(b"IDdd\n\n").unwrap();
        }
        file.flush().unwrap();
    }
    let old = std::fs::metadata(&session).unwrap().len();
    assert!(old > 610_000_000, "{old}");
    let app = app_with(&session).await;
    assert_eq!(app.restore_session().await.unwrap(), 36);
    assert!(Arc::ptr_eq(&description(&app, 1).unwrap().bytes(), &description(&app, 36).unwrap().bytes()));
    assert_eq!(app.save_session_on_shutdown().await.unwrap(), Some(36));
    let new = std::fs::metadata(&session).unwrap().len();
    assert!(new < 100_000, "{new}");
}

#[tokio::test]
async fn a_missing_and_a_damaged_description_harm_no_download_and_can_come_back() {
    let dir = TempDir::new().unwrap();
    let session = dir.path().join("session.txt");
    let (missing, damaged) = (b"description-one".as_slice(), b"description-two".as_slice());
    let magnet = "magnet:?xt=urn:btih:abc123def45678901234567890abcdef12345678";
    let app = app_with(&session).await;
    for group in [
        group(1, "bt://0000000000000001", Some(missing)),
        group(2, magnet, Some(damaged)),
        group(3, "https://example.test/plain.bin", None),
    ] {
        app.request_man.add_group_arc(Arc::new(RwLock::new(group)));
    }
    assert_eq!(app.save_session_on_shutdown().await.unwrap(), Some(3));

    let folder = torrents_dir_for_session(&session);
    let path_of = |bytes: &[u8]| folder.join(BtMetadata::from_slice(bytes).sha256());
    std::fs::remove_file(path_of(missing)).unwrap();
    std::fs::write(path_of(damaged), vec![0u8; damaged.len()]).unwrap();

    let app = app_with(&session).await;
    assert_eq!(app.restore_session().await.unwrap(), 3);
    assert!(description(&app, 1).is_none() && description(&app, 2).is_none());
    assert_eq!(held(&app, 2).recover().uris()[0].as_ref(), magnet);
    assert_eq!(app.save_session_on_shutdown().await.unwrap(), Some(3));
    let text = std::fs::read_to_string(&session).unwrap();
    for bytes in [missing, damaged] {
        assert!(text.contains(BtMetadata::from_slice(bytes).sha256()));
    }

    // The magnet link has fetched its description again, and the other file is back.
    held(&app, 2)
        .recover()
        .set_bt_metadata_data(damaged.to_vec());
    assert_eq!(app.save_session_on_shutdown().await.unwrap(), Some(3));
    assert_eq!(std::fs::read(path_of(damaged)).unwrap(), damaged);
    std::fs::write(path_of(missing), missing).unwrap();
    let app = app_with(&session).await;
    assert_eq!(app.restore_session().await.unwrap(), 3);
    assert_eq!(description(&app, 1).as_deref(), Some(missing));
    assert_eq!(description(&app, 2).as_deref(), Some(damaged));
}

#[cfg(feature = "metalink")]
#[tokio::test]
async fn a_metalink_torrent_that_has_not_begun_keeps_its_description_over_restarts() {
    use aria2_core::engine::metalink::request_graph::MetalinkRequestGraph;

    let dir = TempDir::new().unwrap();
    let session = dir.path().join("session.txt");
    let bytes = b"d8:announce27:http://127.0.0.1:1/announce4:infod6:lengthi0e4:name9:empty.bin12:piece lengthi16384e6:pieces0:7:privatei1eee";
    let graph = MetalinkRequestGraph::new_memory_with_fallback(
        "https://example.test/payload.torrent",
        "payload.bin",
        &DownloadOptions {
            dir: Some(dir.path().to_string_lossy().into_owned()),
            out: Some("payload.bin".to_string()),
            ..Default::default()
        },
        GroupId::new(0x30),
        GroupId::new(0x40),
        vec!["https://mirror.example.test/payload.bin".to_string()],
    )
    .expect("graph");
    let app = app_with(&session).await;
    app.request_man.add_metalink_graph(graph).expect("queued");
    held(&app, 0x40)
        .recover()
        .set_bt_metadata_data(bytes.to_vec());
    assert_eq!(app.save_session_on_shutdown().await.unwrap(), Some(1));

    let meta = BtMetadata::from_slice(bytes);
    let file = torrents_dir_for_session(&session).join(meta.sha256());
    let aside = dir.path().join("aside");
    for readable in [true, false, true] {
        if !readable {
            std::fs::rename(&file, &aside).unwrap();
        }
        let app = app_with(&session).await;
        assert_eq!(app.restore_session().await.unwrap(), 2);
        assert_eq!(
            held(&app, 0x30).recover().in_memory_data().is_some(),
            readable
        );
        assert!(
            held(&app, 0x40).recover().is_private_torrent(),
            "readable: {readable}"
        );
        assert_eq!(app.save_session_on_shutdown().await.unwrap(), Some(1));
        let text = std::fs::read_to_string(&session).unwrap();
        assert!(text.contains(meta.sha256()), "readable: {readable}");
        if !readable {
            std::fs::rename(&aside, &file).unwrap();
        }
        assert!(file.exists(), "readable: {readable}");
    }
}

/// A torrent of two files, each with an address to fetch it from as well when `web_seed` is given.
fn two_files(web_seed: Option<&str>) -> Vec<u8> {
    let seed = web_seed.map_or(String::new(), |uri| format!("8:url-list{}:{uri}", uri.len()));
    let mut torrent = b"d8:announce27:http://127.0.0.1:1/announce4:infod5:filesld6:lengthi500e4:pathl5:a.txteed6:lengthi524e4:pathl5:b.txteee4:name3:two12:piece lengthi1024e6:pieces20:".to_vec();
    torrent.extend([1u8; 20]);
    torrent.push(b'e');
    torrent.extend(seed.into_bytes());
    torrent.push(b'e');
    torrent
}

/// Pathweft (#854). The second list of each is one from before this was kept.
#[tokio::test]
async fn a_private_torrent_is_known_while_its_description_cannot_be_read() {
    let magnet = "magnet:?xt=urn:btih:abc123def45678901234567890abcdef12345678";
    let public = two_files(None);
    let mut private = public[..public.len() - 2].to_vec();
    private.extend(b"7:privatei1eee");
    for (torrent, is_private) in [(&private, true), (&public, false)] {
        let dir = TempDir::new().unwrap();
        let session = dir.path().join("session.txt");
        let mut app = app_with(&session).await;
        let learned = group(1, magnet, Some(torrent));
        assert_eq!(learned.is_private_torrent(), is_private);
        app.request_man
            .add_group_arc(Arc::new(RwLock::new(learned)));
        assert_eq!(app.save_session_on_shutdown().await.unwrap(), Some(1));
        let folder = torrents_dir_for_session(&session);
        let file = folder.join(BtMetadata::from_slice(torrent).sha256());
        std::fs::remove_file(&file).unwrap();

        // The second time it is known from the list alone.
        for round in 1..=2 {
            app = app_with(&session).await;
            assert_eq!(app.restore_session().await.unwrap(), 1);
            assert!(description(&app, 1).is_none());
            let group = held(&app, 1);
            assert_eq!(group.recover().is_private_torrent(), is_private, "{round}");
            assert_eq!(group.recover().options().enable_dht, !is_private, "{round}");
            assert_eq!(app.save_session_on_shutdown().await.unwrap(), Some(1));
        }

        let saved = std::fs::read_to_string(&session).unwrap();
        assert_eq!(saved.contains("aria2-rust-private=true"), is_private);
        std::fs::write(&session, saved.replace(" aria2-rust-private=true\n", "")).unwrap();
        for readable in [false, true] {
            if readable {
                std::fs::write(&file, torrent).unwrap();
            }
            app = app_with(&session).await;
            assert_eq!(app.restore_session().await.unwrap(), 1);
            // Switched-off options alone say nothing.
            let known = held(&app, 1).recover().is_private_torrent();
            assert_eq!(known, is_private && readable, "readable: {readable}");
        }
    }
}

#[tokio::test]
async fn a_paused_torrent_with_its_second_file_chosen_stays_over_every_save() {
    use aria2_core::engine::bittorrent::download::command::prepare_group_metadata;

    let magnet = "magnet:?xt=urn:btih:abc123def45678901234567890abcdef12345678";
    let cases = [
        ("bt://0000000000000007", None),
        (magnet, Some("http://127.0.0.1:1/seed/")),
    ];
    for (uri, web_seed) in cases {
        let dir = TempDir::new().unwrap();
        let session = dir.path().join("session.txt");
        let torrent = two_files(web_seed);
        let options = DownloadOptions {
            dir: Some(dir.path().to_string_lossy().into_owned()),
            select_file: Some("2".to_string()),
            ..Default::default()
        };
        let group = RequestGroup::new(GroupId::new(7), vec![uri.to_string()], options.clone());
        group.set_bt_metadata_data(torrent.clone());
        let group = Arc::new(RwLock::new(group));
        prepare_group_metadata(
            Arc::clone(&group),
            &torrent,
            &options,
            options.dir.as_deref(),
            &[],
        )
        .expect("the files of the torrent");
        let mut app = app_with(&session).await;
        app.request_man.add_group_arc(group);
        app.request_man.pause_group(GroupId::new(7)).unwrap();

        for round in 1..=3 {
            assert_eq!(app.save_session_on_shutdown().await.unwrap(), Some(1), "{uri}, {round}");
            app = app_with(&session).await;
            assert_eq!(app.restore_session().await.unwrap(), 1, "{uri}, {round}");
            assert_eq!(description(&app, 7).as_deref(), Some(&torrent[..]));
            let group = held(&app, 7);
            let group = group.recover();
            assert_eq!(group.uris()[0].as_ref(), uri);
            assert_eq!(group.options().select_file.as_deref(), Some("2"));
            assert!(group.status().is_paused());
        }
    }
}

#[cfg(feature = "metalink")]
const EMPTY_FILE: &[u8] = b"d8:announce27:http://127.0.0.1:1/announce4:infod6:lengthi0e4:name9:empty.bin12:piece lengthi16384e6:pieces0:ee";

/// Saves link lists' torrents with the same description; the address of that answers nothing.
#[cfg(feature = "metalink")]
async fn save_link_lists(dir: &Path, paused: bool, gids: &[(u64, u64)]) -> std::path::PathBuf {
    use aria2_core::engine::metalink::request_graph::MetalinkRequestGraph;

    let session = dir.join("session.txt");
    let app = app_with(&session).await;
    for (metadata, payload) in gids {
        let options = DownloadOptions {
            allow_overwrite: true,
            dir: Some(dir.to_string_lossy().into_owned()),
            out: Some("empty.bin".to_string()),
            enable_dht: false,
            enable_public_trackers: false,
            seed_time: Some(0.0),
            max_retries: 1,
            pause: paused,
            ..Default::default()
        };
        let graph = MetalinkRequestGraph::new_memory(
            "http://127.0.0.1:1/empty.torrent",
            "empty.bin",
            &options,
            GroupId::new(*metadata),
            GroupId::new(*payload),
        )
        .expect("graph");
        app.request_man.add_metalink_graph(graph).expect("queued");
        held(&app, *payload)
            .recover()
            .set_bt_metadata_data(EMPTY_FILE.to_vec());
    }
    assert_eq!(app.save_session_on_shutdown().await.unwrap(), Some(gids.len()));
    session
}

#[cfg(feature = "metalink")]
#[tokio::test]
async fn paused_link_lists_with_one_torrent_hold_it_once() {
    let dir = TempDir::new().unwrap();
    let session = save_link_lists(dir.path(), true, &[(0x31, 0x41), (0x32, 0x42)]).await;
    let app = app_with(&session).await;
    assert_eq!(app.restore_session().await.unwrap(), 4);
    let first = held(&app, 0x31).recover().in_memory_data().unwrap();
    let second = held(&app, 0x32).recover().in_memory_data().unwrap();
    let saved = BtMetadata::from_slice(EMPTY_FILE).bytes();
    assert!(held(&app, 0x31).recover().status().is_paused());
    assert!(Arc::ptr_eq(&first, &second) && Arc::ptr_eq(&first, &saved));
}

#[cfg(feature = "metalink")]
#[test]
fn a_link_lists_torrent_starts_from_the_session_and_not_from_the_network() {
    use super::startup::{StartupInputs, StartupPlan};
    use aria2_core::request::request_group::DownloadStatus;

    for held_at_the_start in [false, true] {
        let (tell, told) = std::sync::mpsc::channel();
        // In a thread of its own: a download that waits for its own lock blocks the runtime, and no timeout of tokio's would tell.
        std::thread::spawn(move || {
            let runtime = tokio::runtime::Builder::new_multi_thread()
                .worker_threads(2)
                .enable_all()
                .build()
                .unwrap();
            runtime.block_on(async {
                let dir = TempDir::new().unwrap();
                let session = save_link_lists(dir.path(), false, &[(0x33, 0x43)]).await;
                let file = torrents_dir_for_session(&session)
                    .join(BtMetadata::from_slice(EMPTY_FILE).sha256());
                let aside = dir.path().join("aside");
                let app = app_with(&session).await;
                app.initialize_engine().await;
                if held_at_the_start {
                    std::fs::rename(&file, &aside).unwrap();
                }
                assert_eq!(app.restore_session().await.unwrap(), 2);
                if held_at_the_start {
                    std::fs::rename(&aside, &file).unwrap();
                }
                let plan = StartupPlan::resolve(StartupInputs {
                    has_initial_downloads: true,
                    has_input_file: false,
                    restored_tasks: 0,
                    tui: false,
                    configured_rpc: false,
                    explicit_rpc: None,
                })
                .unwrap();
                app.run_engine(plan, false, false, None, None).await.unwrap();
                for gid in [0x33, 0x43] {
                    let result = app
                        .request_man
                        .find_stopped_result(&GroupId::new(gid).to_hex_string())
                        .expect("it has ended");
                    assert_eq!(result.status, DownloadStatus::Complete, "{gid:x}");
                }
                assert!(dir.path().join("empty.bin").exists());
            });
            tell.send(()).unwrap();
        });
        told.recv_timeout(std::time::Duration::from_secs(90))
            .unwrap_or_else(|_| panic!("not complete; held at the start: {held_at_the_start}"));
    }
}

/// #864: a followed private torrent whose description file is removed before
/// restore keeps its hash, trackers (one tracker per tier in the recovery
/// magnet), web seed, and private mark across two real save/restore cycles.
#[tokio::test]
async fn followed_private_torrent_without_description_keeps_hash_trackers_web_seed_and_private_mark() {
    use aria2_core::engine::bittorrent::download::command::prepare_group_metadata;

    let dir = tempfile::tempdir().unwrap();
    let session = dir.path().join("session.txt");
    let tier1 = "http://tracker1.invalid/announce";
    let tier2 = "http://tracker2.invalid/announce";
    let web_seed = "https://seed.invalid/item.bin";
    let torrent = format!(
        "d8:announce{}:{tier1}13:announce-listll{}:{tier1}el{}:{tier2}ee8:url-list{}:{web_seed}4:infod6:lengthi16384e4:name8:item.bin12:piece lengthi16384e6:pieces20:012345678901234567897:privatei1eee",
        tier1.len(),
        tier1.len(),
        tier2.len(),
        web_seed.len(),
    )
    .into_bytes();

    let options = DownloadOptions {
        dir: Some(dir.path().to_string_lossy().into_owned()),
        ..Default::default()
    };
    let group = Arc::new(RwLock::new(RequestGroup::new(
        GroupId::new(8649),
        vec![web_seed.to_string()],
        options.clone(),
    )));
    let meta = prepare_group_metadata(
        Arc::clone(&group),
        &torrent,
        &options,
        options.dir.as_deref(),
        &[],
    )
    .expect("prepare torrent metadata");
    let expected_hash = meta.info_hash.as_hex();
    group.recover().set_parsed_bt_metadata(torrent, &meta);

    let mut app = app_with(&session).await;
    app.request_man.add_group_arc(group);
    app.request_man.pause_group(GroupId::new(8649)).unwrap();
    assert_eq!(app.save_session_on_shutdown().await.unwrap(), Some(1));

    // Remove the saved description sidecar directory before restoring.
    let torrents_dir = dir.path().join("session.txt-torrents");
    if torrents_dir.exists() {
        std::fs::remove_dir_all(&torrents_dir).unwrap();
    }

    for round in 1..=2 {
        app = app_with(&session).await;
        assert_eq!(app.restore_session().await.unwrap(), 1, "round {round}");
        {
            let g_lock = held(&app, 8649);
            let g = g_lock.recover();
            assert_eq!(
                g.get_bt_info_hash_hex().as_deref(),
                Some(expected_hash.as_str()),
                "round {round}: hash"
            );
            // Tiers become one tracker per tier in the recovery magnet.
            assert_eq!(
                g.own_trackers(),
                vec![vec![tier1.to_string()], vec![tier2.to_string()]],
                "round {round}: trackers"
            );
            assert!(
                g.uris().iter().any(|u| u.as_ref() == web_seed),
                "round {round}: web seed in {:?}",
                g.uris()
            );
            assert_eq!(g.web_seeds(), [web_seed], "round {round}: only the web seed is one");
            assert!(g.is_private_torrent(), "round {round}: private mark");
        }
        assert_eq!(app.save_session_on_shutdown().await.unwrap(), Some(1), "save round {round}");
    }
}

/// #844, #864: a torrent followed from an address, with a tracker of `http`. Its description is gone at the restart and it
/// fails then: the web seed is still told as one, and the tracker never.
#[tokio::test]
async fn a_followed_torrent_without_description_tells_its_web_seed_and_no_tracker_as_one() {
    use aria2_core::engine::bittorrent::torrent::post_download_handler::BtTorrentPostDownloadHandler;
    use aria2_core::engine::post_download_handler::{CompletedDownloadInfo, PostDownloadHandler};

    let seed = "https://seed.invalid/pub/";
    for (seeds, given) in [(vec![seed.to_string()], Some(seed)), (Vec::new(), None)] {
        let dir = TempDir::new().unwrap();
        let session = dir.path().join("session.txt");
        let info = CompletedDownloadInfo {
            content_type: None,
            file_path: None,
            options: Arc::new(DownloadOptions {
                dir: Some(dir.path().to_string_lossy().into_owned()),
                ..Default::default()
            }),
            gid: GroupId::new(864),
            in_memory_download: true,
            in_memory_data: Some(Arc::new(two_files(given))),
            base_uri: None,
        };
        let child = BtTorrentPostDownloadHandler::new()
            .create_child_groups(&info)
            .unwrap()
            .remove(0);
        let gid = child.recover().gid();
        assert_eq!(child.recover().web_seeds(), seeds);

        let mut app = app_with(&session).await;
        app.request_man.add_group_arc(child);
        app.request_man.pause_group(gid).unwrap();
        assert_eq!(app.save_session_on_shutdown().await.unwrap(), Some(1));
        std::fs::remove_dir_all(torrents_dir_for_session(&session)).unwrap();

        for round in 1..=2 {
            app = app_with(&session).await;
            assert_eq!(app.restore_session().await.unwrap(), 1, "round {round}");
            let group = held(&app, gid.value());
            let group = group.recover();
            assert_eq!(group.web_seeds(), seeds, "round {round}");
            assert_eq!(group.own_trackers(), [["http://127.0.0.1:1/announce"]], "round {round}");
            assert!(
                !group.uris().iter().any(|uri| uri.starts_with("http://127.0.0.1:1")),
                "round {round}: the tracker is a source in {:?}",
                group.uris()
            );
            drop(group);
            assert_eq!(app.save_session_on_shutdown().await.unwrap(), Some(1), "round {round}");
        }
        app.request_man.unpause_group(gid).unwrap();
        held(&app, gid.value()).recover().mark_error("failed".to_string());
        app.request_man.fill_from_reserver();
        app.request_man.remove_stopped_groups(None);
        let result = app.request_man.find_stopped_result(&gid.to_hex_string()).unwrap();
        assert_eq!(result.web_seeds(), seeds);
    }
}

/// #870: two of four stop for a lower limit. The list and the save after the first of them ended have the order of the start.
#[tokio::test]
async fn a_save_between_the_ends_of_two_stopped_downloads_keeps_their_order() {
    let dir = TempDir::new().unwrap();
    let session = dir.path().join("session.txt");
    let listed = |groups: Vec<Arc<RwLock<RequestGroup>>>| -> Vec<u64> {
        groups.iter().map(|group| group.recover().gid().value()).collect()
    };

    for first_to_end in [3, 4] {
        let app = app_with(&session).await;
        for gid in 1..=4 {
            let added = group(gid, &format!("http://192.0.2.1/{gid}.bin"), None);
            app.request_man.add_prepared_group(Arc::new(RwLock::new(added))).unwrap();
        }
        app.request_man.set_max_concurrent(4);
        for started in app.request_man.fill_from_reserver() {
            let mut started = started.recover_mut();
            started.start().unwrap();
            started.inc_commands();
        }
        app.request_man.set_max_concurrent(2);
        assert_eq!(app.request_man.reduce_to_limit(), 2);
        assert_eq!(listed(app.request_man.list_groups()), [1, 2, 3, 4], "none has ended");

        held(&app, first_to_end).recover().dec_commands();
        assert_eq!(app.request_man.requeue_non_terminal_groups(None), 1);
        assert_eq!(listed(app.request_man.list_groups()), [1, 2, 3, 4]);
        assert_eq!(listed(app.request_man.get_active_groups()), [1, 2]);
        assert_eq!(listed(app.request_man.get_waiting_groups()), [3, 4]);
        assert_eq!(app.save_session_on_shutdown().await.unwrap(), Some(4));

        let again = app_with(&session).await;
        assert_eq!(again.restore_session().await.unwrap(), 4);
        assert_eq!(listed(again.request_man.list_groups()), [1, 2, 3, 4], "{first_to_end} ended first");
        again.request_man.set_max_concurrent(2);
        assert_eq!(listed(again.request_man.fill_from_reserver()), [1, 2]);
        again.request_man.set_max_concurrent(3);
        assert_eq!(listed(again.request_man.fill_from_reserver()), [3]);
    }
}
