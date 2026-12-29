use std::sync::Arc;
use std::time::Instant;

use aria2_protocol::bittorrent::torrent::parser::{FileInfo as ParserFileInfo, InfoDict};
use bytes::Bytes;
use sha1::{Digest, Sha1};

use crate::config::parse_file_places;
use crate::engine::bittorrent::peer::upload_session::PieceDataProvider;
use crate::engine::bittorrent::piece::downloader::{
    FileBackedPieceProvider, read_piece_range_from_files, write_piece_to_multi_files,
    write_piece_to_multi_files_coalesced,
};
use crate::engine::bittorrent::torrent::file_layout::MultiFileLayout;
use crate::engine::bittorrent::torrent::part_file::PartFile;
use crate::engine::download_event_hooks::{DownloadEventHooks, DownloadNotification};
use crate::filesystem::open_file_budget::OpenFileBudget;

fn make_v1_info(name: &str, piece_length: u32, files: Vec<(&str, u64)>, data: &[u8]) -> InfoDict {
    let pieces: Vec<[u8; 20]> = data
        .chunks(piece_length as usize)
        .map(|chunk| {
            let mut h = [0u8; 20];
            h.copy_from_slice(&Sha1::digest(chunk));
            h
        })
        .collect();
    InfoDict {
        name: name.to_string(),
        piece_length,
        pieces,
        length: None,
        files: Some(
            files
                .into_iter()
                .map(|(p, length)| ParserFileInfo {
                    length,
                    path: p.split('/').map(ToString::to_string).collect(),
                    md5sum: None,
                })
                .collect(),
        ),
        private: None,
        meta_version: None,
        v2_files: None,
    }
}

#[tokio::test]
async fn abc_shared_pieces_select_b_then_restart_then_select_c() {
    let tmp = tempfile::tempdir().unwrap();
    let user_dir = tmp.path().join("user");
    let part_dir = tmp.path().join("parts");

    // Piece length 100. A = 60 bytes (piece 0: 0..60), B = 100 bytes (piece 0: 60..100, piece 1: 0..60),
    // C = 140 bytes (piece 1: 60..100, piece 2: 0..100).
    let mut payload = Vec::with_capacity(300);
    payload.extend(std::iter::repeat_n(b'A', 60));
    payload.extend(std::iter::repeat_n(b'B', 100));
    payload.extend(std::iter::repeat_n(b'C', 140));

    let info = make_v1_info(
        "pack",
        100,
        vec![("a.bin", 60), ("b.bin", 100), ("c.bin", 140)],
        &payload,
    );
    let part_path = part_dir.join("deadbeef.part");
    let pf = Arc::new(PartFile::new(part_path.clone(), 100, 3));

    let mut layout = MultiFileLayout::from_info_dict(&info, &user_dir)
        .unwrap()
        .with_part_file(Arc::clone(&pf));
    layout.set_selected_files(&[false, true, false]);
    layout.create_directories().unwrap();

    // Write pieces 0 and 1 (all of B, plus boundary bytes of A and C).
    write_piece_to_multi_files_coalesced(
        &layout,
        0,
        &Bytes::copy_from_slice(&payload[0..100]),
        100,
    )
    .await
    .unwrap();
    write_piece_to_multi_files_coalesced(
        &layout,
        1,
        &Bytes::copy_from_slice(&payload[100..200]),
        100,
    )
    .await
    .unwrap();

    // B is in user_dir with exact bytes; A and C do NOT exist in user_dir!
    assert_eq!(
        std::fs::read(user_dir.join("b.bin")).unwrap(),
        vec![b'B'; 100]
    );
    assert!(!user_dir.join("a.bin").exists());
    assert!(!user_dir.join("c.bin").exists());
    assert!(pf.has_piece(0).await);
    assert!(pf.has_piece(1).await);

    // Simulate restart: new PartFile + new MultiFileLayout, now C is also chosen.
    let pf2 = Arc::new(PartFile::new(part_path.clone(), 100, 3));
    let mut layout2 = MultiFileLayout::from_info_dict(&info, &user_dir)
        .unwrap()
        .with_part_file(Arc::clone(&pf2));
    layout2.set_selected_files(&[false, true, false]);

    // Select C at its destination path; its leading 40 bytes come out of the part file without re-fetching.
    let copied = layout2
        .select_file_at(2, user_dir.join("c.bin"), None)
        .await
        .unwrap();
    assert!(copied);
    // Piece 1 has no remaining unselected files (only B and C overlap it), so its slot is freed!
    assert!(!pf2.has_piece(1).await);
    // Piece 0 still has unselected A, so its slot stays!
    assert!(pf2.has_piece(0).await);

    // Now write piece 2 (the rest of C) and verify the whole of C.
    write_piece_to_multi_files_coalesced(
        &layout2,
        2,
        &Bytes::copy_from_slice(&payload[200..300]),
        100,
    )
    .await
    .unwrap();
    assert_eq!(
        std::fs::read(user_dir.join("c.bin")).unwrap(),
        vec![b'C'; 140]
    );

    // Verify all 3 pieces read back with exact SHA-1 hashes.
    for p in 0..3u32 {
        let got = read_piece_range_from_files(&layout2, p, 0, 100)
            .await
            .unwrap();
        assert_eq!(
            Sha1::digest(&got).as_slice(),
            info.pieces[p as usize].as_slice()
        );
    }
}

