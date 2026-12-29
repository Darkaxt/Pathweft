use super::files::build_file_infos;
use super::*;
use std::path::PathBuf;

#[test]
fn bitfield_hex_encoding_preserves_lowercase_wire_format() {
    assert_eq!(encode_bitfield_hex(&[]), "");
    assert_eq!(encode_bitfield_hex(&[0x00, 0x0f, 0xa5, 0xff]), "000fa5ff");
}

#[cfg(feature = "bittorrent")]
#[test]
fn pending_magnet_status_and_get_files_use_the_resolved_output_path() {
    let command =
        aria2_core::engine::bittorrent::magnet::download_command::MagnetDownloadCommand::new(
            aria2_core::request::request_group::GroupId::new(42),
            "magnet:?xt=urn:btih:abc123def45678901234567890abcdef12345678&dn=example.bin",
            &aria2_core::request::request_group::DownloadOptions::default(),
            Some("downloads"),
        )
        .expect("valid magnet link");
    let group = command.group();
    let expected_path = PathBuf::from("downloads").join("example.bin");
    let expected_path = expected_path.to_string_lossy().into_owned();

    let status = CoreRpcBackend::status_from_group(&group, &group.gid().to_hex_string());
    let status_json = serde_json::to_value(status).expect("status serializes");
    assert_eq!(status_json["files"][0]["path"], expected_path);
    assert_eq!(
        build_file_infos(&group, 0)[0].path,
        expected_path,
        "aria2.getFiles shares the active-task file projection"
    );
}

#[test]
fn pathweft_files_summary_for_36_downloads_of_14000_files_is_compact_and_fast() {
    use aria2_core::download::download_context::DownloadContext;
    use aria2_core::download::file_entry::FileEntry;
    use aria2_core::request::request_group::{DownloadOptions, GroupId, RequestGroup};
    use std::sync::Arc;
    use std::time::Instant;

    const NUM_GROUPS: usize = 36;
    const NUM_FILES: usize = 14_000;

    let mut groups = Vec::with_capacity(NUM_GROUPS);
    for g in 0..NUM_GROUPS {
        let group = RequestGroup::new(
            GroupId::new(1000 + g as u64),
            vec![format!("magnet:?xt=urn:btih:{g:040x}")],
            DownloadOptions {
                dir: Some("D:/Downloads".to_string()),
                ..Default::default()
            },
        );
        let mut ctx = DownloadContext::default();
        let mut entries = Vec::with_capacity(NUM_FILES);
        for f in 0..NUM_FILES {
            let mut fe = FileEntry::new(
                format!("D:/Downloads/Torrent/dir/file_{f:05}.bin"),
                1024,
                (f as u64) * 1024,
                vec![],
            );
            fe.set_requested(f == g);
            entries.push(fe);
        }
        ctx.set_file_entries(entries);
        group.set_download_context(Arc::new(ctx));
        groups.push(group);
    }

    let list_keys: Vec<String> = [
        "gid", "status", "totalLength", "completedLength", "dir", "pathweftFiles",
    ]
    .into_iter()
    .map(String::from)
    .collect();
    let summary_mode = StatusFileMode::from_keys(&list_keys);
    assert!(!summary_mode.include_files);
    assert!(summary_mode.include_summary);

    let t0 = Instant::now();
    let statuses: Vec<StatusInfo> = groups
        .iter()
        .map(|g| CoreRpcBackend::status_from_group_mode(g, &g.gid().to_hex_string(), summary_mode))
        .collect();
    let json = serde_json::to_vec(&statuses).unwrap();
    let elapsed = t0.elapsed();

    assert!(
        json.len() < 200 * 1024,
        "36-download summary list must be under 200 KB, got {} B",
        json.len()
    );
    assert!(
        elapsed.as_millis() < 200,
        "36-download summary list must be under 200 ms, got {elapsed:?}"
    );
    assert!(statuses[0].files.is_none());
    let summary = statuses[0].pathweft_files.as_ref().unwrap();
    assert_eq!(summary.count, NUM_FILES);
    assert_eq!(summary.selected_count, 1);
    assert_eq!(
        summary.first.as_ref().unwrap().path,
        "D:/Downloads/Torrent/dir/file_00000.bin"
    );
    assert_eq!(summary.selected.as_ref().unwrap().len(), 1);

    // 300 selected files: all 300 are returned in `selected` (no cut).
    let mut ctx_300 = DownloadContext::default();
    ctx_300.set_file_entries(
        (0..300)
            .map(|f| {
                let mut fe = FileEntry::new(
                    format!("D:/Downloads/Set/f{f:03}.bin"),
                    512,
                    (f as u64) * 512,
                    vec![],
                );
                fe.set_requested(true);
                fe
            })
            .collect(),
    );
    let g_300 = RequestGroup::new(
        GroupId::new(2000),
        vec!["magnet:?xt=urn:btih:0000000000000000000000000000000000002000".to_string()],
        DownloadOptions::default(),
    );
    g_300.set_download_context(Arc::new(ctx_300));
    let st_300 = CoreRpcBackend::status_from_group_mode(&g_300, "00000000000007d0", summary_mode);
    let sel = st_300.pathweft_files.as_ref().unwrap().selected.as_ref().unwrap();
    assert_eq!(sel.len(), 300);
    assert_eq!(sel[0].index, 1);
    assert_eq!(sel[299].path, "D:/Downloads/Set/f299.bin");

    // While waiting for file choice, `selected` is omitted, `first` is present, and `count` is 2.
    #[cfg(feature = "bittorrent")]
    {
        let g_choose = RequestGroup::new(
            GroupId::new(2001),
            vec!["magnet:?xt=urn:btih:0000000000000000000000000000000000002001".to_string()],
            DownloadOptions {
                pause_metadata: Some(true),
                ..Default::default()
            },
        );
        g_choose.set_bt_metadata_data(vec![1, 2, 3]);
        g_choose.pause().unwrap();
        let mut ctx_choose = DownloadContext::default();
        ctx_choose.set_file_entries(vec![
            FileEntry::new("D:/Downloads/Wait/a.bin".into(), 100, 0, vec![]),
            FileEntry::new("D:/Downloads/Wait/b.bin".into(), 200, 100, vec![]),
        ]);
        g_choose.set_download_context(Arc::new(ctx_choose));
        assert!(g_choose.waits_for_choice());
        let st_choose =
            CoreRpcBackend::status_from_group_mode(&g_choose, "00000000000007d1", summary_mode);
        let choose_sum = st_choose.pathweft_files.as_ref().unwrap();
        assert!(choose_sum.selected.is_none());
        assert!(choose_sum.first.is_some());
        assert_eq!(choose_sum.count, 2);
    }

    // Without keys, pathweftFiles must not be populated and full files are returned.
    let full = CoreRpcBackend::status_from_group(&groups[0], &groups[0].gid().to_hex_string());
    assert!(full.pathweft_files.is_none());
    assert_eq!(full.files.as_ref().unwrap().len(), NUM_FILES);

    eprintln!(
        "issue-732-list-bench: summary_json={}B elapsed={elapsed:?}",
        json.len()
    );
}
