use super::*;
use aria2_core::config::ConfigManager;
use aria2_core::engine::engine_command;
use aria2_core::request::request_group::{DownloadOptions, GroupId};
use aria2_core::request::request_group_man::RequestGroupMan;
use aria2_rpc::{BackendRequest, BackendResponse, RpcBackend};
use std::collections::HashMap;
use std::sync::Arc;
use tokio::sync::RwLock;

#[tokio::test]
async fn followed_private_torrent_without_snapshot_reports_private_options_live_and_stopped() {
    let group_man = Arc::new(RequestGroupMan::new());
    let (sender, _receiver) = engine_command::channel();
    let backend = CoreRpcBackend::new(
        Arc::clone(&group_man),
        sender,
        Arc::new(RwLock::new(ConfigManager::new())),
        None,
        "test",
    );
    let mut global = HashMap::new();
    global.insert("enable-dht".to_string(), "true".into());
    global.insert("enable-dht6".to_string(), "true".into());
    global.insert("enable-peer-exchange".to_string(), "true".into());
    global.insert("bt-enable-lpd".to_string(), "true".into());
    global.insert("bt-tracker".to_string(), "http://global.example/announce".into());
    backend
        .execute(BackendRequest::ChangeGlobalOption { options: global })
        .await
        .unwrap();

    let gid = GroupId::new(858);
    let mut opts = DownloadOptions::default();
    opts.dir = Some("/tmp/followed".to_string());
    group_man
        .add_group_with_gid(
            gid,
            vec!["magnet:?xt=urn:btih:0000000000000000000000000000000000000858".to_string()],
            opts,
        )
        .unwrap();
    let group = group_man.find_group(gid).unwrap();
    group.recover().note_private();

    // Before runtime change: no snapshot, private projection must override global DHT/PEX/LPD/tracker.
    let res = backend
        .execute(BackendRequest::GetOption {
            gid: gid.to_hex_string(),
        })
        .await
        .unwrap();
    let BackendResponse::Options(map) = res.response else {
        panic!("expected Options");
    };
    assert_eq!(map.get("enable-dht").and_then(|v| v.as_str()), Some("false"));
    assert_eq!(map.get("enable-dht6").and_then(|v| v.as_str()), Some("false"));
    assert_eq!(map.get("enable-peer-exchange").and_then(|v| v.as_str()), Some("false"));
    assert_eq!(map.get("bt-enable-lpd").and_then(|v| v.as_str()), Some("false"));
    assert!(!map.contains_key("bt-tracker"));
    assert_eq!(map.get("dir").and_then(|v| v.as_str()), Some("/tmp/followed"));

    // After runtime change: still private, runtime option included.
    let mut change = HashMap::new();
    change.insert("max-download-limit".to_string(), "128K".into());
    backend
        .execute(BackendRequest::ChangeOption {
            gid: gid.to_hex_string(),
            options: change,
        })
        .await
        .unwrap();
    let res = backend
        .execute(BackendRequest::GetOption {
            gid: gid.to_hex_string(),
        })
        .await
        .unwrap();
    let BackendResponse::Options(map) = res.response else {
        panic!("expected Options");
    };
    assert_eq!(map.get("enable-dht").and_then(|v| v.as_str()), Some("false"));
    assert_eq!(map.get("max-download-limit").and_then(|v| v.as_str()), Some("128K"));
    assert!(!map.contains_key("bt-tracker"));

    // After stopping: result has no option_snapshot, still reports private options and dir.
    backend
        .execute(BackendRequest::ForceRemove {
            gids: vec![gid.to_hex_string()],
        })
        .await
        .unwrap();
    let result = group_man.find_stopped_result(&gid.to_hex_string()).unwrap();
    assert!(result.option_snapshot().is_none());
    let res = backend
        .execute(BackendRequest::GetOption {
            gid: gid.to_hex_string(),
        })
        .await
        .unwrap();
    let BackendResponse::Options(map) = res.response else {
        panic!("expected Options");
    };
    assert_eq!(map.get("enable-dht").and_then(|v| v.as_str()), Some("false"));
    assert_eq!(map.get("enable-peer-exchange").and_then(|v| v.as_str()), Some("false"));
    assert!(!map.contains_key("bt-tracker"));
    assert_eq!(map.get("dir").and_then(|v| v.as_str()), Some("/tmp/followed"));
}