#[tokio::test]
async fn sharing_border_piece_to_peer_reads_unselected_bytes_from_part_file() {
    let tmp = tempfile::tempdir().unwrap();
    let user_dir = tmp.path().join("user");
    let part_path = tmp.path().join("parts").join("abcd.part");

    let mut payload = Vec::with_capacity(100);
    payload.extend(std::iter::repeat_n(0x11u8, 40));
    payload.extend(std::iter::repeat_n(0x22u8, 60));

    let info = make_v1_info("seed", 100, vec![("a.bin", 40), ("b.bin", 60)], &payload);
    let pf = Arc::new(PartFile::new(part_path, 100, 1));
    let mut layout = MultiFileLayout::from_info_dict(&info, &user_dir)
        .unwrap()
        .with_part_file(pf);
    layout.set_selected_files(&[false, true]);
    layout.create_directories().unwrap();

    write_piece_to_multi_files(&layout, 0, &payload, 100)
        .await
        .unwrap();
    assert!(!user_dir.join("a.bin").exists());

    let provider = FileBackedPieceProvider::new(user_dir.clone(), 100, 1, Some(layout));
    let served = provider.get_piece_data(0, 0, 100).await.unwrap();
    assert_eq!(served, payload);
}

#[tokio::test]
async fn crash_between_data_and_header_leaves_unreferenced_slot() {
    let tmp = tempfile::tempdir().unwrap();
    let part_path = tmp.path().join("crash.part");

    let pf = PartFile::new(part_path.clone(), 64, 2);
    pf.write_uncommitted_slot_for_test(0, 0, &[0xAB; 64])
        .await
        .unwrap();

    // Reopen after crash: piece 0 is NOT named by header, so it is treated as absent.
    let pf2 = PartFile::new(part_path, 64, 2);
    assert!(!pf2.has_piece(0).await);
    assert!(
        pf2.read_piece_range(0, 0, 64, None)
            .await
            .unwrap()
            .is_none()
    );

    // Subsequent write succeeds cleanly and reuses slot 0.
    pf2.write_piece_range(0, 0, &[0xCD; 64], None)
        .await
        .unwrap();
    assert_eq!(
        pf2.read_piece_range(0, 0, 64, None).await.unwrap().unwrap(),
        vec![0xCD; 64]
    );
}

