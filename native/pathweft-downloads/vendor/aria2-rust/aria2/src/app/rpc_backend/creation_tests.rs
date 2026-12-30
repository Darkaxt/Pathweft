use super::*;
use crate::app::App;
use aria2_core::config::{ConfigManager, OptionValue};
use aria2_core::request::request_group::DownloadStatus;
use aria2_core::session::active_session::ActiveSessionManager;
use aria2_rpc::backend::{BackendRequest, RpcBackend};
use serde_json::json;

fn three_files(name: &str) -> Vec<u8> {
    assert_eq!(name.len(), 5);
    let mut torrent = b"d8:announce0:4:infod5:filesl\
        d6:lengthi1024e4:pathl5:a.binee\
        d6:lengthi2048e4:pathl5:b.binee\
        d6:lengthi1024e4:pathl5:c.binee\
        e4:name5:three12:piece lengthi4096e6:pieces20:"
        .to_vec();
    torrent.extend_from_slice(&[0u8; 20]);
    torrent.extend_from_slice(b"ee");
    let at = torrent.windows(5).position(|part| part == b"three");
    torrent[at.unwrap()..][..5].copy_from_slice(name.as_bytes());
    torrent
}

async fn add(app: &App, options: serde_json::Value) -> Result<GroupId, BackendError> {
    add_named(app, "three", options).await
}

/// Each name is a torrent of its own.
async fn add_named(
    app: &App,
    name: &str,
    options: serde_json::Value,
) -> Result<GroupId, BackendError> {
    let (sender, _receiver) = aria2_core::engine::engine_command::channel();
    let backend = CoreRpcBackend::new(
        Arc::clone(&app.request_man),
        sender,
        Arc::new(tokio::sync::RwLock::new(ConfigManager::new())),
        None,
        "test",
    );
    let added = backend
        .execute(BackendRequest::AddTorrent {
            data: three_files(name),
            additional_uris: Vec::new(),
            options: serde_json::from_value(options).expect("options"),
            position: None,
        })
        .await?;
    match added.response {
        BackendResponse::Gid(gid) => Ok(GroupId::from_hex_string(&gid).expect("gid")),
        other => panic!("addTorrent answered {other:?}"),
    }
}

/// #766: the hold is there with the add itself; no later `changeOption` makes it.
#[tokio::test]
async fn a_torrent_added_to_be_chosen_waits_from_the_start_and_after_a_restart() {
    let folder = tempfile::tempdir().expect("temp dir");
    let dir = folder.path().to_string_lossy().into_owned();
    let session = folder.path().join("session.txt");
    let app = App::new();
    let man = &app.request_man;
    // Neither a missing `pause` nor a `select-file` beside it lifts the hold.
    let gids = [
        add(&app, json!({"dir": dir, "pathweft-choose": "true"}))
            .await
            .expect("add"),
        add_named(
            &app,
            "other",
            json!({"dir": dir, "pathweft-choose": "true", "pause": "false", "select-file": "2"}),
        )
        .await
        .expect("add"),
    ];
    let held = |man: &RequestGroupMan| {
        for gid in gids {
            let group = man.find_group(gid).expect("group");
            let group = group.recover();
            assert_eq!(group.status(), DownloadStatus::Paused);
            assert!(group.waits_for_choice());
            let status = CoreRpcBackend::status_from_group(&group, &gid.to_hex_string());
            assert_eq!(status.pathweft_choose.as_deref(), Some("true"));
            assert_eq!(status.total_length, Some(4096));
        }
    };
    held(man);
    for gid in gids {
        assert_eq!(
            man.unpause_chosen_group(gid).expect("unpause chosen"),
            (false, true)
        );
    }
    assert!(man.unpause_all().is_empty());
    held(man);

    ActiveSessionManager::new(session.clone())
        .save_session_of(man)
        .await
        .expect("save session");
    let restored = App::new();
    restored
        .config
        .write()
        .await
        .set_global_option(
            "input-file",
            OptionValue::Str(session.to_string_lossy().into_owned()),
        )
        .await
        .expect("set input-file");
    assert_eq!(restored.restore_session().await.expect("restore"), 2);
    held(&restored.request_man);
    assert!(restored.request_man.unpause_all().is_empty());

    // The choice, or the owner's own start of this row, ends it.
    restored
        .request_man
        .unpause_group(gids[0])
        .expect("unpause");
    let group = restored.request_man.find_group(gids[0]).expect("group");
    assert_eq!(group.recover().status(), DownloadStatus::Waiting);
    assert!(!group.recover().waits_for_choice());
}

