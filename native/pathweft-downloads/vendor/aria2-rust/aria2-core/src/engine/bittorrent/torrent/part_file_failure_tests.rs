//! Places that cannot be written, damaged part files and interrupted writes.

use super::*;

#[tokio::test]
async fn import_into_unwritable_folder_beside_writable_folder() {
    let tmp = tempfile::tempdir().unwrap();
    let user_dir = tmp.path().join("user");
    let part_path = tmp.path().join("parts").join("import_err.part");
    let blocker = tmp.path().join("not_a_dir");
    std::fs::write(&blocker, b"file").unwrap();

    let mut payload = Vec::with_capacity(100);
    payload.extend(std::iter::repeat_n(b'A', 30));
    payload.extend(std::iter::repeat_n(b'B', 40));
    payload.extend(std::iter::repeat_n(b'C', 30));

    let info = make_v1_info(
        "imp",
        100,
        vec![("a.bin", 30), ("b.bin", 40), ("c.bin", 30)],
        &payload,
    );
    let pf = Arc::new(PartFile::new(part_path.clone(), 100, 1));
    let mut layout = MultiFileLayout::from_info_dict(&info, &user_dir)
        .unwrap()
        .with_part_file(Arc::clone(&pf));
    // Initially only B is selected; A and C go to part file.
    layout.set_selected_files(&[false, true, false]);
    write_piece_to_multi_files_coalesced(&layout, 0, &Bytes::from(payload.clone()), 100)
        .await
        .unwrap();

    // Now select A (unwritable place) and C (writable place) and import.
    layout
        .set_file_absolute_path(0, blocker.join("sub").join("a.bin"))
        .unwrap();
    layout.set_selected_files(&[true, true, true]);
    let (copied, failed) = layout.import_selected_files_from_part_file(&Default::default(), None).await;

    assert!(copied, "C should still be copied even though A failed");
    assert_eq!(failed, vec![0]);
    assert!(layout.file_error(0).is_some());
    assert!(layout.file_error(2).is_none());
    assert_eq!(
        std::fs::read(user_dir.join("c.bin")).unwrap(),
        vec![b'C'; 30]
    );
    // A's slot in the part file is kept so A can be imported once fixed.
    assert!(pf.has_piece_range(0, 0, 30).await);
}

#[tokio::test]
async fn gone_place_routes_to_part_file_b_completes_then_error_cleared_a_completes() {
    let tmp = tempfile::tempdir().unwrap();
    let user_dir = tmp.path().join("user");
    let part_path = tmp.path().join("parts").join("shared_err.part");
    let blocker = tmp.path().join("gone_drive_blocker");
    std::fs::write(&blocker, b"x").unwrap();

    // Piece 0: A (0..100). Piece 1: A (0..40) + B (40..100).
    let mut payload = Vec::with_capacity(200);
    payload.extend(std::iter::repeat_n(b'A', 140));
    payload.extend(std::iter::repeat_n(b'B', 60));

    let info = make_v1_info("gone", 100, vec![("a.bin", 140), ("b.bin", 60)], &payload);
    let pf = Arc::new(PartFile::new(part_path.clone(), 100, 2));
    let mut layout = MultiFileLayout::from_info_dict(&info, &user_dir)
        .unwrap()
        .with_part_file(Arc::clone(&pf));
    layout
        .set_file_absolute_path(0, blocker.join("sub").join("a.bin"))
        .unwrap();
    layout.set_selected_files(&[true, true]);

    // Piece 0 (only A): fails, records error on A, excluded from healthy_selected_pieces.
    let res0 = write_piece_to_multi_files_coalesced(
        &layout,
        0,
        &Bytes::copy_from_slice(&payload[0..100]),
        100,
    )
    .await;
    assert!(res0.is_err());
    assert!(layout.file_error(0).is_some());
    assert_eq!(layout.healthy_selected_pieces(), vec![1]);

    // Piece 1 (shared A + B): A's bytes (0..40) go to part file, B completes!
    write_piece_to_multi_files_coalesced(
        &layout,
        1,
        &Bytes::copy_from_slice(&payload[100..200]),
        100,
    )
    .await
    .unwrap();
    assert_eq!(
        std::fs::read(user_dir.join("b.bin")).unwrap(),
        vec![b'B'; 60]
    );
    assert!(pf.has_piece_range(1, 0, 40).await);
    // Download would now end with A's error since all healthy pieces are done.
    assert!(layout.first_selected_file_error().is_some());

    // Now clear error and give A a valid place: A imports its tail from part file, then piece 0 completes A!
    let a_new = user_dir.join("a_fixed.bin");
    layout.set_file_absolute_path(0, a_new.clone()).unwrap();
    layout.clear_file_error(0);
    let (copied, failed) = layout.import_selected_files_from_part_file(&Default::default(), None).await;
    assert!(copied);
    assert!(failed.is_empty());
    write_piece_to_multi_files_coalesced(
        &layout,
        0,
        &Bytes::copy_from_slice(&payload[0..100]),
        100,
    )
    .await
    .unwrap();
    assert_eq!(std::fs::read(&a_new).unwrap(), vec![b'A'; 140]);
}

