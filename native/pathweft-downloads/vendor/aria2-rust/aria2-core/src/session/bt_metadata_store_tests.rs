use super::*;
use crate::request::request_group::{
    DownloadOptions, DownloadResult, DownloadResultCode, DownloadStatus, GroupId, RequestGroup,
};
use crate::session::session_serializer::{
    load_from_file, save_to_file_with_entries, save_to_file_with_results,
};
use std::sync::RwLock;
use std::time::Instant;
use tempfile::TempDir;

fn make_bt_group(gid: u64, meta: Vec<u8>) -> Arc<RwLock<RequestGroup>> {
    let group = RequestGroup::new(
        GroupId::new(gid),
        vec![format!("magnet:?xt=urn:btih:{gid:040x}")],
        DownloadOptions::default(),
    );
    group.set_bt_metadata_data(meta);
    Arc::new(RwLock::new(group))
}

#[tokio::test]
async fn thirty_six_downloads_one_12mb_torrent_single_sidecar_and_small_session() {
    let dir = TempDir::new().unwrap();
    let session_path = dir.path().join("session.txt");
    let payload = vec![0xABu8; 12 * 1024 * 1024];

    let groups: Vec<_> = (1..=36u64)
        .map(|i| make_bt_group(i, payload.clone()))
        .collect();

    // All 36 groups share the exact same allocation in memory.
    let bytes_of = |group: &Arc<RwLock<RequestGroup>>| {
        group.read().unwrap().bt_metadata_data().unwrap().bytes()
    };
    let first = bytes_of(&groups[0]);
    for group in &groups[1..] {
        assert!(Arc::ptr_eq(&first, &bytes_of(group)));
    }

    let t0 = Instant::now();
    save_to_file_with_results(&session_path, &groups, &[])
        .await
        .unwrap();
    let first_save = t0.elapsed();

    let session_size = std::fs::metadata(&session_path).unwrap().len();
    assert!(
        session_size < 1024 * 1024,
        "session.txt must be under 1 MB, got {session_size}"
    );

    let torrents_dir = torrents_dir_for_session(&session_path);
    let sidecar_files: Vec<_> = std::fs::read_dir(&torrents_dir)
        .unwrap()
        .filter_map(|e| e.ok())
        .collect();
    assert_eq!(sidecar_files.len(), 1);
    let sidecar_path = sidecar_files[0].path();
    let sidecar_size = std::fs::metadata(&sidecar_path).unwrap().len();
    assert_eq!(sidecar_size, payload.len() as u64);
    let mtime1 = std::fs::metadata(&sidecar_path).unwrap().modified().unwrap();

    // Second save must not rewrite the sidecar file.
    std::thread::sleep(std::time::Duration::from_millis(20));
    let t1 = Instant::now();
    save_to_file_with_results(&session_path, &groups, &[])
        .await
        .unwrap();
    let second_save = t1.elapsed();
    let mtime2 = std::fs::metadata(&sidecar_path).unwrap().modified().unwrap();
    // Not eprintln: of a test that passes the log would not show it.
    writeln!(
        std::io::stderr(),
        "SESS-5: session {session_size} B, description {sidecar_size} B, first save {first_save:?}, second save {second_save:?}, second save wrote a description: {}",
        mtime1 != mtime2
    )
    .unwrap();
    assert_eq!(mtime1, mtime2, "second save must not rewrite sidecar");
}