#[tokio::test]
async fn a_torrent_added_without_the_wish_to_choose_starts_as_before() {
    let app = App::new();
    // `pause-metadata` is the owner's setting for magnets.
    for options in [
        json!({"pause-metadata": "true"}),
        json!({"pause-metadata": "true", "pathweft-choose": "false"}),
    ] {
        let gid = add(&app, options).await.expect("add");
        let group = app.request_man.find_group(gid).expect("group");
        assert_eq!(group.recover().status(), DownloadStatus::Waiting);
        assert!(!group.recover().options().pause_metadata);
    }
    assert!(matches!(
        add(&app, json!({"pathweft-choose": "perhaps"})).await,
        Err(BackendError::InvalidParams(_))
    ));
}

/// CHO-2: a link list waits with every download of it, the plain files too, and a torrent together with the helper that fetches its
/// description.
#[cfg(feature = "metalink")]
#[tokio::test]
async fn a_link_list_added_to_be_chosen_waits_with_all_of_it_and_after_a_restart() {
    const LIST: &str = r#"<metalink xmlns="urn:ietf:params:xml:ns:metalink">
<file name="plain.bin"><size>5</size><url>http://127.0.0.1:1/x1</url></file>
<file name="one.bin"><size>10</size><metaurl mediatype="torrent" name="one.bin">http://127.0.0.1:1/t.torrent</metaurl></file>
<file name="two.bin"><size>20</size><metaurl mediatype="torrent" name="two.bin">http://127.0.0.1:1/t.torrent</metaurl></file>
</metalink>"#;
    async fn add_list(app: &App, options: serde_json::Value) {
        let (sender, _receiver) = aria2_core::engine::engine_command::channel();
        let backend = CoreRpcBackend::new(
            Arc::clone(&app.request_man),
            sender,
            Arc::new(tokio::sync::RwLock::new(ConfigManager::new())),
            None,
            "test",
        );
        backend
            .execute(BackendRequest::AddMetalink {
                data: LIST.as_bytes().to_vec(),
                options: serde_json::from_value(options).expect("options"),
                position: None,
            })
            .await
            .expect("add the list");
    }
    /// The plain file, the helper and the torrent.
    fn parts(man: &RequestGroupMan) -> [GroupId; 3] {
        let of = |file: &str, helps: bool| {
            man.list_groups()
                .iter()
                .find(|group| {
                    let group = group.recover();
                    let mark = group.options().pathweft_mark.clone().unwrap_or_default();
                    mark == format!("sub-1:0/{file}") && group.belongs_to_gid().is_some() == helps
                })
                .map(|group| group.recover().gid())
                .expect("a part of the list")
        };
        [of("1", false), of("2,3", true), of("2,3", false)]
    }
    let paused = |man: &RequestGroupMan| {
        parts(man).map(|gid| {
            man.find_group(gid)
                .expect("group")
                .recover()
                .status()
                .is_paused()
        })
    };
    let held = |man: &RequestGroupMan| {
        assert!(man.unpause_all().is_empty());
        let [plain, _, torrent] = parts(man);
        for gid in [plain, torrent] {
            assert_eq!(
                man.unpause_chosen_group(gid).expect("unpause chosen"),
                (false, true)
            );
            let group = man.find_group(gid).expect("group");
            let status = CoreRpcBackend::status_from_group(&group.recover(), &gid.to_hex_string());
            assert_eq!(status.pathweft_choose.as_deref(), Some("true"));
        }
        assert_eq!(paused(man), [true; 3]);
    };

    let folder = tempfile::tempdir().expect("temp dir");
    let dir = folder.path().to_string_lossy().into_owned();
    let session = folder.path().join("session.txt");
    let app = App::new();
    add_list(
        &app,
        json!({"dir": dir, "pathweft-mark": "sub-1:0", "pathweft-choose": "true"}),
    )
    .await;
    held(&app.request_man);
    ActiveSessionManager::new(session.clone())
        .save_session_of(&app.request_man)
        .await
        .expect("save session");
    let restore = async || {
        let app = App::new();
        app.config
            .write()
            .await
            .set_global_option(
                "input-file",
                OptionValue::Str(session.to_string_lossy().into_owned()),
            )
            .await
            .expect("set input-file");
        app.restore_session().await.expect("restore");
        app
    };

    // One row by hand: the torrent goes with its helper, and the plain file waits on.
    let by_hand = restore().await;
    let man = &by_hand.request_man;
    held(man);
    let [plain, _, torrent] = parts(man);
    man.unpause_group(torrent).expect("unpause");
    assert_eq!(paused(man), [true, false, false]);
    assert!(man.unpause_all().is_empty());
    man.unpause_group(plain).expect("unpause");
    assert_eq!(paused(man), [false; 3]);

    // Chosen and still paused: only the torrent is told, and its helper goes with it at a start of everything or of several.
    for everything in [true, false] {
        let chosen = restore().await;
        let man = &chosen.request_man;
        let [_, _, torrent] = parts(man);
        man.change_group_options(
            &torrent.to_hex_string(),
            HashMap::from([("pause-metadata".to_string(), json!("false"))]),
        )
        .expect("changeOption");
        assert_eq!(paused(man), [true; 3]);
        if everything {
            assert_eq!(man.unpause_all().len(), 2);
        } else {
            assert_eq!(
                man.unpause_chosen_group(torrent).expect("unpause chosen"),
                (true, false)
            );
        }
        assert_eq!(paused(man), [true, false, false]);
    }

    // Without the wish to choose the owner's setting for magnets holds nothing.
    let app = App::new();
    add_list(&app, json!({"dir": dir, "pathweft-mark": "sub-1:0", "pathweft-choose": "false", "pause-metadata": "true", "pause": "true"})).await;
    assert_eq!(app.request_man.unpause_all().len(), 3);
}

