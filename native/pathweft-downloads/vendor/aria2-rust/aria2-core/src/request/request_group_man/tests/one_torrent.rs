//! Tests for one-download-per-torrent, info-hash dedup, live selection, and per-file pause/priority.

#[cfg(feature = "bittorrent")]
mod bittorrent_one_torrent_tests {
    use super::super::*;
    use crate::download::DownloadContext;
    use crate::download::file_entry::FileEntry;
    use crate::engine::bittorrent::piece::PiecePicker;
    use crate::engine::bittorrent::piece::selector::{
        allowed_piece_indices_with_pause, piece_priorities_from_files,
    };
    use crate::request::request_group::file_selection::{
        FilePriority, parse_file_priorities, parse_index_list,
    };
    use crate::request::request_group_man::info_hash_index::{
        IncomingTorrentJoin, InfoHashKey, info_hashes_from_meta, trackers_and_web_seeds_from_meta,
    };
    use crate::session::session_entry::SessionEntry;
    use std::collections::HashMap;
    use std::sync::{Arc, Barrier};
    use std::time::Instant;

    fn make_multi_file_torrent(
        name: &str,
        files: &[(&str, usize)],
        private: bool,
        tracker: &str,
    ) -> Vec<u8> {
        let piece_len: usize = 16384;
        let total: usize = files.iter().map(|(_, len)| *len).sum();
        let num_pieces = total.div_ceil(piece_len).max(1);
        let pieces = vec![0xABu8; num_pieces * 20];

        let mut info = Vec::new();
        info.extend_from_slice(b"d5:filesl");
        for (fname, len) in files {
            info.extend_from_slice(
                format!("d6:lengthi{len}e4:pathl{}:{fname}ee", fname.len()).as_bytes(),
            );
        }
        info.extend_from_slice(b"e");
        info.extend_from_slice(format!("4:name{}:{name}", name.len()).as_bytes());
        info.extend_from_slice(format!("12:piece lengthi{piece_len}e").as_bytes());
        info.extend_from_slice(format!("6:pieces{}:", pieces.len()).as_bytes());
        info.extend_from_slice(&pieces);
        if private {
            info.extend_from_slice(b"7:privatei1e");
        }
        info.push(b'e');

        let mut root = Vec::new();
        root.extend_from_slice(format!("d8:announce{}:{tracker}4:info", tracker.len()).as_bytes());
        root.extend_from_slice(&info);
        root.push(b'e');
        root
    }

    #[test]
    fn concurrent_magnet_and_magnet_give_one_download() {
        let man = Arc::new(RequestGroupMan::new());
        let barrier = Arc::new(Barrier::new(2));
        let hash = [0x11u8; 20];

        let handles: Vec<_> = (0..2)
            .map(|i| {
                let man = Arc::clone(&man);
                let barrier = Arc::clone(&barrier);
                thread::spawn(move || {
                    let gid = man.next_available_gid();
                    let incoming = IncomingTorrentJoin {
                        info_hashes: vec![InfoHashKey::V1(hash)],
                        trackers: vec![format!("http://tracker-{i}.example/announce")],
                        select_file: Some(format!("{}", i + 1)),
                        ..Default::default()
                    };
                    barrier.wait();
                    man.add_or_join_torrent_with_gid(
                        gid,
                        vec!["magnet:?xt=urn:btih:1111111111111111111111111111111111111111".into()],
                        DownloadOptions::default(),
                        incoming,
                    )
                    .unwrap()
                })
            })
            .collect();

        let outcomes: Vec<_> = handles.into_iter().map(|h| h.join().unwrap()).collect();
        assert_eq!(outcomes[0].gid, outcomes[1].gid);
        assert_eq!(outcomes.iter().filter(|o| o.joined).count(), 1);
        assert_eq!(man.count(), 1);
    }