#[cfg(feature = "bittorrent")]
#[tokio::test]
async fn waiting_torrent_shows_own_name_cached_once_never_index_html_or_parent_out() {
    let group_man = Arc::new(RequestGroupMan::new());
    let (sender, _receiver) = engine_command::channel();
    let backend = CoreRpcBackend::new(
        Arc::clone(&group_man),
        sender,
        Arc::new(RwLock::new(ConfigManager::new())),
        None,
        "test",
    );

    let mut torrent =
        b"d8:announce0:4:infod6:lengthi4096e4:name11:my-pack.iso12:piece lengthi4096e6:pieces20:"
            .to_vec();
    torrent.extend_from_slice(&[0u8; 20]);
    torrent.extend_from_slice(b"ee");

    // 1. Restored waiting torrent with metadata and magnet URI, no `out`: shows its own name, not index.html.
    let gid1 = GroupId::new(8651);
    let mut opts1 = DownloadOptions::default();
    opts1.dir = Some("/tmp/out".to_string());
    group_man
        .add_group_with_gid(
            gid1,
            vec!["magnet:?xt=urn:btih:0000000000000000000000000000000000008651".to_string()],
            opts1,
        )
        .unwrap();
    let g1 = group_man.find_group(gid1).unwrap();
    g1.recover().set_bt_metadata_data(torrent.clone());
    assert_eq!(g1.recover().described_name().as_deref(), Some("my-pack.iso"));

    // 2. Followed torrent carrying parent `out`: torrent's own name wins over parent `out`.
    let gid2 = GroupId::new(8652);
    let mut opts2 = DownloadOptions::default();
    opts2.dir = Some("/tmp/out".to_string());
    opts2.out = Some("parent-descriptor.torrent".to_string());
    group_man
        .add_group_with_gid(
            gid2,
            vec!["magnet:?xt=urn:btih:0000000000000000000000000000000000008652".to_string()],
            opts2,
        )
        .unwrap();
    group_man
        .find_group(gid2)
        .unwrap()
        .recover()
        .set_bt_metadata_data(torrent);

    // 3. Waiting magnet without metadata or dn: never falls back to index.html.
    let gid3 = GroupId::new(8653);
    let mut opts3 = DownloadOptions::default();
    opts3.dir = Some("/tmp/out".to_string());
    group_man
        .add_group_with_gid(
            gid3,
            vec!["magnet:?xt=urn:btih:0000000000000000000000000000000000008653".to_string()],
            opts3,
        )
        .unwrap();

    // Poll multiple times; the cached name is returned without re-parsing the torrent description.
    for _ in 0..3 {
        for (gid, expected_suffix) in [(gid1, Some("my-pack.iso")), (gid2, Some("my-pack.iso")), (gid3, None)] {
            let res = backend
                .execute(BackendRequest::TellStatus {
                    gid: gid.to_hex_string(),
                    keys: vec![],
                })
                .await
                .unwrap();
            let BackendResponse::Status(status) = res.response else {
                panic!("expected Status");
            };
            let path = &status.files.as_ref().unwrap()[0].path;
            assert!(!path.ends_with("index.html"), "gid {gid:?}: unexpected index.html in {path}");
            if let Some(suffix) = expected_suffix {
                assert!(path.ends_with(suffix), "gid {gid:?}: expected {suffix}, got {path}");
            } else {
                assert!(path.is_empty(), "gid {gid:?}: expected empty path, got {path}");
            }
        }
    }
}

/// #858: a followed torrent has no list of settings, but it has those that its address was added with.
#[tokio::test]
async fn a_followed_private_torrent_tells_the_settings_it_got_from_its_parent() {
    use aria2_core::engine::bittorrent::torrent::post_download_handler::BtTorrentPostDownloadHandler;
    use aria2_core::engine::post_download_handler::{CompletedDownloadInfo, PostDownloadHandler};

    let group_man = Arc::new(RequestGroupMan::new());
    let (sender, _receiver) = engine_command::channel();
    let backend = CoreRpcBackend::new(
        Arc::clone(&group_man),
        sender,
        Arc::new(RwLock::new(ConfigManager::new())),
        None,
        "test",
    );
    let global = [
        ("max-upload-limit", "65536"),
        ("enable-dht", "true"),
        ("enable-peer-exchange", "true"),
        ("bt-tracker", "http://global.example/announce"),
    ];
    let global = global.map(|(name, value)| (name.to_string(), value.into())).into();
    backend
        .execute(BackendRequest::ChangeGlobalOption { options: global })
        .await
        .unwrap();

    let torrent = format!(
        "d8:announce18:http://127.0.0.1/a4:infod6:lengthi5e4:name1:f12:piece lengthi16384e6:pieces20:{}7:privatei1eee",
        "h".repeat(20)
    );
    // The second has no limit, while the global one is set.
    for (parent, own, told) in [(1, "4096", "4096"), (2, "0", "0")] {
        let options = [
            ("dir", "/tmp/followed"),
            ("out", "set.torrent"),
            ("max-upload-limit", own),
            ("enable-dht", "true"),
        ];
        let options = options.map(|(name, value)| (name.to_string(), value.to_string())).into();
        let info = CompletedDownloadInfo {
            content_type: None,
            file_path: None,
            options: Arc::new(DownloadOptions::from_option_strings(&options)),
            gid: GroupId::new(parent),
            in_memory_download: true,
            in_memory_data: Some(Arc::new(torrent.clone().into_bytes())),
            base_uri: None,
        };
        let followed = BtTorrentPostDownloadHandler::new()
            .create_child_groups(&info)
            .unwrap()
            .remove(0);
        let gid = followed.read().unwrap().gid().to_hex_string();
        group_man.add_group_arc(followed);

        for state in ["running", "stopped"] {
            if state == "stopped" {
                let gids = vec![gid.clone()];
                backend.execute(BackendRequest::ForceRemove { gids }).await.unwrap();
                assert!(group_man.find_stopped_result(&gid).unwrap().option_snapshot().is_none());
            }
            let answer = backend
                .execute(BackendRequest::GetOption { gid: gid.clone() })
                .await
                .unwrap();
            let BackendResponse::Options(map) = answer.response else {
                panic!("expected Options");
            };
            let text = |name: &str| map.get(name).and_then(|value| value.as_str());
            assert_eq!(text("max-upload-limit"), Some(told), "{state}");
            assert_eq!(text("dir"), Some("/tmp/followed"), "{state}");
            assert_eq!(text("enable-dht"), Some("false"), "{state}");
            assert_eq!(text("enable-peer-exchange"), Some("false"), "{state}");
            for name in map.keys() {
                assert!(!name.starts_with("aria2-rust-") && !name.starts_with("pathweft-"), "{state}: {name}");
            }
            assert!(!map.contains_key("bt-tracker") && text("out") != Some("set.torrent"), "{state}");
        }
    }
}
