use super::*;
use aria2_core::config::ConfigManager;
use aria2_core::engine::engine_command;
use aria2_core::request::request_group::{DownloadOptions, DownloadResult, GroupId};
use aria2_core::request::request_group_man::RequestGroupMan;
use aria2_rpc::{BackendRequest, BackendResponse, RpcBackend};
use std::collections::HashMap;
use std::sync::Arc;
use tokio::sync::RwLock;

#[tokio::test]
async fn followed_private_torrent_without_snapshot_reports_private_options_live_and_stopped() {
    let group_man = Arc::new(RequestGroupMan::new());
    let (sender, _receiver) = engine_command::channel();
    let mut cfg = ConfigManager::new();
    cfg.set_option("enable-dht", "true").unwrap();
    cfg.set_option("enable-dht6", "true").unwrap();
    cfg.set_option("enable-peer-exchange", "true").unwrap();
    cfg.set_option("bt-enable-lpd", "true").unwrap();
    cfg.set_option("bt-tracker", "http://global.example/announce")
        .unwrap();
    let backend = CoreRpcBackend::new(
        Arc::clone(&group_man),
        sender,
        Arc::new(RwLock::new(cfg)),
        None,
        "test",
    );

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
    let result = DownloadResult::from_group(&group.recover(), aria2_core::request::request_group::DownloadResultCode::Finished, String::new());
    assert!(result.option_snapshot().is_none());
    group_man.remove_group(gid);
    group_man.add_stopped_result(result);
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