    #[test]
    fn concurrent_magnet_and_torrent_give_one_download() {
        let man = Arc::new(RequestGroupMan::new());
        let barrier = Arc::new(Barrier::new(2));
        let data = make_multi_file_torrent(
            "pack",
            &[("a.bin", 10000), ("b.bin", 10000)],
            false,
            "http://t1.example/a",
        );
        let meta = aria2_protocol::bittorrent::torrent::parser::TorrentMeta::parse(&data).unwrap();
        let keys = info_hashes_from_meta(&meta);

        let m1 = Arc::clone(&man);
        let b1 = Arc::clone(&barrier);
        let k1 = keys.clone();
        let t1 = thread::spawn(move || {
            let gid = m1.next_available_gid();
            let incoming = IncomingTorrentJoin {
                info_hashes: k1,
                trackers: vec!["http://t-mag.example/a".into()],
                select_file: Some("1".into()),
                ..Default::default()
            };
            b1.wait();
            m1.add_or_join_torrent_with_gid(
                gid,
                vec!["magnet:?xt=urn:btih:00".into()],
                DownloadOptions::default(),
                incoming,
            )
            .unwrap()
        });

        let m2 = Arc::clone(&man);
        let b2 = Arc::clone(&barrier);
        let t2 = thread::spawn(move || {
            let gid = m2.next_available_gid();
            let (trackers, web_seeds) = trackers_and_web_seeds_from_meta(&meta);
            let incoming = IncomingTorrentJoin {
                info_hashes: keys,
                trackers,
                web_seeds,
                select_file: Some("2".into()),
                torrent_data: Some(data),
                ..Default::default()
            };
            b2.wait();
            m2.add_or_join_torrent_with_gid(
                gid,
                vec![format!("bt://{}", gid.to_hex_string())],
                DownloadOptions::default(),
                incoming,
            )
            .unwrap()
        });

        let o1 = t1.join().unwrap();
        let o2 = t2.join().unwrap();
        assert_eq!(o1.gid, o2.gid);
        assert_eq!(man.count(), 1);
    }

    #[test]
    fn hybrid_torrent_deduplicates_by_v1_and_v2_hashes() {
        let man = Arc::new(RequestGroupMan::new());
        let v1 = [0x22u8; 20];
        let v2 = [0x33u8; 32];

        let gid1 = man.next_available_gid();
        let o1 = man
            .add_or_join_torrent_with_gid(
                gid1,
                vec!["bt://1".into()],
                DownloadOptions::default(),
                IncomingTorrentJoin {
                    info_hashes: vec![InfoHashKey::V1(v1), InfoHashKey::V2(v2)],
                    select_file: Some("1".into()),
                    ..Default::default()
                },
            )
            .unwrap();
        assert!(!o1.joined);

        let gid2 = man.next_available_gid();
        let o2 = man
            .add_or_join_torrent_with_gid(
                gid2,
                vec!["magnet:?xt=urn:btmh:122033".into()],
                DownloadOptions::default(),
                IncomingTorrentJoin {
                    info_hashes: vec![InfoHashKey::V2(v2)],
                    select_file: Some("2".into()),
                    ..Default::default()
                },
            )
            .unwrap();
        assert!(o2.joined);
        assert_eq!(o2.gid, gid1);
        assert_eq!(man.count(), 1);
    }