#[tokio::test]
async fn roundtrip_ref_missing_damaged_two_same_infohash_prune_and_stopped() {
    let dir = TempDir::new().unwrap();
    let session_path = dir.path().join("session.txt");

    let meta_a = b"d8:announce15:http://a.test/14:infod4:name1:a12:piece lengthi16384e6:pieces20:01234567890123456789ee".to_vec();
    let meta_b = b"d8:announce15:http://b.test/24:infod4:name1:a12:piece lengthi16384e6:pieces20:01234567890123456789ee".to_vec();

    let g1 = make_bt_group(1, meta_a.clone());
    let g2 = make_bt_group(2, meta_b.clone());

    // Stopped result with force-save=true and metadata.
    let mut stopped = DownloadResult::new(
        GroupId::new(3),
        DownloadStatus::Complete,
        DownloadResultCode::Finished,
    );
    stopped.set_option_snapshot(Some(std::collections::HashMap::from([(
        "force-save".to_string(),
        serde_json::Value::String("true".to_string()),
    )])));
    let g3 = make_bt_group(3, meta_a.clone());
    stopped.fill_from_group(&g3.read().unwrap());
    stopped.files.push(crate::request::request_group::FileEntry {
        index: 1,
        name: String::new(),
        path: "a".to_string(),
        length: 1,
        completed_length: 1,
        selected: true,
        uris: vec![crate::request::request_group::UriEntry {
            uri: "magnet:?xt=urn:btih:0000000000000000000000000000000000000003".to_string(),
            status: "used".to_string(),
        }],
    });

    save_to_file_with_results(&session_path, &[g1.clone(), g2.clone()], &[stopped])
        .await
        .unwrap();

    let entries = load_from_file(&session_path).await.unwrap();
    assert_eq!(entries.len(), 3);
    let ref1 = entries[0].options.get(BT_METADATA_REF_KEY).unwrap().clone();
    let ref2 = entries[1].options.get(BT_METADATA_REF_KEY).unwrap().clone();
    let ref3 = entries[2].options.get(BT_METADATA_REF_KEY).unwrap().clone();
    assert_ne!(ref1, ref2, "different trackers must have distinct SHA-256 refs");
    assert_eq!(ref1, ref3, "stopped result shares ref with active group");

    // Load valid ref.
    let loaded_a = load_metadata_from_ref(&session_path, &ref1).unwrap();
    assert_eq!(loaded_a.as_slice(), meta_a.as_slice());

    // Damaged file returns None.
    let torrents_dir = torrents_dir_for_session(&session_path);
    std::fs::write(torrents_dir.join(&ref2), b"corrupted").unwrap();
    assert!(load_metadata_from_ref(&session_path, &ref2).is_none());

    // Missing file returns None.
    std::fs::remove_file(torrents_dir.join(&ref2)).unwrap();
    assert!(load_metadata_from_ref(&session_path, &ref2).is_none());

    // Non-matching filename in torrents_dir must not be pruned.
    let foreign = torrents_dir.join("notes.txt");
    std::fs::write(&foreign, b"keep").unwrap();

    // Save only g1 -> ref2 (if recreated) is pruned, foreign stays.
    std::fs::write(torrents_dir.join(&ref2), &meta_b).unwrap();
    save_to_file_with_results(&session_path, &[g1], &[])
        .await
        .unwrap();
    assert!(torrents_dir.join(&ref1).exists());
    assert!(!torrents_dir.join(&ref2).exists());
    assert!(foreign.exists());
}

#[tokio::test]
async fn sidecar_write_failure_falls_back_to_inline_metadata() {
    let dir = TempDir::new().unwrap();
    let session_path = dir.path().join("session.txt");
    // Block sidecar directory creation by placing a regular file at its path.
    let torrents_dir = torrents_dir_for_session(&session_path);
    std::fs::write(&torrents_dir, b"not a dir").unwrap();

    let meta = b"fallback-torrent-bytes".to_vec();
    let g1 = make_bt_group(10, meta);
    save_to_file_with_results(&session_path, &[g1], &[])
        .await
        .unwrap();

    let entries = load_from_file(&session_path).await.unwrap();
    assert_eq!(entries.len(), 1);
    assert!(entries[0].options.get(BT_METADATA_REF_KEY).is_none());
    assert!(entries[0].options.get(BT_METADATA_DATA_KEY).is_some());
}

#[tokio::test]
async fn locked_sidecar_keeps_unresolved_ref_across_save_and_recovers() {
    let dir = TempDir::new().unwrap();
    let session_path = dir.path().join("session.txt");
    let meta = b"locked-torrent-metadata-bytes".to_vec();
    let g1 = make_bt_group(20, meta.clone());
    save_to_file_with_results(&session_path, &[g1], &[])
        .await
        .unwrap();

    let entries = load_from_file(&session_path).await.unwrap();
    let sha = entries[0].options.get(BT_METADATA_REF_KEY).unwrap().clone();
    let sidecar = torrents_dir_for_session(&session_path).join(&sha);

    #[cfg(windows)]
    {
        use std::os::windows::fs::OpenOptionsExt;
        let _lock = std::fs::OpenOptions::new()
            .read(true)
            .share_mode(0)
            .open(&sidecar)
            .unwrap();

        assert!(matches!(
            load_metadata_from_ref_detailed(&session_path, &sha),
            LoadMetadataOutcome::Unavailable
        ));

        // Simulate restored group keeping its unresolved ref and saving while locked.
        let restored = RequestGroup::new(
            GroupId::new(20),
            vec!["bt://0000000000000000000000000000000000000020".to_string()],
            DownloadOptions::default(),
        );
        restored.set_saved_bt_metadata(SavedBtMetadata::NotRead {
            sha256: sha.clone(),
            session_path: session_path.clone(),
        });
        let restored = Arc::new(RwLock::new(restored));

        save_to_file_with_results(&session_path, &[restored], &[])
            .await
            .unwrap();
        let after_save = load_from_file(&session_path).await.unwrap();
        assert_eq!(
            after_save[0].options.get(BT_METADATA_REF_KEY).map(String::as_str),
            Some(sha.as_str())
        );
        assert!(sidecar.exists(), "locked sidecar must not be pruned");
    }

    // After lock is released, loading succeeds again.
    let recovered = load_metadata_from_ref(&session_path, &sha).unwrap();
    assert_eq!(recovered.as_slice(), meta.as_slice());
}