#[tokio::test]
async fn part_file_deleted_between_starts_returns_none_for_border_piece() {
    let tmp = tempfile::tempdir().unwrap();
    let user_dir = tmp.path().join("user");
    let part_path = tmp.path().join("parts").join("del.part");

    let payload = vec![0x5Au8; 100];
    let info = make_v1_info("del", 100, vec![("a.bin", 40), ("b.bin", 60)], &payload);
    let pf = Arc::new(PartFile::new(part_path.clone(), 100, 1));
    let mut layout = MultiFileLayout::from_info_dict(&info, &user_dir)
        .unwrap()
        .with_part_file(pf);
    layout.set_selected_files(&[false, true]);
    write_piece_to_multi_files_coalesced(&layout, 0, &Bytes::from(payload), 100)
        .await
        .unwrap();

    // Delete part file by hand between starts.
    std::fs::remove_file(&part_path).unwrap();

    let pf2 = Arc::new(PartFile::new(part_path, 100, 1));
    let mut layout2 = MultiFileLayout::from_info_dict(&info, &user_dir)
        .unwrap()
        .with_part_file(Arc::clone(&pf2));
    layout2.set_selected_files(&[false, true]);

    assert!(!pf2.has_piece(0).await);
    assert!(
        read_piece_range_from_files(&layout2, 0, 0, 100)
            .await
            .is_none()
    );
}

#[tokio::test]
async fn unwritable_folder_fails_only_that_file_while_other_goes_on() {
    let tmp = tempfile::tempdir().unwrap();
    let good_dir = tmp.path().join("good");
    // Create a regular file where a directory is expected so mkdir/open fails on file 0.
    let blocker = tmp.path().join("blocker_file");
    std::fs::write(&blocker, b"not a dir").unwrap();

    let payload = vec![0x77u8; 200];
    let info = make_v1_info(
        "err",
        100,
        vec![("bad.bin", 100), ("good.bin", 100)],
        &payload,
    );
    let mut layout = MultiFileLayout::from_info_dict(&info, &good_dir).unwrap();
    layout
        .set_file_absolute_path(0, blocker.join("nested").join("bad.bin"))
        .unwrap();
    layout
        .set_file_absolute_path(1, good_dir.join("good.bin"))
        .unwrap();

    // Piece 0 (bad.bin) fails and records per-file error on file 0.
    let err = write_piece_to_multi_files_coalesced(
        &layout,
        0,
        &Bytes::copy_from_slice(&payload[0..100]),
        100,
    )
    .await;
    assert!(err.is_err());
    assert!(layout.file_error(0).is_some());
    assert!(layout.file_error(1).is_none());
    assert!(layout.any_selected_file_healthy());

    // Piece 1 (good.bin) succeeds unaffected.
    write_piece_to_multi_files_coalesced(
        &layout,
        1,
        &Bytes::copy_from_slice(&payload[100..200]),
        100,
    )
    .await
    .unwrap();
    assert_eq!(
        std::fs::read(good_dir.join("good.bin")).unwrap(),
        vec![0x77u8; 100]
    );
}

#[tokio::test]
async fn zero_length_files_and_five_files_inside_one_piece() {
    let tmp = tempfile::tempdir().unwrap();
    let user_dir = tmp.path().join("user");
    let part_path = tmp.path().join("parts").join("five.part");

    // 5 files inside one 100-byte piece, including a 0-length file.
    let mut payload = Vec::new();
    payload.extend(std::iter::repeat_n(1u8, 20));
    payload.extend(std::iter::repeat_n(2u8, 20));
    payload.extend(std::iter::repeat_n(3u8, 20));
    payload.extend(std::iter::repeat_n(4u8, 20));
    payload.extend(std::iter::repeat_n(5u8, 20));

    let info = make_v1_info(
        "five",
        100,
        vec![
            ("f0.bin", 20),
            ("zero.bin", 0),
            ("f1.bin", 20),
            ("f2.bin", 20),
            ("f3.bin", 20),
            ("f4.bin", 20),
        ],
        &payload,
    );
    let pf = Arc::new(PartFile::new(part_path, 100, 1));
    let mut layout = MultiFileLayout::from_info_dict(&info, &user_dir)
        .unwrap()
        .with_part_file(pf);
    // Only f2.bin (index 3) is chosen.
    layout.set_selected_files(&[false, false, false, true, false, false]);
    layout.create_directories().unwrap();

    write_piece_to_multi_files_coalesced(&layout, 0, &Bytes::from(payload.clone()), 100)
        .await
        .unwrap();
    assert_eq!(
        std::fs::read(user_dir.join("f2.bin")).unwrap(),
        vec![3u8; 20]
    );
    for name in ["f0.bin", "zero.bin", "f1.bin", "f3.bin", "f4.bin"] {
        assert!(!user_dir.join(name).exists(), "{name} should not exist");
    }
    let read_back = read_piece_range_from_files(&layout, 0, 0, 100)
        .await
        .unwrap();
    assert_eq!(read_back, payload);
}