    #[test]
    fn post_download_child_and_metalink_torrent_join_held_download() {
        let man = RequestGroupMan::new();
        let data = make_multi_file_torrent(
            "pack",
            &[("a.bin", 20000), ("b.bin", 20000)],
            false,
            "http://t1.example/a",
        );
        let meta = aria2_protocol::bittorrent::torrent::parser::TorrentMeta::parse(&data).unwrap();
        let keys = info_hashes_from_meta(&meta);

        let gid1 = man.next_available_gid();
        let mut opts1 = DownloadOptions::default();
        opts1.select_file = Some("1".into());
        man.add_or_join_torrent_with_gid(
            gid1,
            vec!["bt://1".into()],
            opts1,
            IncomingTorrentJoin {
                info_hashes: keys.clone(),
                select_file: Some("1".into()),
                torrent_data: Some(data.clone()),
                ..Default::default()
            },
        )
        .unwrap();

        // Simulate HTTP .torrent post-download child arriving with file 2 selected.
        let parent_gid = man.next_available_gid();
        let parent = Arc::new(std::sync::RwLock::new(RequestGroup::new(
            parent_gid,
            vec!["http://example.invalid/pack.torrent".into()],
            DownloadOptions::default(),
        )));
        man.add_group_arc(Arc::clone(&parent));
        let _ = man.fill_from_reserver();
        let child_gid = man.next_available_gid();
        let mut child_opts = DownloadOptions::default();
        child_opts.select_file = Some("2".into());
        let child = RequestGroup::new(child_gid, vec!["http://t2.example/a".into()], child_opts);
        child.set_bt_metadata_data(data.clone());
        let fallback_res = parent.recover().create_download_result();
        let followed = man.demote_and_handoff_children_atomic(
            parent_gid,
            &parent,
            vec![Arc::new(std::sync::RwLock::new(child))],
            true,
            fallback_res,
        );
        assert_eq!(
            followed,
            vec![gid1],
            "followedBy must name the held download"
        );
        let stopped_parent = man
            .find_stopped_result(&parent_gid.to_hex_string())
            .unwrap();
        assert_eq!(stopped_parent.followed_by, vec![gid1]);
        assert_eq!(man.count(), 1);

        // Simulate Metalink resolved torrent payload joining the same held download.
        let payload_gid = man.next_available_gid();
        let payload = RequestGroup::new(
            payload_gid,
            vec!["http://t3.example/a".into()],
            DownloadOptions::default(),
        );
        payload.set_bt_metadata_data(data);
        let payload = Arc::new(std::sync::RwLock::new(payload));
        man.add_group_arc(Arc::clone(&payload));
        assert_eq!(
            man.try_join_resolved_metalink_torrent(payload_gid),
            Some(gid1)
        );
        let stopped_payload = man
            .find_stopped_result(&payload_gid.to_hex_string())
            .unwrap();
        assert_eq!(stopped_payload.followed_by, vec![gid1]);
        assert_eq!(man.count(), 1);
    }