#[tokio::test]
async fn reuse_metadata_on_resume_magnet_keeps_description_trackers_and_web_seeds() {
    let app = App::new();
    let (sender, _receiver) = aria2_core::engine::engine_command::channel();
    let backend = CoreRpcBackend::new(
        Arc::clone(&app.request_man),
        sender,
        Arc::new(tokio::sync::RwLock::new(ConfigManager::new())),
        None,
        "test",
    );

    // Stopped magnet with only the magnet URI (ws= inside it) and a peer-fetched
    // description (no announce-list or url-list in the bytes).
    let info_only_torrent = b"d8:announce0:4:infod6:lengthi16384e4:name8:item.bin12:piece lengthi16384e6:pieces20:01234567890123456789ee".to_vec();
    let tracker = "http://tracker.invalid/announce";
    let web_seed = "https://seed.invalid/item.bin";
    let magnet = format!(
        "magnet:?xt=urn:btih:0123456789abcdef0123456789abcdef01234567&tr=http%3A%2F%2Ftracker.invalid%2Fannounce&ws=https%3A%2F%2Fseed.invalid%2Fitem.bin"
    );
    let old_gid = app
        .request_man
        .add_group(
            vec![magnet.clone()],
            aria2_core::request::request_group::DownloadOptions::default(),
        )
        .expect("add old magnet");
    {
        let g = app.request_man.find_group(old_gid).unwrap();
        g.recover_mut().set_bt_metadata_data(info_only_torrent);
        g.recover().mark_error("failed".to_string());
    }
    app.request_man.fill_from_reserver();
    app.request_man.remove_stopped_groups(None);
    assert!(
        app.request_man
            .find_stopped_result(&old_gid.to_hex_string())
            .and_then(|r| r.bt_metadata_bytes().map(|b| !b.is_empty()))
            .unwrap_or(false),
        "stopped magnet must retain its metadata bytes"
    );

    // replacement.rs sends shared::magnet_of(&status), which has hash + tr= but no ws=.
    let magnet_without_ws = "magnet:?xt=urn:btih:0123456789abcdef0123456789abcdef01234567&tr=http%3A%2F%2Ftracker.invalid%2Fannounce".to_string();
    let res = backend
        .execute(BackendRequest::AddUri {
            uris: vec![magnet_without_ws],
            options: serde_json::from_value(json!({
                "pathweft-reuse-metadata": old_gid.to_hex_string()
            }))
            .unwrap(),
            position: None,
        })
        .await
        .expect("resume magnet via pathweft-reuse-metadata");
    let BackendResponse::Gid(new_hex) = res.response else {
        panic!("expected Gid");
    };
    let new_gid = GroupId::from_hex_string(&new_hex).unwrap();
    let new_group = app.request_man.find_group(new_gid).unwrap();
    let g = new_group.recover();
    assert!(
        g.knows_torrent(),
        "resumed magnet must reuse known description"
    );
    assert_eq!(g.own_trackers(), vec![vec![tracker.to_string()]]);
    let file_uris: Vec<String> = g
        .get_download_context()
        .and_then(|ctx| {
            ctx.first_file_entry()
                .map(|f| f.remaining_uris().iter().cloned().collect())
        })
        .unwrap_or_default();
    assert!(
        file_uris.iter().any(|u| u == web_seed),
        "resumed magnet must carry exact web seed URL on its file entry: {file_uris:?}"
    );
    assert!(
        !g.effective_option_snapshot()
            .as_ref()
            .is_some_and(|s| s.contains_key("pathweft-reuse-metadata")),
        "internal option must never remain in snapshot"
    );
}