#[tokio::test]
async fn hybrid_torrent_with_padding_files_uses_part_file_cleanly() {
    let tmp = tempfile::tempdir().unwrap();
    let user_dir = tmp.path().join("user");
    let part_path = tmp.path().join("parts").join("hybrid.part");

    // Hybrid v1+v2 style: file 0 (60 bytes), .pad/40 (40 bytes), file 1 (60 bytes).
    let mut payload = Vec::new();
    payload.extend(std::iter::repeat_n(0xAAu8, 60));
    payload.extend(std::iter::repeat_n(0x00u8, 40));
    payload.extend(std::iter::repeat_n(0xBBu8, 60));

    let info = make_v1_info(
        "hybrid",
        100,
        vec![("a.bin", 60), (".pad/40", 40), ("b.bin", 60)],
        &payload,
    );
    let pf = Arc::new(PartFile::new(part_path, 100, 2));
    let mut layout = MultiFileLayout::from_info_dict(&info, &user_dir)
        .unwrap()
        .with_part_file(pf);
    // .pad/40 is skipped by MultiFileLayout, so files are [a.bin, b.bin].
    assert_eq!(layout.num_files(), 2);
    layout.set_selected_files(&[false, true]);
    layout.create_directories().unwrap();

    write_piece_to_multi_files_coalesced(
        &layout,
        1,
        &Bytes::copy_from_slice(&payload[100..160]),
        100,
    )
    .await
    .unwrap();
    assert_eq!(
        std::fs::read(user_dir.join("b.bin")).unwrap(),
        vec![0xBBu8; 60]
    );
    assert!(!user_dir.join("a.bin").exists());
}

#[tokio::test]
async fn fourteen_thousand_files_one_chosen_creates_one_file_fast() {
    let tmp = tempfile::tempdir().unwrap();
    let user_dir = tmp.path().join("user");
    let part_path = tmp.path().join("parts").join("many.part");

    let n = 14_000usize;
    let files: Vec<ParserFileInfo> = (0..n)
        .map(|i| ParserFileInfo {
            length: 100,
            path: vec![format!("dir_{}", i / 100), format!("f_{i}.bin")],
            md5sum: None,
        })
        .collect();
    let info = InfoDict {
        name: "huge".to_string(),
        piece_length: 16384,
        pieces: vec![[0u8; 20]; (n * 100).div_ceil(16384)],
        length: None,
        files: Some(files),
        private: None,
        meta_version: None,
        v2_files: None,
    };

    let start = Instant::now();
    let pf = Arc::new(PartFile::new(part_path, 16384, info.pieces.len() as u32));
    let mut layout = MultiFileLayout::from_info_dict(&info, &user_dir)
        .unwrap()
        .with_part_file(pf);
    let mut selected = vec![false; n];
    selected[7_000] = true;
    layout.set_selected_files(&selected);
    layout.create_directories().unwrap();
    let elapsed = start.elapsed();

    // Only dir_70 should exist in user_dir!
    let created_dirs: Vec<_> = std::fs::read_dir(&user_dir)
        .unwrap()
        .map(|e| e.unwrap().file_name().to_string_lossy().into_owned())
        .collect();
    assert_eq!(created_dirs, vec!["dir_70".to_string()]);
    eprintln!("14,000-file torrent start (1 chosen) took {:?}", elapsed);
    assert!(
        elapsed.as_secs() < 5,
        "14,000-file start took too long: {elapsed:?}"
    );
}

#[test]
fn parse_file_places_refuses_duplicates_and_relative_paths() {
    let p1 = if cfg!(windows) {
        r"C:\dl\a.bin"
    } else {
        "/dl/a.bin"
    };
    let p2 = if cfg!(windows) {
        r"C:\dl\b.bin"
    } else {
        "/dl/b.bin"
    };
    let parsed = parse_file_places(&format!("1={p1}\n2={p2}")).unwrap();
    assert_eq!(parsed, vec![(1, p1.to_string()), (2, p2.to_string())]);

    // Duplicate path refused.
    let dup = parse_file_places(&format!("1={p1}\n2={p1}"));
    assert!(dup.is_err());
    assert!(dup.unwrap_err().contains("cannot share the same path"));

    // Relative path refused.
    assert!(parse_file_places("1=relative/a.bin").is_err());
}