    #[test]
    fn magnet_join_carries_second_choice_and_trackers_to_child_atomically() {
        let man = Arc::new(RequestGroupMan::new());
        let data = make_multi_file_torrent(
            "pack",
            &[("a.bin", 16384), ("b.bin", 16384)],
            false,
            "http://t1.example/a",
        );
        let meta = aria2_protocol::bittorrent::torrent::parser::TorrentMeta::parse(&data).unwrap();
        let keys = info_hashes_from_meta(&meta);

        let parent_gid = man.next_available_gid();
        let mut opts1 = DownloadOptions::default();
        opts1.select_file = Some("1".into());
        man.add_or_join_torrent_with_gid(
            parent_gid,
            vec![format!("magnet:?xt=urn:btih:{}", meta.info_hash.as_hex())],
            opts1,
            IncomingTorrentJoin {
                info_hashes: keys.clone(),
                select_file: Some("1".into()),
                ..Default::default()
            },
        )
        .unwrap();

        // Second magnet joins with file 2 and an extra tracker before handoff.
        let gid2 = man.next_available_gid();
        let o2 = man
            .add_or_join_torrent_with_gid(
                gid2,
                vec![format!("magnet:?xt=urn:btih:{}", meta.info_hash.as_hex())],
                DownloadOptions::default(),
                IncomingTorrentJoin {
                    info_hashes: keys.clone(),
                    trackers: vec!["http://t-extra.example/announce".into()],
                    select_file: Some("2".into()),
                    ..Default::default()
                },
            )
            .unwrap();
        assert!(o2.joined);
        assert_eq!(o2.gid, parent_gid);

        // Promote parent so it's in active, then race handoff against a concurrent add!
        let _ = man.fill_from_reserver();
        let parent = man.find_group(parent_gid).unwrap();
        let child_gid = man.next_available_gid();
        let child = RequestGroup::new(
            child_gid,
            vec!["bt://child".into()],
            DownloadOptions::default(),
        );
        child.set_bt_metadata_data(data);
        let child = Arc::new(std::sync::RwLock::new(child));

        let barrier = Arc::new(Barrier::new(2));
        let man_racer = Arc::clone(&man);
        let b_racer = Arc::clone(&barrier);
        let k_racer = keys.clone();
        let racer = thread::spawn(move || {
            let gid_r = man_racer.next_available_gid();
            b_racer.wait();
            man_racer
                .add_or_join_torrent_with_gid(
                    gid_r,
                    vec!["magnet:?xt=urn:btih:racer".into()],
                    DownloadOptions::default(),
                    IncomingTorrentJoin {
                        info_hashes: k_racer,
                        select_file: Some("1,2".into()),
                        ..Default::default()
                    },
                )
                .unwrap()
        });

        let fallback = parent.recover().create_download_result();
        barrier.wait();
        let followed = man.demote_and_handoff_children_atomic(
            parent_gid,
            &parent,
            vec![Arc::clone(&child)],
            true,
            fallback,
        );
        let racer_outcome = racer.join().unwrap();

        assert_eq!(followed, vec![child_gid]);
        assert!(
            racer_outcome.joined,
            "concurrent add during handoff must join, never duplicate"
        );
        assert_eq!(man.count(), 1);
        assert_eq!(
            child.recover().options().select_file.as_deref(),
            Some("1-2")
        );
        assert!(
            child
                .recover()
                .bt_extra_trackers()
                .iter()
                .any(|t| t == "http://t-extra.example/announce")
        );
        let stopped_parent = man
            .find_stopped_result(&parent_gid.to_hex_string())
            .unwrap();
        assert_eq!(stopped_parent.followed_by, vec![child_gid]);
    }

    #[test]
    fn restored_duplicate_removal_promotes_second_duplicate_in_index() {
        let man = RequestGroupMan::new();
        let data =
            make_multi_file_torrent("dup", &[("a.bin", 16384)], false, "http://t1.example/a");
        let meta = aria2_protocol::bittorrent::torrent::parser::TorrentMeta::parse(&data).unwrap();
        let keys = info_hashes_from_meta(&meta);

        let gid1 = man.next_available_gid();
        let g1 = RequestGroup::new(gid1, vec!["bt://1".into()], DownloadOptions::default());
        g1.set_bt_metadata_data(data.clone());
        man.add_restored_group(Arc::new(std::sync::RwLock::new(g1)))
            .unwrap();

        let gid2 = man.next_available_gid();
        let g2 = RequestGroup::new(gid2, vec!["bt://2".into()], DownloadOptions::default());
        g2.set_bt_metadata_data(data);
        man.add_restored_group(Arc::new(std::sync::RwLock::new(g2)))
            .unwrap();

        // Index names the first restored duplicate.
        assert_eq!(man.find_group_by_info_hash(&keys), Some(gid1));
        // Removing the first promotes the second into the index!
        man.remove_group(gid1).unwrap();
        assert_eq!(man.find_group_by_info_hash(&keys), Some(gid2));
    }

    #[test]
    fn removing_rows_does_not_parse_torrent_descriptions() {
        use crate::request::request_group_man::info_hash_index::bt_metadata_parse_count;

        let man = RequestGroupMan::new();
        let mut gids = Vec::new();
        for i in 0..10usize {
            let data = make_multi_file_torrent(
                &format!("t{i}"),
                &[("a.bin", 16384)],
                false,
                "http://t1.example/a",
            );
            let gid = man.next_available_gid();
            let g = RequestGroup::new(gid, vec![format!("bt://{i}")], DownloadOptions::default());
            g.set_bt_metadata_data(data);
            man.add_restored_group(Arc::new(std::sync::RwLock::new(g)))
                .unwrap();
            gids.push(gid);
        }

        // Removing every row synchronously on this thread (each scanning remaining groups in
        // unregister_info_hashes_unlocked) must read cached keys only and perform zero parses.
        let before = bt_metadata_parse_count();
        for gid in gids {
            man.remove_group(gid).unwrap();
        }
        let after = bt_metadata_parse_count();
        assert_eq!(
            after - before,
            0,
            "removing rows must not re-parse any torrent description"
        );
    }

