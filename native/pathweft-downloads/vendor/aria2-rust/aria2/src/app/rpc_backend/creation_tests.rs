use super::*;
use crate::app::App;
use aria2_core::config::{ConfigManager, OptionValue};
use aria2_core::request::request_group::DownloadStatus;
use aria2_core::session::active_session::ActiveSessionManager;
use aria2_rpc::backend::{BackendRequest, RpcBackend};
use serde_json::json;

fn three_files() -> Vec<u8> {
    let mut torrent = b"d8:announce0:4:infod5:filesl\
        d6:lengthi1024e4:pathl5:a.binee\
        d6:lengthi2048e4:pathl5:b.binee\
        d6:lengthi1024e4:pathl5:c.binee\
        e4:name5:three12:piece lengthi4096e6:pieces20:"
        .to_vec();
    torrent.extend_from_slice(&[0u8; 20]);
    torrent.extend_from_slice(b"ee");
    torrent
}

async fn add(app: &App, options: serde_json::Value) -> Result<GroupId, BackendError> {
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
            data: three_files(),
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
        add(&app, json!({"dir": dir, "pathweft-choose": "true"})).await.expect("add"),
        add(&app, json!({"dir": dir, "pathweft-choose": "true", "pause": "false", "select-file": "2"}))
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
        assert_eq!(man.unpause_chosen_group(gid).expect("unpause chosen"), (false, true));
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
        .set_global_option("input-file", OptionValue::Str(session.to_string_lossy().into_owned()))
        .await
        .expect("set input-file");
    assert_eq!(restored.restore_session().await.expect("restore"), 2);
    held(&restored.request_man);
    assert!(restored.request_man.unpause_all().is_empty());

    // The choice, or the owner's own start of this row, ends it.
    restored.request_man.unpause_group(gids[0]).expect("unpause");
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
        parts(man).map(|gid| man.find_group(gid).expect("group").recover().status().is_paused())
    };
    let held = |man: &RequestGroupMan| {
        assert!(man.unpause_all().is_empty());
        let [plain, _, torrent] = parts(man);
        for gid in [plain, torrent] {
            assert_eq!(man.unpause_chosen_group(gid).expect("unpause chosen"), (false, true));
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
    add_list(&app, json!({"dir": dir, "pathweft-mark": "sub-1:0", "pathweft-choose": "true"})).await;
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
            .set_global_option("input-file", OptionValue::Str(session.to_string_lossy().into_owned()))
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
            assert_eq!(man.unpause_chosen_group(torrent).expect("unpause chosen"), (true, false));
        }
        assert_eq!(paused(man), [true, false, false]);
    }

    // Without the wish to choose the owner's setting for magnets holds nothing.
    let app = App::new();
    add_list(&app, json!({"dir": dir, "pathweft-mark": "sub-1:0", "pathweft-choose": "false", "pause-metadata": "true", "pause": "true"})).await;
    assert_eq!(app.request_man.unpause_all().len(), 3);
}