#[tokio::test]
async fn file_complete_event_fires_and_open_file_budget_works() {
    let mut stream = DownloadEventHooks::shared().subscribe();
    DownloadEventHooks::shared().fire_file_complete("0000000000000001", 3);
    let notification = stream.recv().await.unwrap();
    assert_eq!(
        notification,
        DownloadNotification::FileComplete {
            gid: "0000000000000001".to_string(),
            file_index: 3,
        }
    );

    let tmp = tempfile::tempdir().unwrap();
    let budget = Arc::new(OpenFileBudget::new(2));
    let pf = PartFile::new(tmp.path().join("budget.part"), 32, 1);
    pf.write_piece_range(0, 0, &[1u8; 32], Some(&budget))
        .await
        .unwrap();
    let got = pf
        .read_piece_range(0, 0, 32, Some(&budget))
        .await
        .unwrap()
        .unwrap();
    assert_eq!(got, vec![1u8; 32]);
}

#[tokio::test]
async fn crash_between_copy_and_freeing_is_idempotent() {
    let tmp = tempfile::tempdir().unwrap();
    let user_dir = tmp.path().join("user");
    let part_path = tmp.path().join("parts").join("copycrash.part");

    let mut payload = Vec::with_capacity(100);
    payload.extend(std::iter::repeat_n(b'A', 40));
    payload.extend(std::iter::repeat_n(b'B', 60));

    let info = make_v1_info("cc", 100, vec![("a.bin", 40), ("b.bin", 60)], &payload);
    let pf = Arc::new(PartFile::new(part_path.clone(), 100, 1));
    let mut layout = MultiFileLayout::from_info_dict(&info, &user_dir)
        .unwrap()
        .with_part_file(Arc::clone(&pf));
    layout.set_selected_files(&[false, true]);
    write_piece_to_multi_files_coalesced(&layout, 0, &Bytes::from(payload.clone()), 100)
        .await
        .unwrap();

    // Simulate a crash right after copying A's bytes to a.bin and syncing,
    // BEFORE freeing slot 0 in the part file.
    std::fs::write(user_dir.join("a.bin"), vec![b'A'; 40]).unwrap();
    assert!(pf.has_piece(0).await);

    // On restart, both A and B are selected; import_selected_files_from_part_file
    // re-copies idempotently, frees slot 0, and removes the empty part file.
    let pf2 = Arc::new(PartFile::new(part_path.clone(), 100, 1));
    let mut layout2 = MultiFileLayout::from_info_dict(&info, &user_dir)
        .unwrap()
        .with_part_file(Arc::clone(&pf2));
    layout2.set_selected_files(&[true, true]);
    let (copied, failed) = layout2.import_selected_files_from_part_file(None).await;
    assert!(copied);
    assert!(failed.is_empty());
    assert!(!pf2.has_piece(0).await);
    assert!(!part_path.exists());
    assert_eq!(
        std::fs::read(user_dir.join("a.bin")).unwrap(),
        vec![b'A'; 40]
    );
    assert_eq!(
        std::fs::read(user_dir.join("b.bin")).unwrap(),
        vec![b'B'; 60]
    );
}