    #[test]
    fn v2_only_and_hybrid_torrents_keep_consistent_info_hash_and_real_keys_across_set_bt_metadata()
    {
        use sha2::{Digest, Sha256};

        let piece_len = 16384usize;
        let payload = vec![0x42u8; piece_len];
        let pieces_root: [u8; 32] = Sha256::digest(&payload).into();
        let mut file_tree = Vec::new();
        file_tree.extend_from_slice(b"d5:a.bind0:d6:lengthi16384e11:pieces root32:");
        file_tree.extend_from_slice(&pieces_root);
        file_tree.extend_from_slice(b"eee");

        // 1. v2-only torrent (meta version = 2, no v1 `pieces` field).
        let mut v2_info = Vec::new();
        v2_info.extend_from_slice(b"d9:file tree");
        v2_info.extend_from_slice(&file_tree);
        v2_info.extend_from_slice(b"12:meta versioni2e4:name6:v2only12:piece lengthi16384ee");
        let mut v2_torrent = Vec::new();
        v2_torrent.extend_from_slice(b"d8:announce0:4:info");
        v2_torrent.extend_from_slice(&v2_info);
        v2_torrent.push(b'e');

        let v2_meta =
            aria2_protocol::bittorrent::torrent::parser::TorrentMeta::parse(&v2_torrent).unwrap();
        let v2_hash = v2_meta.info_hash_v2.expect("v2 torrent must have v2 hash");
        let v2_expected_status = v2_meta.info_hash.as_hex().to_ascii_lowercase();

        let g_v2 = RequestGroup::new(
            GroupId::new(100),
            vec!["bt://v2".into()],
            DownloadOptions::default(),
        );
        g_v2.set_bt_metadata_data(v2_torrent);
        assert_eq!(
            g_v2.get_bt_info_hash_hex().as_deref(),
            Some(v2_expected_status.as_str())
        );
        assert_eq!(g_v2.bt_info_hash_keys(), vec![InfoHashKey::V2(v2_hash)]);

        // Running download calls set_bt_metadata with meta.info_hash.as_hex():
        // status infoHash must stay identical and no false V1 key may be added.
        g_v2.set_bt_metadata(1, piece_len as u32, v2_meta.info_hash.as_hex());
        assert_eq!(
            g_v2.get_bt_info_hash_hex().as_deref(),
            Some(v2_expected_status.as_str())
        );
        assert_eq!(g_v2.bt_info_hash_keys(), vec![InfoHashKey::V2(v2_hash)]);

        // 2. Hybrid torrent (meta version = 2 AND v1 `pieces` + `files`).
        let mut hybrid_info = Vec::new();
        hybrid_info.extend_from_slice(b"d9:file tree");
        hybrid_info.extend_from_slice(&file_tree);
        hybrid_info.extend_from_slice(b"5:filesld6:lengthi16384e4:pathl5:a.bineee");
        hybrid_info.extend_from_slice(
            b"12:meta versioni2e4:name6:hybrid12:piece lengthi16384e6:pieces20:",
        );
        hybrid_info.extend_from_slice(&[0x11u8; 20]);
        hybrid_info.push(b'e');
        let mut hybrid_torrent = Vec::new();
        hybrid_torrent.extend_from_slice(b"d8:announce0:4:info");
        hybrid_torrent.extend_from_slice(&hybrid_info);
        hybrid_torrent.push(b'e');

        let hyb_meta =
            aria2_protocol::bittorrent::torrent::parser::TorrentMeta::parse(&hybrid_torrent)
                .unwrap();
        let hyb_v1 = hyb_meta.info_hash.bytes;
        let hyb_v2 = hyb_meta
            .info_hash_v2
            .expect("hybrid torrent must have v2 hash");
        let hyb_expected_status = hyb_meta.info_hash.as_hex().to_ascii_lowercase();

        let g_hyb = RequestGroup::new(
            GroupId::new(101),
            vec!["bt://hybrid".into()],
            DownloadOptions::default(),
        );
        g_hyb.set_bt_metadata_data(hybrid_torrent);
        assert_eq!(
            g_hyb.get_bt_info_hash_hex().as_deref(),
            Some(hyb_expected_status.as_str())
        );
        assert_eq!(
            g_hyb.bt_info_hash_keys(),
            vec![InfoHashKey::V1(hyb_v1), InfoHashKey::V2(hyb_v2)]
        );

        g_hyb.set_bt_metadata(1, piece_len as u32, hyb_meta.info_hash.as_hex());
        assert_eq!(
            g_hyb.get_bt_info_hash_hex().as_deref(),
            Some(hyb_expected_status.as_str())
        );
        assert_eq!(
            g_hyb.bt_info_hash_keys(),
            vec![InfoHashKey::V1(hyb_v1), InfoHashKey::V2(hyb_v2)]
        );
    }