#[tokio::test]
async fn concurrent_saves_are_serialized_and_preserve_sidecars() {
    let dir = TempDir::new().unwrap();
    let session_path = dir.path().join("session.txt");
    let g1 = make_bt_group(30, b"concurrent-meta-a".to_vec());
    let g2 = make_bt_group(31, b"concurrent-meta-b".to_vec());

    let (first, both) = ([g1.clone()], [g1.clone(), g2.clone()]);
    let (r1, r2) = tokio::join!(
        save_to_file_with_results(&session_path, &first, &[]),
        save_to_file_with_results(&session_path, &both, &[]),
    );
    r1.unwrap();
    r2.unwrap();

    let entries = load_from_file(&session_path).await.unwrap();
    for entry in &entries {
        let sha = entry.options.get(BT_METADATA_REF_KEY).unwrap();
        assert!(
            load_metadata_from_ref(&session_path, sha).is_some(),
            "every ref in final session must exist on disk"
        );
    }
}

#[tokio::test]
async fn damaged_sidecar_stays_on_load_and_is_repaired_on_save_and_leftover_tmp_pruned() {
    let dir = TempDir::new().unwrap();
    let session_path = dir.path().join("session.txt");
    let meta = b"good-torrent-metadata-bytes".to_vec();
    let g1 = make_bt_group(40, meta.clone());
    save_to_file_with_results(&session_path, &[g1.clone()], &[])
        .await
        .unwrap();

    let entries = load_from_file(&session_path).await.unwrap();
    let sha = entries[0].options.get(BT_METADATA_REF_KEY).unwrap().clone();
    let torrents_dir = torrents_dir_for_session(&session_path);
    let sidecar = torrents_dir.join(&sha);

    // Damaged with the right length, as a crash of the machine leaves it; the save before has seen the file right.
    std::thread::sleep(std::time::Duration::from_millis(20));
    std::fs::write(&sidecar, vec![0u8; meta.len()]).unwrap();
    assert!(matches!(
        load_metadata_from_ref_detailed(&session_path, &sha),
        LoadMetadataOutcome::Unavailable
    ));
    assert!(sidecar.exists(), "the entry keeps its reference, so the file stays");

    // Also plant a leftover crash temp file.
    let leftover = torrents_dir.join(format!(".{sha}.99999.deadbeef.tmp"));
    std::fs::write(&leftover, b"partial").unwrap();

    save_to_file_with_results(&session_path, &[g1], &[])
        .await
        .unwrap();
    assert!(!leftover.exists(), "leftover tmp file must be pruned");
    let repaired = load_metadata_from_ref(&session_path, &sha).unwrap();
    assert_eq!(repaired.as_slice(), meta.as_slice());
}