#[tokio::test]
async fn v2_torrent_aligned_files_with_part_file() {
    let tmp = tempfile::tempdir().unwrap();
    let user_dir = tmp.path().join("user");
    let part_path = tmp.path().join("parts").join("v2.part");

    let info = InfoDict {
        name: "v2pack".to_string(),
        piece_length: 100,
        pieces: Vec::new(),
        length: None,
        files: None,
        private: None,
        meta_version: Some(2),
        v2_files: Some(vec![
            ParserFileInfo {
                length: 60,
                path: vec!["a.bin".to_string()],
                md5sum: None,
            },
            ParserFileInfo {
                length: 50,
                path: vec!["b.bin".to_string()],
                md5sum: None,
            },
        ]),
    };

    let pf = Arc::new(PartFile::new(part_path, 100, 2));
    let mut layout = MultiFileLayout::from_info_dict(&info, &user_dir)
        .unwrap()
        .with_part_file(pf);
    layout.set_selected_files(&[false, true]);
    layout.create_directories().unwrap();

    // Piece 1 is b.bin (50 bytes aligned at offset 100).
    write_piece_to_multi_files_coalesced(&layout, 1, &Bytes::from(vec![0x33u8; 50]), 100)
        .await
        .unwrap();
    assert_eq!(
        std::fs::read(user_dir.join("b.bin")).unwrap(),
        vec![0x33u8; 50]
    );
    assert!(!user_dir.join("a.bin").exists());
}

#[tokio::test]
async fn choose_unchoose_choose_again_with_shared_piece_and_reused_slot() {
    let tmp = tempfile::tempdir().unwrap();
    let user_dir = tmp.path().join("user");
    let part_path = tmp.path().join("parts").join("rechoose.part");

    // Piece 0 (100 bytes): A = 40 bytes, B = 60 bytes.
    // Piece 1 (100 bytes): C = 100 bytes.
    let mut payload = Vec::with_capacity(200);
    payload.extend((0..40u8).map(|i| i.wrapping_add(10)));
    payload.extend((0..60u8).map(|i| i.wrapping_add(100)));
    payload.extend(std::iter::repeat_n(0xEEu8, 100));

    let info = make_v1_info(
        "rechoose",
        100,
        vec![("a.bin", 40), ("b.bin", 60), ("c.bin", 100)],
        &payload,
    );
    let pf = Arc::new(PartFile::new(part_path.clone(), 100, 2));

    // Pre-pollute slot 0 with another piece (piece 1 = 0xEE) and free it so
    // piece 0 reuses slot 0 containing stale 0xEE bytes in B's range!
    pf.write_piece_range(1, 0, &vec![0xEEu8; 100], None)
        .await
        .unwrap();
    pf.free_piece(1, None).await.unwrap();

    let mut layout = MultiFileLayout::from_info_dict(&info, &user_dir)
        .unwrap()
        .with_part_file(Arc::clone(&pf));
    layout.set_selected_files(&[false, true, false]);
    layout.create_directories().unwrap();

    // Write piece 0: A (0..40) goes to slot 0, B (40..100) goes to b.bin.
    write_piece_to_multi_files_coalesced(
        &layout,
        0,
        &Bytes::copy_from_slice(&payload[0..100]),
        100,
    )
    .await
    .unwrap();
    let expected_b = payload[40..100].to_vec();
    assert_eq!(std::fs::read(user_dir.join("b.bin")).unwrap(), expected_b);
    // Unwritten range (40..100) in slot 0 must read as None, NOT stale 0xEE!
    assert!(!pf.has_piece_range(0, 40, 60).await);
    assert!(
        pf.read_piece_range(0, 40, 60, None)
            .await
            .unwrap()
            .is_none()
    );

    // Unchoose B, then choose B again: copy_file_from_part_file must NOT
    // overwrite B's good bytes on disk with zeros or stale 0xEE bytes!
    layout.deselect_file(1).unwrap();
    let copied = layout
        .select_file_at(1, user_dir.join("b.bin"), None)
        .await
        .unwrap();
    assert!(!copied);
    assert_eq!(std::fs::read(user_dir.join("b.bin")).unwrap(), expected_b);

    // Sharing piece 0 still returns exact bytes (A from part file, B from disk).
    let read_back = read_piece_range_from_files(&layout, 0, 0, 100)
        .await
        .unwrap();
    assert_eq!(read_back, payload[0..100]);
}