#[tokio::test]
async fn reuse_metadata_on_resume_torrent_keeps_web_seed() {
    let app = App::new();
    let (sender, _receiver) = aria2_core::engine::engine_command::channel();
    let backend = CoreRpcBackend::new(
        Arc::clone(&app.request_man),
        sender,
        Arc::new(tokio::sync::RwLock::new(ConfigManager::new())),
        None,
        "test",
    );

    let web_seed = "https://seed.invalid/only.bin";
    let web_seed_torrent = b"d8:announce0:8:url-list29:https://seed.invalid/only.bin4:infod6:lengthi16384e4:name8:only.bin12:piece lengthi16384e6:pieces20:01234567890123456789ee".to_vec();
    let add_t = backend
        .execute(BackendRequest::AddTorrent {
            data: web_seed_torrent,
            additional_uris: vec![],
            options: HashMap::new(),
            position: None,
        })
        .await
        .expect("add web-seed torrent");
    let BackendResponse::Gid(old_t_hex) = add_t.response else {
        panic!("expected Gid");
    };
    let old_t_gid = GroupId::from_hex_string(&old_t_hex).unwrap();
    app.request_man
        .find_group(old_t_gid)
        .unwrap()
        .recover()
        .mark_error("failed".to_string());
    app.request_man.fill_from_reserver();
    app.request_man.remove_stopped_groups(None);

    let res2 = backend
        .execute(BackendRequest::AddUri {
            uris: vec!["magnet:?xt=urn:btih:0123456789abcdef0123456789abcdef01234567".to_string()],
            options: serde_json::from_value(json!({
                "pathweft-reuse-metadata": old_t_hex
            }))
            .unwrap(),
            position: None,
        })
        .await
        .expect("resume web-seed torrent");
    let BackendResponse::Gid(new_t_hex) = res2.response else {
        panic!("expected Gid");
    };
    let new_t_gid = GroupId::from_hex_string(&new_t_hex).unwrap();
    let new_t = app.request_man.find_group(new_t_gid).unwrap();
    let g = new_t.recover();
    assert!(g.knows_torrent());
    let file_uris: Vec<String> = g
        .get_download_context()
        .and_then(|ctx| {
            ctx.first_file_entry()
                .map(|f| f.remaining_uris().iter().cloned().collect())
        })
        .unwrap_or_default();
    assert!(
        file_uris.iter().any(|u| u == web_seed),
        "resumed .torrent must keep its exact web seed URL: {file_uris:?}"
    );
}