#[tokio::test]
async fn select_file_survives_session_save_and_reload_for_group_and_stopped_result() {
    let dir = TempDir::new().unwrap();
    let session_path = dir.path().join("session.txt");
    let meta = b"three-file-torrent-bytes".to_vec();

    let opts = DownloadOptions {
        select_file: Some("2".to_string()),
        ..Default::default()
    };
    let group = RequestGroup::new(
        GroupId::new(50),
        vec!["magnet:?xt=urn:btih:0000000000000000000000000000000000000050".to_string()],
        opts,
    );
    group.set_bt_metadata_data(meta.clone());
    let group = Arc::new(RwLock::new(group));

    let mut stopped = DownloadResult::new(
        GroupId::new(51),
        DownloadStatus::Complete,
        DownloadResultCode::Finished,
    );
    stopped.set_option_snapshot(Some(std::collections::HashMap::from([
        ("force-save".to_string(), serde_json::Value::String("true".to_string())),
        ("select-file".to_string(), serde_json::Value::String("3".to_string())),
    ])));
    stopped.fill_from_group(&group.read().unwrap());
    stopped.files.push(crate::request::request_group::FileEntry {
        index: 1,
        name: String::new(),
        path: "f3".to_string(),
        length: 1,
        completed_length: 1,
        selected: true,
        uris: vec![crate::request::request_group::UriEntry {
            uri: "magnet:?xt=urn:btih:0000000000000000000000000000000000000051".to_string(),
            status: "used".to_string(),
        }],
    });

    save_to_file_with_results(&session_path, &[group], &[stopped])
        .await
        .unwrap();
    let entries = load_from_file(&session_path).await.unwrap();
    assert_eq!(entries.len(), 2);
    assert_eq!(entries[0].options.get("select-file").map(String::as_str), Some("2"));
    assert_eq!(entries[1].options.get("select-file").map(String::as_str), Some("3"));
}

#[tokio::test]
async fn a_stopped_download_keeps_the_reference_of_a_file_that_could_not_be_read() {
    let dir = TempDir::new().unwrap();
    let session_path = dir.path().join("session.txt");
    let meta = BtMetadata::from_slice(b"held-while-the-download-failed");
    let torrents_dir = torrents_dir_for_session(&session_path);
    write_metadata_file(&torrents_dir, &meta).unwrap();

    let uri = "bt://0000000000000060";
    let group = RequestGroup::new(
        GroupId::new(60),
        vec![uri.to_string()],
        DownloadOptions::default(),
    );
    group.set_saved_bt_metadata(SavedBtMetadata::NotRead {
        sha256: meta.sha256().to_string(),
        session_path: session_path.clone(),
    });
    let mut stopped = DownloadResult::new(
        GroupId::new(60),
        DownloadStatus::Error("no description".to_string()),
        DownloadResultCode::UnknownError,
    );
    stopped.fill_from_group(&group);
    stopped.files = vec![crate::request::request_group::FileEntry {
        index: 1,
        name: String::new(),
        path: "a".to_string(),
        length: 1,
        completed_length: 0,
        selected: true,
        uris: vec![crate::request::request_group::UriEntry {
            uri: uri.to_string(),
            status: "used".to_string(),
        }],
    }];

    save_to_file_with_results(&session_path, &[], &[stopped])
        .await
        .unwrap();
    let entries = load_from_file(&session_path).await.unwrap();
    assert_eq!(
        entries[0].options.get(BT_METADATA_REF_KEY).map(String::as_str),
        Some(meta.sha256())
    );
    assert!(load_metadata_from_ref(&session_path, meta.sha256()).is_some());
}

#[tokio::test]
async fn a_save_that_fails_leaves_the_old_session_with_its_descriptions() {
    let dir = TempDir::new().unwrap();
    let session_path = dir.path().join("session.txt");
    let tmp_path = beside_session(&session_path, ".sess.tmp");
    let old = make_bt_group(70, b"description-of-the-old-session".to_vec());
    let new = make_bt_group(71, b"description-of-the-new-session".to_vec());
    save_to_file_with_results(&session_path, &[old], &[])
        .await
        .unwrap();
    let before = std::fs::read(&session_path).unwrap();
    let sha = BtMetadata::from_slice(b"description-of-the-old-session")
        .sha256()
        .to_string();

    // The new session cannot be written.
    std::fs::create_dir(&tmp_path).unwrap();
    assert!(
        save_to_file_with_results(&session_path, &[new.clone()], &[])
            .await
            .is_err()
    );
    std::fs::remove_dir(&tmp_path).unwrap();
    assert_eq!(std::fs::read(&session_path).unwrap(), before);
    assert!(load_metadata_from_ref(&session_path, &sha).is_some());

    // It is written, and the old one cannot be replaced.
    #[cfg(windows)]
    {
        use std::os::windows::fs::OpenOptionsExt;
        let held = std::fs::OpenOptions::new()
            .read(true)
            .share_mode(1)
            .open(&session_path)
            .unwrap();
        assert!(
            save_to_file_with_results(&session_path, &[new.clone()], &[])
                .await
                .is_err()
        );
        drop(held);
        assert!(!tmp_path.exists(), "no half session is left");
        assert_eq!(std::fs::read(&session_path).unwrap(), before);
        assert!(load_metadata_from_ref(&session_path, &sha).is_some());
    }

    save_to_file_with_results(&session_path, &[new], &[])
        .await
        .unwrap();
    assert!(load_metadata_from_ref(&session_path, &sha).is_none());
}