#[tokio::test]
async fn unchosen_file_on_disk_survives_restart_with_zero_refetched_pieces() {
    let tmp = tempfile::tempdir().unwrap();
    let user_dir = tmp.path().join("user");
    let part_path = tmp.path().join("parts").join("restart_keep.part");

    let mut payload = Vec::with_capacity(200);
    payload.extend(std::iter::repeat_n(b'A', 40));
    payload.extend(std::iter::repeat_n(b'B', 160));

    let info = make_v1_info("keep", 100, vec![("a.bin", 40), ("b.bin", 160)], &payload);
    let pf = Arc::new(PartFile::new(part_path.clone(), 100, 2));
    let mut layout = MultiFileLayout::from_info_dict(&info, &user_dir)
        .unwrap()
        .with_part_file(Arc::clone(&pf));
    layout.set_selected_files(&[false, true]);
    layout.create_directories().unwrap();

    write_piece_to_multi_files_coalesced(
        &layout,
        0,
        &Bytes::copy_from_slice(&payload[0..100]),
        100,
    )
    .await
    .unwrap();
    write_piece_to_multi_files_coalesced(
        &layout,
        1,
        &Bytes::copy_from_slice(&payload[100..200]),
        100,
    )
    .await
    .unwrap();

    // Unchoose B (its bytes stay on disk) and restart.
    let pf2 = Arc::new(PartFile::new(part_path, 100, 2));
    let mut layout2 = MultiFileLayout::from_info_dict(&info, &user_dir)
        .unwrap()
        .with_part_file(pf2);
    layout2.set_selected_files(&[false, false]);

    // Both pieces remain available (A from part file, B from disk): 0 pieces need re-fetch.
    let mut refetched = 0usize;
    for p in 0..2u32 {
        if !layout2.piece_bytes_available(p).await {
            refetched += 1;
        }
        let data = read_piece_range_from_files(&layout2, p, 0, 100)
            .await
            .unwrap();
        assert_eq!(data, payload[(p as usize) * 100..(p as usize + 1) * 100]);
    }
    assert_eq!(refetched, 0);
}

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
    let (copied, failed) = layout.import_selected_files_from_part_file(None).await;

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
    let (copied, failed) = layout.import_selected_files_from_part_file(None).await;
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
async fn v2_only_integrity_check_verifies_existing_files_without_refetch() {
    use crate::checksum::check_integrity::man::tasks::{
        CheckIntegrityTask, MultiFileChunkValidator,
    };
    use crate::checksum::message_digest::HashType;
    use aria2_protocol::bittorrent::torrent::merkle::file_root;

    let tmp = tempfile::tempdir().unwrap();
    let user_dir = tmp.path().join("user");
    let part_path = tmp.path().join("parts").join("v2ci.part");
    std::fs::create_dir_all(&user_dir).unwrap();

    // 64 KiB pieces with small (< 1 piece) files so file_root != piece_root (#763).
    let piece_len = 64 * 1024u32;
    let a_data = vec![0x11u8; 5000];
    let b_data = vec![0x22u8; 7000];
    std::fs::write(user_dir.join("a.bin"), &a_data).unwrap();
    std::fs::write(user_dir.join("b.bin"), &b_data).unwrap();

    let info = InfoDict {
        name: "v2ci".to_string(),
        piece_length: piece_len,
        pieces: Vec::new(),
        length: None,
        files: None,
        private: None,
        meta_version: Some(2),
        v2_files: Some(vec![
            ParserFileInfo {
                length: a_data.len() as u64,
                path: vec!["a.bin".to_string()],
                md5sum: None,
            },
            ParserFileInfo {
                length: b_data.len() as u64,
                path: vec!["b.bin".to_string()],
                md5sum: None,
            },
        ]),
    };

    let pf = Arc::new(PartFile::new(part_path, piece_len, 2));
    let layout = MultiFileLayout::from_info_dict(&info, &user_dir)
        .unwrap()
        .with_part_file(pf);

    let expected_hex = vec![
        hex::encode(file_root(&a_data)),
        hex::encode(file_root(&b_data)),
    ];
    let mut validator =
        MultiFileChunkValidator::with_layout(layout, expected_hex, HashType::Sha256, true).unwrap();
    while !validator.is_finished() {
        validator.validate_chunk().await.unwrap();
    }
    assert!(validator.passed());
    assert_eq!(validator.verified_piece_indices(), vec![0, 1]);
    assert!(validator.failed_piece_indices().is_empty());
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