/// #733: a magnet that names its files starts with exactly these, but a choice beside the link wins.
#[tokio::test]
async fn a_magnet_that_names_its_files_waits_for_no_choice() {
    let app = App::new();
    let (sender, _receiver) = aria2_core::engine::engine_command::channel();
    let backend = CoreRpcBackend::new(
        Arc::clone(&app.request_man),
        sender,
        Arc::new(tokio::sync::RwLock::new(ConfigManager::new())),
        None,
        "test",
    );
    let cases = [
        ("1", "&so=0,2,4-6", json!({"pause-metadata": "true"}), "1,3,5-7", "false"),
        ("2", "&so=0", json!({"pause-metadata": "true", "select-file": "2"}), "2", "true"),
        ("3", "", json!({"pause-metadata": "true"}), "", "true"),
    ];
    for (digit, so, options, files, waits) in cases {
        let magnet = format!("magnet:?xt=urn:btih:{}{so}", digit.repeat(40));
        let added = backend
            .execute(BackendRequest::AddUri {
                uris: vec![magnet],
                options: serde_json::from_value(options).expect("options"),
                position: None,
            })
            .await
            .expect("add");
        let BackendResponse::Gid(gid) = added.response else {
            panic!("expected Gid");
        };
        let group = app
            .request_man
            .find_group(GroupId::from_hex_string(&gid).expect("gid"))
            .expect("group");
        let set = group.recover().effective_option_snapshot().unwrap_or_default();
        let text = |name: &str| set.get(name).and_then(|v| v.as_str()).unwrap_or("").to_string();
        assert_eq!((text("select-file").as_str(), text("pause-metadata").as_str()), (files, waits));
    }
}

/// Lets this download fail, as the engine does, and gives its id for the answers.
fn fails(app: &App, gid: GroupId) -> String {
    let group = app.request_man.find_group(gid).expect("the download");
    group.recover().mark_error("failed".to_string());
    app.request_man.fill_from_reserver();
    app.request_man.remove_stopped_groups(None);
    gid.to_hex_string()
}

/// Adds again what failed, as Resume does.
async fn again(backend: &CoreRpcBackend, failed: &str) -> GroupId {
    let added = backend
        .execute(BackendRequest::AddUri {
            uris: vec!["magnet:?xt=urn:btih:0123456789abcdef0123456789abcdef01234567".to_string()],
            options: serde_json::from_value(json!({ "pathweft-reuse-metadata": failed })).unwrap(),
            position: None,
        })
        .await
        .expect("add it again");
    let BackendResponse::Gid(gid) = added.response else {
        panic!("expected Gid");
    };
    GroupId::from_hex_string(&gid).unwrap()
}

/// The web addresses of each of its files, and its web seeds.
fn sources(app: &App, gid: GroupId) -> (Vec<Vec<String>>, Vec<String>) {
    let group = app.request_man.find_group(gid).expect("the download");
    let group = group.recover();
    let context = group.get_download_context().expect("its files are known");
    let files = context.get_file_entries().iter().map(|file| {
        let mut uris = file.uris();
        uris.retain(|uri| uri.starts_with("http"));
        uris
    });
    (files.collect(), group.web_seeds())
}

