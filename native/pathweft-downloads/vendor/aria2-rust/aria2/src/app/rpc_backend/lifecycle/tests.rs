use super::*;
use aria2_core::engine::engine_command::channel;
use aria2_core::request::request_group::{DownloadOptions, GroupId};
use aria2_core::request::request_group_man::RequestGroupMan;
use std::sync::Arc;
use tokio::sync::RwLock;

fn backend_with_group() -> (CoreRpcBackend, Arc<RequestGroupMan>, GroupId) {
    let group_man = Arc::new(RequestGroupMan::new());
    let gid = group_man
        .add_group(
            vec!["https://example.test/file".to_string()],
            DownloadOptions::default(),
        )
        .expect("group should be added");
    let (sender, _) = channel();
    let backend = CoreRpcBackend::new(
        Arc::clone(&group_man),
        sender,
        Arc::new(RwLock::new(aria2_core::config::ConfigManager::new())),
        None,
        "test",
    );
    (backend, group_man, gid)
}

#[test]
fn change_option_updates_task_options_through_group_lifecycle() {
    let (backend, group_man, gid) = backend_with_group();

    backend
        .change_option(
            gid.to_hex_string(),
            HashMap::from([
                (
                    "max-download-limit".to_string(),
                    serde_json::json!(["64K", 123, false]),
                ),
                ("max-upload-limit".to_string(), serde_json::json!(123)),
                ("unrecognized-extension".to_string(), serde_json::json!("x")),
            ]),
        )
        .expect("valid option change should succeed");

    let group = group_man.find_group(gid).expect("group remains registered");
    let group = group.read().expect("group lock should not be poisoned");
    assert_eq!(
        group.runtime_options().get("max-download-limit"),
        Some(&serde_json::json!("64K"))
    );
    assert!(
        !group
            .runtime_options()
            .contains_key("unrecognized-extension")
    );
    assert!(!group.runtime_options().contains_key("max-upload-limit"));
}

#[test]
fn change_option_rejects_invalid_known_value_without_partial_update() {
    let (backend, group_man, gid) = backend_with_group();

    let result = backend.change_option(
        gid.to_hex_string(),
        HashMap::from([
            (
                "max-download-limit".to_string(),
                serde_json::json!("not-a-rate"),
            ),
            ("max-upload-limit".to_string(), serde_json::json!("32K")),
        ]),
    );

    assert!(matches!(result, Err(BackendError::Execution(_))));
    let group = group_man.find_group(gid).expect("group remains registered");
    assert!(
        group
            .read()
            .expect("group lock should not be poisoned")
            .runtime_options()
            .is_empty()
    );
}

/// #789: through the real engine, whose queue is not read before all calls are made. The server sends the beginning of a file
/// and then waits, so a download that has begun runs until it is paused.
#[tokio::test(flavor = "multi_thread")]
async fn the_last_of_pause_and_unpause_wins_and_a_running_download_stops_at_a_pause() {
    use aria2_core::engine::download_engine::DownloadEngine;
    use aria2_core::request::request_group::DownloadStatus;
    use aria2_core::util::rwlock_ext::RwLockRecover;
    use std::time::Duration;
    use tokio::io::{AsyncReadExt, AsyncWriteExt};

    let listener = tokio::net::TcpListener::bind("127.0.0.1:0").await.expect("listen");
    let address = listener.local_addr().expect("address");
    tokio::spawn(async move {
        while let Ok((mut socket, _)) = listener.accept().await {
            tokio::spawn(async move {
                let _ = socket.read(&mut [0u8; 4096]).await;
                let _ = socket
                    .write_all(b"HTTP/1.1 200 OK\r\nContent-Length: 1000000\r\n\r\nbeginning")
                    .await;
                // Until the other side hangs up.
                let _ = socket.read(&mut [0u8; 1]).await;
            });
        }
    });

    let folder = tempfile::tempdir().expect("temp dir");
    let config = aria2_core::config::ConfigManager::new_without_config();
    let options = config.get_all_global_options().await;
    let group_man = Arc::new(RequestGroupMan::new());
    let mut engine = DownloadEngine::from_process_options(&options, Arc::clone(&group_man)).await;
    engine.set_keep_alive(true);
    let shutdown = engine.take_shutdown_sender().expect("shutdown sender");
    let backend = CoreRpcBackend::new(
        Arc::clone(&group_man),
        engine.engine_command_sender(),
        Arc::new(RwLock::new(config)),
        None,
        "test",
    );
    let add = |name: &str| {
        let options = DownloadOptions {
            dir: Some(folder.path().to_string_lossy().into_owned()),
            out: Some(name.to_string()),
            ..DownloadOptions::default()
        };
        let gid = group_man
            .add_group(vec![format!("http://{address}/{name}")], options)
            .expect("add");
        gid.to_hex_string()
    };
    let (started, force_started, stopped) = (add("a.bin"), add("b.bin"), add("c.bin"));
    for (gid, force) in [(&started, false), (&force_started, true)] {
        backend.pause(gid.clone(), force).expect("pause");
        backend.unpause(gid.clone()).expect("unpause");
    }
    backend.pause(stopped.clone(), false).expect("pause");
    backend.unpause(stopped.clone()).expect("unpause");
    backend.pause(stopped.clone(), false).expect("pause again");

    let engine = tokio::spawn(engine.run());
    let state = |gid: &str| {
        let group = group_man
            .find_group(GroupId::from_hex_string(gid).expect("gid"))
            .expect("group");
        let group = group.recover();
        (group.status(), group.num_commands() > 0)
    };
    let reaches = async |gid: &str, wanted: (DownloadStatus, bool)| {
        let reached = tokio::time::timeout(Duration::from_secs(10), async {
            while state(gid) != wanted {
                tokio::time::sleep(Duration::from_millis(5)).await;
            }
        });
        assert!(reached.await.is_ok(), "{gid} is {:?}, not {wanted:?}", state(gid));
    };
    reaches(&started, (DownloadStatus::Active, true)).await;
    reaches(&force_started, (DownloadStatus::Active, true)).await;
    // The engine has read its queue by now.
    assert_eq!(state(&stopped), (DownloadStatus::Paused, false));

    backend.pause(started.clone(), false).expect("pause a running one");
    backend.pause(force_started.clone(), true).expect("force-pause a running one");
    reaches(&started, (DownloadStatus::Paused, false)).await;
    reaches(&force_started, (DownloadStatus::Paused, false)).await;

    let _ = shutdown.send(());
    let _ = tokio::time::timeout(Duration::from_secs(10), engine)
        .await
        .expect("the engine ends");
}