    #[test]
    fn fill_from_reserver_defers_duplicate_v2_and_hybrid_torrents_using_shared_keys() {
        let man = RequestGroupMan::new();
        man.set_max_concurrent(4);

        let v1 = [0x55u8; 20];
        let v2 = [0x66u8; 32];

        // Restored hybrid torrent (v1 + v2) and a second restored download sharing only its v2 hash.
        let gid1 = man.next_available_gid();
        let g1 = RequestGroup::new(
            gid1,
            vec!["bt://hybrid-1".into()],
            DownloadOptions::default(),
        );
        g1.merge_bt_info_hash_keys(&[InfoHashKey::V1(v1), InfoHashKey::V2(v2)]);
        assert_eq!(g1.known_info_hash_hex(), Some(InfoHashKey::V1(v1).to_hex()));
        man.add_restored_group(Arc::new(std::sync::RwLock::new(g1)))
            .unwrap();

        let gid2 = man.next_available_gid();
        let g2 = RequestGroup::new(
            gid2,
            vec!["bt://v2-only-2".into()],
            DownloadOptions::default(),
        );
        g2.merge_bt_info_hash_keys(&[InfoHashKey::V2(v2)]);
        assert_eq!(g2.known_info_hash_hex(), Some(InfoHashKey::V2(v2).to_hex()));
        man.add_restored_group(Arc::new(std::sync::RwLock::new(g2)))
            .unwrap();

        // First promotion starts gid1 and defers gid2 because both share v2!
        let promoted = man.fill_from_reserver();
        assert_eq!(promoted.len(), 1);
        assert_eq!(promoted[0].recover().gid(), gid1);
        assert_eq!(man.get_waiting_groups().len(), 1);

        // Once gid1 leaves active, gid2 is promoted cleanly.
        man.remove_group_by_id(gid1);
        let promoted2 = man.fill_from_reserver();
        assert_eq!(promoted2.len(), 1);
        assert_eq!(promoted2[0].recover().gid(), gid2);
    }