#[tokio::test]
async fn what_a_crash_leaves_is_read_and_goes_with_the_next_save() {
    let dir = TempDir::new().unwrap();
    let session_path = dir.path().join("session.txt");
    let torrents_dir = torrents_dir_for_session(&session_path);
    let kept = make_bt_group(80, b"description-in-use".to_vec());
    save_to_file_with_results(&session_path, &[kept.clone()], &[])
        .await
        .unwrap();
    let used = BtMetadata::from_slice(b"description-in-use");

    // One written for a session that was not, one of the session before, and the half of the next session.
    let unused = [
        BtMetadata::from_slice(b"written-before-the-crash"),
        BtMetadata::from_slice(b"not-removed-before-the-crash"),
    ];
    for meta in &unused {
        write_metadata_file(&torrents_dir, meta).unwrap();
    }
    let half = dir.path().join("session.txt.sess.tmp");
    std::fs::write(&half, b"half").unwrap();

    let entries = load_from_file(&session_path).await.unwrap();
    assert_eq!(entries.len(), 1);
    assert_eq!(
        entries[0].options.get(BT_METADATA_REF_KEY).map(String::as_str),
        Some(used.sha256())
    );
    save_to_file_with_results(&session_path, &[kept], &[])
        .await
        .unwrap();
    assert!(load_metadata_from_ref(&session_path, used.sha256()).is_some());
    for meta in &unused {
        assert!(!torrents_dir.join(meta.sha256()).exists());
    }
    assert!(!half.exists());
}

#[tokio::test]
async fn a_torrent_result_without_a_requested_address_stays_in_the_session() {
    let dir = TempDir::new().unwrap();
    let session_path = dir.path().join("session.txt");
    let group = make_bt_group(90, b"description-of-a-stopped-torrent".to_vec());
    let mut stopped = DownloadResult::new(
        GroupId::new(90),
        DownloadStatus::Error("no space".to_string()),
        DownloadResultCode::NotEnoughDiskSpace,
    );
    stopped.fill_from_group(&group.read().unwrap());
    // As its files are when only the second is chosen: none has an address.
    stopped.files.iter_mut().for_each(|file| file.uris.clear());
    save_to_file_with_results(&session_path, &[], &[stopped])
        .await
        .unwrap();
    let entries = load_from_file(&session_path).await.unwrap();
    assert_eq!(entries.len(), 1);
    assert_eq!(entries[0].uris, vec![format!("magnet:?xt=urn:btih:{:040x}", 90)]);
    assert!(entries[0].options.contains_key(BT_METADATA_REF_KEY));
}

#[tokio::test]
async fn sessions_that_differ_only_in_the_extension_keep_their_own_descriptions() {
    let dir = TempDir::new().unwrap();
    let (text, packed) = (dir.path().join("queue.txt"), dir.path().join("queue.gz"));
    // A session of this name, or what a session called "queue" is writing.
    let other = dir.path().join("queue.sess.tmp");
    std::fs::write(&other, b"not of these two").unwrap();
    let first = make_bt_group(91, b"description-of-the-text".to_vec());
    let second = make_bt_group(92, b"description-of-the-packed-one".to_vec());
    save_to_file_with_results(&text, &[first], &[]).await.unwrap();
    save_to_file_with_results(&packed, &[second], &[])
        .await
        .unwrap();
    for (session, bytes) in [
        (&text, &b"description-of-the-text"[..]),
        (&packed, &b"description-of-the-packed-one"[..]),
    ] {
        let sha = BtMetadata::from_slice(bytes).sha256().to_string();
        let loaded = load_metadata_from_ref(session, &sha);
        assert_eq!(loaded.as_deref(), Some(bytes));
    }
    assert_eq!(std::fs::read(&other).unwrap(), b"not of these two");
}