/// #824: the only web seed is one that was given beside the torrent, and it fails twice.
#[tokio::test]
async fn a_web_seed_given_beside_the_torrent_stays_over_every_retry() {
    let app = App::new();
    let (sender, _receiver) = aria2_core::engine::engine_command::channel();
    let backend = CoreRpcBackend::new(
        Arc::clone(&app.request_man),
        sender,
        Arc::new(tokio::sync::RwLock::new(ConfigManager::new())),
        None,
        "test",
    );
    let seed = "http://seed.invalid/pub/";
    let added = backend
        .execute(BackendRequest::AddTorrent {
            data: three_files("three"),
            additional_uris: vec![seed.to_string()],
            options: HashMap::new(),
            position: None,
        })
        .await
        .expect("add the torrent");
    let BackendResponse::Gid(gid) = added.response else {
        panic!("expected Gid");
    };
    let mut gid = GroupId::from_hex_string(&gid).unwrap();
    let files = ["a.bin", "b.bin", "c.bin"].map(|name| vec![format!("{seed}three/{name}")]);
    for retry in 0..=2 {
        let (addresses, seeds) = sources(&app, gid);
        assert_eq!(addresses, files, "retry {retry}");
        assert_eq!(seeds, [seed], "retry {retry}");
        let failed = fails(&app, gid);
        let result = app.request_man.find_stopped_result(&failed).expect("its result");
        assert_eq!(result.web_seeds(), [seed], "retry {retry}");
        gid = again(&backend, &failed).await;
    }
}

/// #844: a torrent that was followed from its address and has only a tracker, of `http`.
#[tokio::test]
async fn a_tracker_of_a_followed_torrent_is_no_source_after_a_retry() {
    use aria2_core::engine::bittorrent::torrent::post_download_handler::BtTorrentPostDownloadHandler;
    use aria2_core::engine::post_download_handler::{CompletedDownloadInfo, PostDownloadHandler};

    let app = App::new();
    let (sender, _receiver) = aria2_core::engine::engine_command::channel();
    let backend = CoreRpcBackend::new(
        Arc::clone(&app.request_man),
        sender,
        Arc::new(tokio::sync::RwLock::new(ConfigManager::new())),
        None,
        "test",
    );
    let tracker = "http://127.0.0.1:1/announce";
    let torrent = String::from_utf8(three_files("three"))
        .unwrap()
        .replace("8:announce0:", &format!("8:announce{}:{tracker}", tracker.len()));
    let info = CompletedDownloadInfo {
        content_type: None,
        file_path: None,
        options: Arc::default(),
        gid: GroupId::new(844),
        in_memory_download: true,
        in_memory_data: Some(Arc::new(torrent.into_bytes())),
        base_uri: None,
    };
    let followed = BtTorrentPostDownloadHandler::new()
        .create_child_groups(&info)
        .unwrap()
        .remove(0);
    let mut gid = followed.recover().gid();
    app.request_man.add_group_arc(followed);
    for retry in 1..=2 {
        let failed = fails(&app, gid);
        let result = app.request_man.find_stopped_result(&failed).expect("its result");
        assert!(result.web_seeds().is_empty(), "retry {retry}: {:?}", result.web_seeds());
        gid = again(&backend, &failed).await;
        let (addresses, seeds) = sources(&app, gid);
        assert_eq!(addresses, vec![Vec::<String>::new(); 3], "retry {retry}");
        assert!(seeds.is_empty(), "retry {retry}: {seeds:?}");
        let group = app.request_man.find_group(gid).unwrap();
        assert_eq!(group.recover().own_trackers(), [[tracker]], "retry {retry}");
    }
}