    #[test]
    fn private_torrent_does_not_mix_trackers() {
        let man = RequestGroupMan::new();
        let data =
            make_multi_file_torrent("priv", &[("a.bin", 16384)], true, "http://priv1.example/a");
        let meta = aria2_protocol::bittorrent::torrent::parser::TorrentMeta::parse(&data).unwrap();
        let keys = info_hashes_from_meta(&meta);

        let gid1 = man.next_available_gid();
        man.add_or_join_torrent_with_gid(
            gid1,
            vec!["http://priv1.example/a".into()],
            DownloadOptions::default(),
            IncomingTorrentJoin {
                info_hashes: keys.clone(),
                trackers: vec!["http://priv1.example/a".into()],
                is_private: true,
                torrent_data: Some(data),
                ..Default::default()
            },
        )
        .unwrap();

        let gid2 = man.next_available_gid();
        let o2 = man
            .add_or_join_torrent_with_gid(
                gid2,
                vec!["http://priv2.example/a".into()],
                DownloadOptions::default(),
                IncomingTorrentJoin {
                    info_hashes: keys,
                    trackers: vec!["http://priv2.example/a".into()],
                    is_private: true,
                    ..Default::default()
                },
            )
            .unwrap();
        assert!(o2.joined);
        let existing = man.find_group(gid1).unwrap();
        let uris = existing.recover().uris().to_vec();
        assert!(!uris.iter().any(|u| u.contains("priv2.example")));
    }

    #[test]
    fn removed_torrent_can_be_added_again_as_new_download() {
        let man = RequestGroupMan::new();
        let hash = [0x44u8; 20];

        let gid1 = man.next_available_gid();
        man.add_or_join_torrent_with_gid(
            gid1,
            vec!["bt://1".into()],
            DownloadOptions::default(),
            IncomingTorrentJoin {
                info_hashes: vec![InfoHashKey::V1(hash)],
                ..Default::default()
            },
        )
        .unwrap();

        man.remove_group(gid1).unwrap();
        assert_eq!(man.count(), 0);

        let gid2 = man.next_available_gid();
        let o2 = man
            .add_or_join_torrent_with_gid(
                gid2,
                vec!["bt://2".into()],
                DownloadOptions::default(),
                IncomingTorrentJoin {
                    info_hashes: vec![InfoHashKey::V1(hash)],
                    ..Default::default()
                },
            )
            .unwrap();
        assert!(!o2.joined);
        assert_eq!(o2.gid, gid2);
        assert_ne!(gid1, gid2);
    }

    #[test]
    fn live_widen_and_narrow_do_not_restart_and_keep_completed_pieces() {
        let man = RequestGroupMan::new();
        let gid = man.next_available_gid();
        let mut opts = DownloadOptions::default();
        opts.select_file = Some("1".into());
        man.add_group_with_gid(gid, vec!["bt://1".into()], opts)
            .unwrap();

        let group = man.find_group(gid).unwrap();
        let mut ctx = DownloadContext::new(16384, 32768, String::new());
        let mut f2 = FileEntry::new("b.bin".into(), 16384, 16384, vec![]);
        f2.set_requested(false);
        ctx.set_file_entries(vec![FileEntry::new("a.bin".into(), 16384, 0, vec![]), f2]);
        {
            let mut g = group.recover_mut();
            g.set_download_context(Arc::new(ctx));
            g.set_bt_metadata(2, 16384, "aa".repeat(20));
            g.start().unwrap();
        }

        let gen_before = group.recover().bt_selection_generation();
        let mut changes = HashMap::new();
        changes.insert("select-file".into(), serde_json::json!("1,2"));
        man.change_group_options(&gid.to_hex_string(), changes)
            .unwrap();

        assert!(
            group.recover().status().is_running(),
            "widening must not pause or restart"
        );
        assert!(!group.recover().is_restart_requested());
        assert!(group.recover().bt_selection_generation() > gen_before);

        // PiecePicker preserves completed piece 0 when widened and narrows piece 1 when unselected.
        let mut picker = PiecePicker::new(2);
        picker.set_allowed_pieces(&[0]);
        picker.mark_completed(0);
        picker.set_allowed_pieces(&[0, 1]);
        assert!(picker.is_completed(0), "piece 0 must not be fetched twice");
        assert!(picker.is_allowed(1));

        picker.mark_in_progress(1, true);
        picker.set_allowed_pieces(&[0]);
        assert!(
            !picker.is_allowed(1),
            "narrowed piece 1 is no longer allowed"
        );
    }

