use super::*;
use crate::engine::engine_command::{EngineCommand, channel};
use crate::request::request_group::DownloadStatus;

/// #789: each call is done when it returns. A queued copy of it would undo a later call that the engine has not read yet.
#[test]
fn c_api_pause_and_unpause_apply_at_once_and_only_wake_the_engine() {
    let _guard = TEST_LOCK
        .lock()
        .unwrap_or_else(|poisoned| poisoned.into_inner());
    let mut session = Aria2RustSession::new(Vec::new()).expect("session should start");
    // A list and a queue of its own, so that the running engine changes nothing in between.
    let engine_tx = session.command_tx.clone();
    let (command_tx, mut command_rx) = channel();
    session.command_tx = command_tx;
    session.request_man = Arc::new(crate::request::request_group_man::RequestGroupMan::new());
    let gid = session
        .add_uri(vec!["http://127.0.0.1:1/file".to_string()], Vec::new())
        .expect("add");
    assert!(matches!(command_rx.try_recv(), Ok(EngineCommand::AddDownload { .. })));

    let raw: *mut Aria2RustSession = &mut session;
    let calls: [(&str, &dyn Fn() -> i32, DownloadStatus); 8] = [
        ("pause", &|| unsafe { aria2_rust_pause(raw, gid, 0) }, DownloadStatus::Paused),
        ("unpause", &|| unsafe { aria2_rust_unpause(raw, gid) }, DownloadStatus::Waiting),
        ("force pause", &|| unsafe { aria2_rust_pause(raw, gid, 1) }, DownloadStatus::Paused),
        ("unpause all", &|| unsafe { aria2_rust_unpause_all(raw) }, DownloadStatus::Waiting),
        ("pause all", &|| unsafe { aria2_rust_pause_all(raw, 0) }, DownloadStatus::Paused),
        ("unpause", &|| unsafe { aria2_rust_unpause(raw, gid) }, DownloadStatus::Waiting),
        ("force pause all", &|| unsafe { aria2_rust_pause_all(raw, 1) }, DownloadStatus::Paused),
        ("unpause", &|| unsafe { aria2_rust_unpause(raw, gid) }, DownloadStatus::Waiting),
    ];
    for (name, call, status) in calls {
        assert_eq!(call(), 0, "{name}");
        let group = unsafe { &*raw }
            .request_man
            .find_group(GroupId::new(gid))
            .expect("group");
        assert_eq!(group.recover().status(), status, "{name}");
    }
    while let Ok(command) = command_rx.try_recv() {
        assert!(matches!(command, EngineCommand::Wake), "more than a wake was queued");
    }

    session.command_tx = engine_tx;
    session.finalize();
}