/// #824: a source of one file is replaced. That stays over a failure, a restart and Resume, twice, and the other files keep theirs.
#[tokio::test]
async fn a_changed_address_of_a_file_stays_over_a_failure_a_restart_and_a_retry() {
    type Commands = aria2_core::engine::engine_command::EngineCommandReceiver;
    async fn over(session: &std::path::Path) -> (App, CoreRpcBackend, Commands) {
        let app = App::new();
        for name in ["input-file", "save-session"] {
            let path = OptionValue::Str(session.to_string_lossy().into_owned());
            app.config.write().await.set_global_option(name, path).await.unwrap();
        }
        let (sender, commands) = aria2_core::engine::engine_command::channel();
        let config = Arc::new(tokio::sync::RwLock::new(ConfigManager::new()));
        let backend =
            CoreRpcBackend::new(Arc::clone(&app.request_man), sender, config, None, "test");
        (app, backend, commands)
    }
    async fn told(backend: &CoreRpcBackend, gid: String) -> (Vec<Vec<String>>, Vec<String>) {
        let answer = backend
            .execute(BackendRequest::TellStatus { gid, keys: vec![] })
            .await
            .unwrap();
        let BackendResponse::Status(status) = answer.response else {
            panic!("expected Status");
        };
        let web = |file: &aria2_rpc::types::FileInfo| -> Vec<String> {
            let uris = file.uris.iter().map(|uri| uri.uri.clone());
            uris.filter(|uri| uri.starts_with("http")).collect()
        };
        let files = status.files.iter().flatten().map(web).collect();
        (files, status.pathweft_web_seeds.clone().unwrap_or_default())
    }

    const A: &str = "http://a.invalid/pub/";
    const B: &str = "http://b.invalid/other.bin";
    let one_file = b"d8:announce0:4:infod6:lengthi16384e4:name8:only.bin12:piece lengthi16384e6:pieces20:01234567890123456789ee";
    let at_a = |name: &str| vec![format!("{A}{name}")];
    let at_b = || vec![B.to_string()];
    let cases = [
        (three_files("three"), at_a("three/a.bin"), vec![at_b(), at_a("three/b.bin"), at_a("three/c.bin")], A),
        (one_file.to_vec(), at_a("only.bin"), vec![at_b()], B),
    ];
    for (data, delete_uris, files, seed) in cases {
        let dir = tempfile::tempdir().unwrap();
        let session = dir.path().join("session.txt");
        let (mut app, mut backend, mut _commands) = over(&session).await;
        let added = backend
            .execute(BackendRequest::AddTorrent {
                data,
                additional_uris: vec![A.to_string()],
                options: HashMap::new(),
                position: None,
            })
            .await
            .expect("add the torrent");
        let BackendResponse::Gid(hex) = added.response else {
            panic!("expected Gid");
        };
        backend
            .execute(BackendRequest::ChangeUri {
                gid: hex.clone(),
                file_index: 1,
                delete_uris,
                add_uris: at_b(),
                position: None,
            })
            .await
            .expect("change the address");
        let mut gid = GroupId::from_hex_string(&hex).unwrap();

        for round in 0..=2 {
            assert_eq!(sources(&app, gid).0, files, "round {round}: used");
            let expected = (files.clone(), vec![seed.to_string()]);
            assert_eq!(told(&backend, gid.to_hex_string()).await, expected, "round {round}");
            let failed = fails(&app, gid);
            assert_eq!(told(&backend, failed).await, expected, "round {round}: failed");

            assert_eq!(app.save_session_on_shutdown().await.unwrap(), Some(1), "round {round}");
            (app, backend, _commands) = over(&session).await;
            assert_eq!(app.restore_session().await.unwrap(), 1, "round {round}");
            assert_eq!(told(&backend, gid.to_hex_string()).await.1, [seed], "round {round}: restored");
            let failed = fails(&app, gid);
            assert_eq!(told(&backend, failed.clone()).await.1, [seed], "round {round}: failed again");
            gid = again(&backend, &failed).await;
            assert!(app.request_man.remove_stopped_result(&failed).is_some(), "the old row goes");
        }
    }
}