    #[test]
    fn per_file_pause_and_priority_survive_session_roundtrip_and_share_boundary_piece() {
        let mut opts = DownloadOptions::default();
        opts.select_file = Some("1,2".into());
        opts.pathweft_file_pause = Some("1".into());
        opts.pathweft_file_priority = Some("2=high".into());

        let entry = SessionEntry::new(1, vec!["bt://1".into()]).with_options(
            crate::session::session_entry::download_options_to_map(&opts),
        );
        assert_eq!(
            entry.options.get("pathweft-file-pause").map(String::as_str),
            Some("1")
        );
        assert_eq!(
            entry
                .options
                .get("pathweft-file-priority")
                .map(String::as_str),
            Some("2=high")
        );

        let restored = DownloadOptions::from_option_strings(&entry.options);
        let paused = parse_index_list(restored.pathweft_file_pause.as_deref().unwrap()).unwrap();
        let prios =
            parse_file_priorities(restored.pathweft_file_priority.as_deref().unwrap()).unwrap();
        assert!(paused.contains(&1));
        assert_eq!(prios.get(&2), Some(&FilePriority::High));

        // File 1: bytes 0..24576 (pieces 0, 1); File 2: bytes 24576..49152 (pieces 1, 2).
        // Piece 1 is shared; pausing file 1 drops piece 0 but keeps shared piece 1 and piece 2.
        let mut ctx = DownloadContext::new(16384, 49152, String::new());
        ctx.set_file_entries(vec![
            FileEntry::new("f1.bin".into(), 24576, 0, vec![]),
            FileEntry::new("f2.bin".into(), 24576, 24576, vec![]),
        ]);
        let allowed = allowed_piece_indices_with_pause(&ctx, 16384, 3, &paused).unwrap();
        assert_eq!(allowed, vec![1, 2]);
        let piece_prios = piece_priorities_from_files(&ctx, 16384, 3, &paused, &prios);
        assert_eq!(piece_prios, vec![0, 2, 2]);
    }

    #[test]
    fn large_14000_file_torrent_add_and_selection_change_are_fast() {
        let man = RequestGroupMan::new();
        let gid = man.next_available_gid();
        let mut ctx = DownloadContext::new(16384, 14_000 * 4096, String::new());
        let mut entries = Vec::new();
        let mut offset = 0u64;
        for i in 0..14_000usize {
            let mut f = FileEntry::new(format!("dir/file_{i}.bin"), 4096, offset, vec![]);
            f.set_requested(i < 500);
            entries.push(f);
            offset += 4096;
        }
        ctx.set_file_entries(entries);
        let mut opts = DownloadOptions::default();
        opts.select_file = Some("1-500".into());

        let t0 = Instant::now();
        man.add_or_join_torrent_with_gid(
            gid,
            vec!["bt://large".into()],
            opts,
            IncomingTorrentJoin {
                info_hashes: vec![InfoHashKey::V1([0x99u8; 20])],
                select_file: Some("1-500".into()),
                ..Default::default()
            },
        )
        .unwrap();
        let add_elapsed = t0.elapsed();

        let group = man.find_group(gid).unwrap();
        {
            let mut g = group.recover_mut();
            g.set_download_context(Arc::new(ctx));
            g.set_bt_metadata(3500, 16384, "99".repeat(20));
            g.start().unwrap();
        }

        let t1 = Instant::now();
        let mut changes = HashMap::new();
        changes.insert("select-file".into(), serde_json::json!("1-501"));
        man.change_group_options(&gid.to_hex_string(), changes)
            .unwrap();
        let change_elapsed = t1.elapsed();

        eprintln!(
            "14,000-file torrent (500 chosen): add={:?}, selection_change={:?}",
            add_elapsed, change_elapsed
        );
        assert!(add_elapsed.as_millis() < 2000, "add took {:?}", add_elapsed);
        assert!(
            change_elapsed.as_millis() < 2000,
            "selection change took {:?}",
            change_elapsed
        );
    }
}
