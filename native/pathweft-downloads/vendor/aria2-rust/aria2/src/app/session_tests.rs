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

fn description(app: &App, gid: u64) -> Option<Arc<[u8]>> {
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
    assert!(Arc::ptr_eq(&first, &second), "one copy in memory");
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
    let bytes = b"d8:announce27:http://127.0.0.1:1/announce4:infod6:lengthi0e4:name9:empty.bin12:piece lengthi16384e6:pieces0:ee";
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
        assert_eq!(app.save_session_on_shutdown().await.unwrap(), Some(1));
        let text = std::fs::read_to_string(&session).unwrap();
        assert!(text.contains(meta.sha256()), "readable: {readable}");
        if !readable {
            std::fs::rename(&aside, &file).unwrap();
        }
        assert!(file.exists(), "readable: {readable}");
    }
}