#[tokio::test]
async fn part_dir_not_writable_returns_fatal_error() {
    let tmp = tempfile::tempdir().unwrap();
    let user_dir = tmp.path().join("user");
    let blocker = tmp.path().join("unwritable_part_parent");
    std::fs::write(&blocker, b"not a dir").unwrap();
    let bad_part_path = blocker.join("sub").join("x.part");

    let payload = vec![0x42u8; 100];
    let info = make_v1_info("pf_err", 100, vec![("a.bin", 40), ("b.bin", 60)], &payload);
    let pf = Arc::new(PartFile::new(bad_part_path, 100, 1));
    let mut layout = MultiFileLayout::from_info_dict(&info, &user_dir)
        .unwrap()
        .with_part_file(pf);
    layout.set_selected_files(&[false, true]);

    let err = write_piece_to_multi_files_coalesced(&layout, 0, &Bytes::from(payload), 100)
        .await
        .unwrap_err();
    assert!(
        matches!(err, crate::error::Aria2Error::Fatal(_)),
        "part file write failure must be Fatal, got {err:?}"
    );
}

#[tokio::test]
async fn two_downloads_of_one_hash_share_part_file_and_removing_one_keeps_it() {
    let tmp = tempfile::tempdir().unwrap();
    let part_path = tmp.path().join("shared_hash.part");

    let pf1 = PartFile::open_shared(part_path.clone(), 64, 2);
    let pf2 = PartFile::open_shared(part_path.clone(), 64, 2);
    assert!(Arc::ptr_eq(&pf1, &pf2));

    pf1.write_piece_range(0, 0, &[0x99u8; 32], None)
        .await
        .unwrap();
    assert!(part_path.exists());

    // Removing download 1 drops pf1, but pf2 is still alive -> file stays!
    let removed_first = PartFile::remove_if_unused(&part_path, Some(pf1)).unwrap();
    assert!(!removed_first);
    assert!(part_path.exists());
    assert_eq!(
        pf2.read_piece_range(0, 0, 32, None).await.unwrap().unwrap(),
        vec![0x99u8; 32]
    );

    // Removing download 2 drops pf2 -> no live handle left -> file is removed!
    let removed_second = PartFile::remove_if_unused(&part_path, Some(pf2)).unwrap();
    assert!(removed_second);
    assert!(!part_path.exists());
}

#[tokio::test]
async fn corrupt_slot_index_and_duplicate_slot_rejected_on_load() {
    let tmp = tempfile::tempdir().unwrap();
    let part_path = tmp.path().join("corrupt.part");

    let pf = PartFile::new(part_path.clone(), 64, 3);
    pf.write_piece_range(0, 0, &[0xAAu8; 16], None)
        .await
        .unwrap();
    pf.write_piece_range(1, 0, &[0xBBu8; 16], None)
        .await
        .unwrap();

    // Corrupt header: set piece 1 to duplicate slot 0, and piece 2 to out-of-bounds slot 999.
    let mut raw = std::fs::read(&part_path).unwrap();
    raw[24 + 4..24 + 8].copy_from_slice(&0u32.to_le_bytes());
    raw[24 + 8..24 + 12].copy_from_slice(&999u32.to_le_bytes());
    std::fs::write(&part_path, &raw).unwrap();

    let pf2 = PartFile::new(part_path, 64, 3);
    assert!(pf2.has_piece_range(0, 0, 16).await);
    assert!(
        !pf2.has_piece(1).await,
        "duplicate slot must be treated as empty"
    );
    assert!(
        !pf2.has_piece(2).await,
        "out-of-bounds slot must be treated as empty"
    );
}