#[test]
fn the_table_does_not_keep_a_description_that_no_download_holds() {
    let bytes = b"held-by-two-and-then-by-none".to_vec();
    let digest = sha256_digest(&bytes);
    let first = BtMetadata::from_bytes(bytes.clone());
    let second = BtMetadata::from_bytes(bytes);
    let kept = Arc::downgrade(&first.bytes());
    drop(first);
    assert!(kept.upgrade().is_some());
    drop(second);
    assert!(kept.upgrade().is_none());
    let table = intern_table().lock().unwrap();
    // What the table still has is the empty handle, not the bytes: those are an allocation of their own.
    let left: Option<&Weak<Vec<u8>>> = table.get(&digest);
    assert!(left.is_none_or(|weak| weak.upgrade().is_none()));
}

#[tokio::test]
async fn a_reference_goes_into_another_session_only_with_its_description() {
    let dir = TempDir::new().unwrap();
    let (source, target) = (dir.path().join("source.txt"), dir.path().join("target.txt"));
    let meta = BtMetadata::from_slice(b"description-of-the-source");
    let unread = RequestGroup::new(
        GroupId::new(93),
        vec!["bt://000000000000005d".to_string()],
        DownloadOptions::default(),
    );
    unread.set_saved_bt_metadata(SavedBtMetadata::NotRead {
        sha256: meta.sha256().to_string(),
        session_path: source.clone(),
    });
    let groups = [Arc::new(RwLock::new(unread))];
    std::fs::write(&target, b"the target as it was").unwrap();

    // Neither there nor here: the target stays, and the source's own save keeps the reference.
    assert!(save_to_file_with_results(&target, &groups, &[]).await.is_err());
    assert_eq!(std::fs::read(&target).unwrap(), b"the target as it was");
    save_to_file_with_results(&source, &groups, &[]).await.unwrap();
    let entries = load_from_file(&source).await.unwrap();
    assert!(entries[0].options.contains_key(BT_METADATA_REF_KEY));
    assert!(save_to_file_with_entries(&target, &entries).await.is_err());
    assert_eq!(std::fs::read(&target).unwrap(), b"the target as it was");
    // The session that has the reference already may be written with it.
    save_to_file_with_entries(&source, &entries).await.unwrap();

    write_metadata_file(&torrents_dir_for_session(&source), &meta).unwrap();
    save_to_file_with_results(&target, &groups, &[]).await.unwrap();
    assert!(load_metadata_from_ref(&target, meta.sha256()).is_some());
    save_to_file_with_entries(&target, &entries).await.unwrap();

    // Once it is at the target, the source is not needed.
    std::fs::remove_dir_all(torrents_dir_for_session(&source)).unwrap();
    save_to_file_with_results(&target, &groups, &[]).await.unwrap();
    assert!(load_metadata_from_ref(&target, meta.sha256()).is_some());
}

#[tokio::test]
async fn an_entry_is_refused_when_its_description_cannot_be_read_at_the_target() {
    use crate::session::session_entry::SessionEntry;

    let dir = TempDir::new().unwrap();
    let target = dir.path().join("target.txt");
    let meta = BtMetadata::from_slice(b"description-that-is-whole");
    let sha = meta.sha256().to_string();
    let entry = |uri: String, key: &str| {
        SessionEntry::new(94, vec![uri]).with_options(std::collections::HashMap::from([(
            key.to_string(),
            sha.clone(),
        )]))
    };
    let referring = [entry("bt://000000000000005e".to_string(), BT_METADATA_REF_KEY)];
    let plain = || "https://example.test/plain.bin".to_string();

    // The hash as another option or in an address is no reference.
    let as_option = entry(plain(), "out").serialize();
    let in_address = SessionEntry::new(95, vec![format!("https://example.test/{sha}")]).serialize();
    let file = torrents_dir_for_session(&target).join(&sha);
    std::fs::create_dir_all(file.parent().unwrap()).unwrap();
    for present in [as_option, in_address] {
        std::fs::write(&target, &present).unwrap();
        for damaged in [None, Some(&b""[..]), Some(&meta[..5])] {
            let _ = std::fs::remove_file(&file);
            if let Some(bytes) = damaged {
                std::fs::write(&file, bytes).unwrap();
            }
            assert!(save_to_file_with_entries(&target, &referring).await.is_err());
            assert_eq!(std::fs::read_to_string(&target).unwrap(), present);
        }
    }

    // An entry that has the reference already is kept, whatever its file is like.
    std::fs::write(&target, referring[0].serialize()).unwrap();
    save_to_file_with_entries(&target, &referring).await.unwrap();
    let kept = load_from_file(&target).await.unwrap();
    assert_eq!(kept[0].options.get(BT_METADATA_REF_KEY), Some(&sha));
}