#[tokio::test]
async fn four_mib_piece_in_16kib_blocks_syncs_at_most_twice() {
    use crate::engine::bittorrent::piece::downloader::write_piece_block_to_multi_files;

    let tmp = tempfile::tempdir().unwrap();
    let user_dir = tmp.path().join("user");
    let part_path = tmp.path().join("parts").join("sync4m.part");

    let piece_len = 4 * 1024 * 1024u32;
    let block_size = 16 * 1024u32;
    let unselected_len = piece_len - block_size;
    let mut payload = vec![0u8; piece_len as usize];
    for (i, b) in payload.iter_mut().enumerate() {
        *b = (i % 251) as u8;
    }

    let info = make_v1_info(
        "sync4m",
        piece_len,
        vec![
            ("a.bin", unselected_len as u64),
            ("b.bin", block_size as u64),
        ],
        &payload,
    );
    let pf = Arc::new(PartFile::new(part_path.clone(), piece_len, 1));
    let mut layout = MultiFileLayout::from_info_dict(&info, &user_dir)
        .unwrap()
        .with_part_file(Arc::clone(&pf));
    layout.set_selected_files(&[false, true]);
    layout.create_directories().unwrap();

    // Receive all 256 x 16 KiB blocks one by one via block-wise writer.
    let mut off = 0u32;
    while off < piece_len {
        let end = (off + block_size).min(piece_len);
        write_piece_block_to_multi_files(
            &layout,
            0,
            off,
            &Bytes::copy_from_slice(&payload[off as usize..end as usize]),
            8,
        )
        .await
        .unwrap();
        off = end;
    }
    // Zero syncs before hash check / commit!
    assert_eq!(pf.sync_count(), 0);
    // Reading inside the running download sees staged bytes.
    assert_eq!(
        pf.read_piece_range(0, 0, unselected_len, None)
            .await
            .unwrap()
            .unwrap(),
        payload[..unselected_len as usize]
    );

    // Commit once after hash verification -> at most 2 syncs total.
    pf.commit_piece(0, None).await.unwrap();
    assert!(
        pf.sync_count() <= 2,
        "expected at most 2 syncs for 4 MiB piece, got {}",
        pf.sync_count()
    );

    // Reopen from disk and verify bytes survived.
    let pf2 = PartFile::new(part_path, piece_len, 1);
    assert_eq!(
        pf2.read_piece_range(0, 0, unselected_len, None)
            .await
            .unwrap()
            .unwrap(),
        payload[..unselected_len as usize]
    );
}

#[tokio::test]
async fn stop_between_blocks_and_commit_leaves_no_recorded_range() {
    let tmp = tempfile::tempdir().unwrap();
    let part_path = tmp.path().join("uncommitted.part");

    let pf = PartFile::new(part_path.clone(), 64 * 1024, 2);
    pf.stage_piece_range(0, 0, &[0xAB; 16 * 1024], None)
        .await
        .unwrap();
    pf.stage_piece_range(0, 16 * 1024, &[0xCD; 16 * 1024], None)
        .await
        .unwrap();
    assert_eq!(pf.sync_count(), 0);
    drop(pf);

    // Reopen after stop before commit: nothing is recorded on disk.
    let pf2 = PartFile::new(part_path, 64 * 1024, 2);
    assert!(!pf2.has_piece(0).await);
    assert!(!pf2.has_piece_range(0, 0, 16 * 1024).await);
    assert!(
        pf2.read_piece_range(0, 0, 16 * 1024, None)
            .await
            .unwrap()
            .is_none()
    );
}

#[tokio::test]
async fn failed_hash_check_drops_pending_ranges_and_slot() {
    let tmp = tempfile::tempdir().unwrap();
    let part_path = tmp.path().join("rejected.part");

    let pf = PartFile::new(part_path.clone(), 64 * 1024, 2);
    pf.stage_piece_range(0, 0, &[0x55; 16 * 1024], None)
        .await
        .unwrap();
    assert!(pf.has_piece_range(0, 0, 16 * 1024).await);

    // Hash check failed -> discard pending ranges and uncommitted slot.
    pf.discard_pending_piece(0).await;
    assert!(!pf.has_piece(0).await);
    assert!(!pf.has_piece_range(0, 0, 16 * 1024).await);
    assert!(
        pf.read_piece_range(0, 0, 16 * 1024, None)
            .await
            .unwrap()
            .is_none()
    );
    assert_eq!(pf.sync_count(), 0);

    // Reopen from disk: nothing recorded.
    let pf2 = PartFile::new(part_path, 64 * 1024, 2);
    assert!(!pf2.has_piece(0).await);
}
