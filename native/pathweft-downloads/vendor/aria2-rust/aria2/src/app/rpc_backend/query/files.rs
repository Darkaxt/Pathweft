use std::collections::HashSet;
use std::path::PathBuf;

use aria2_core::request::request_group::{DownloadStatus, RequestGroup};
use aria2_core::segment::piece_storage::BitfieldMan;
use aria2_core::util::rwlock_ext::RwLockRecover;
use aria2_rpc::{
    BackendError, BackendResponse, BackendResult, FileInfo, PathweftFilesSummary,
    PathweftFirstFile, PathweftSelectedFile, ServerInfo, ServerInfoIndex, UriEntry, UriStatus,
};

use super::CoreRpcBackend;

impl CoreRpcBackend {
    pub(in crate::app::rpc_backend) fn get_uris(
        &self,
        gid: String,
    ) -> Result<BackendResult, BackendError> {
        let gid = self.parse_gid(&gid)?.to_hex_string();
        let group = self
            .group_man
            .group_by_hex(&gid)
            .ok_or_else(|| Self::execution(format!("No URI data is available for GID#{gid}")))?;
        let group = group.recover();
        // Match aria2_original's GetUrisRpcMethod: it delegates to
        // createUriEntry() for the first FileEntry only, rather than
        // flattening every file in a multi-file download.
        let entries = group
            .get_download_context()
            .and_then(|context| context.get_file_entries().first().map(build_uri_entries))
            .unwrap_or_else(|| group.uris().iter().cloned().map(UriEntry::new).collect());
        Ok(BackendResult::response(BackendResponse::Uris(entries)))
    }

    pub(in crate::app::rpc_backend) fn get_files(
        &self,
        gid: String,
    ) -> Result<BackendResult, BackendError> {
        let gid = self.parse_gid(&gid)?.to_hex_string();
        if let Some(group) = self.group_man.group_by_hex(&gid) {
            let group = group.recover();
            return Ok(BackendResult::response(BackendResponse::Files(
                build_file_infos(&group, group.get_completed_length()),
            )));
        }
        if let Some(result) = self.group_man.find_stopped_result(&gid) {
            return Ok(BackendResult::response(BackendResponse::Files(
                build_file_infos_from_result(&result),
            )));
        }
        Err(Self::execution(format!(
            "No file data is available for GID#{gid}"
        )))
    }

    pub(in crate::app::rpc_backend) fn get_servers(
        &self,
        gid: String,
    ) -> Result<BackendResult, BackendError> {
        let gid = self.parse_gid(&gid)?.to_hex_string();
        let group = self
            .group_man
            .group_by_hex(&gid)
            .ok_or_else(|| Self::execution(format!("No active download for GID#{gid}")))?;
        let group = group.recover();
        if !matches!(group.status(), DownloadStatus::Active) {
            return Err(Self::execution(format!("No active download for GID#{gid}")));
        }
        // Pathweft PROG-20: what the running requests registered; nothing fills the statistics of the file entries.
        let in_use: Vec<ServerInfo> = group
            .stream_servers()
            .into_iter()
            .map(|server| {
                ServerInfo::new(server.uri)
                    .with_current_uri(server.current_uri)
                    .with_download_speed(server.download_speed)
            })
            .collect();
        if !in_use.is_empty() {
            return Ok(BackendResult::response(BackendResponse::Servers(vec![
                ServerInfoIndex {
                    index: 1,
                    servers: in_use,
                },
            ])));
        }
        let servers = group
            .get_download_context()
            .map(|context| {
                context
                    .get_file_entries()
                    .iter()
                    .enumerate()
                    .map(|(index, file)| ServerInfoIndex {
                        index: index + 1,
                        servers: file
                            .in_flight_requests()
                            .iter()
                            .filter_map(|request| {
                                let stats = request.peer_stat()?;
                                Some(
                                    ServerInfo::new(request.uri())
                                        .with_current_uri(request.current_uri())
                                        .with_download_speed(stats.download_speed),
                                )
                            })
                            .collect(),
                    })
                    .collect::<Vec<_>>()
            })
            .unwrap_or_default();
        Ok(BackendResult::response(BackendResponse::Servers(servers)))
    }
}

#[cfg(feature = "bittorrent")]
fn waiting_torrent_display_name(group: &RequestGroup) -> Option<String> {
    if let Some(name) = group.described_name() {
        return Some(name);
    }
    group.uris().first().and_then(|uri| {
        aria2_protocol::bittorrent::magnet::MagnetLink::parse(uri)
            .ok()
            .and_then(|m| m.display_name)
            .filter(|dn| !dn.is_empty())
    })
}

fn fallback_path_for_group(group: &RequestGroup, resolved_path: Option<&str>) -> String {
    if let Some(path) = resolved_path {
        return path.to_owned();
    }
    // Pathweft (#865): a waiting torrent's own name (from its description or magnet dn)
    // takes precedence over a carried parent `out` and never falls back to `index.html`.
    #[cfg(feature = "bittorrent")]
    let bt_name = waiting_torrent_display_name(group);
    #[cfg(not(feature = "bittorrent"))]
    let bt_name: Option<String> = None;

    let first_is_magnet = group
        .uris()
        .first()
        .is_some_and(|uri| uri.starts_with("magnet:"));

    let name = bt_name
        .or_else(|| group.options().out.clone())
        .or_else(|| group.output_name())
        .or_else(|| {
            if first_is_magnet {
                None
            } else {
                group
                    .uris()
                    .first()
                    .map(|uri| aria2_core::validation::uri::sanitize_filename_from_uri(uri))
            }
        })
        .unwrap_or_default();
    match group.options().dir.as_deref().filter(|dir| !dir.is_empty()) {
        Some(dir) if !name.is_empty() => PathBuf::from(dir).join(name).to_string_lossy().into(),
        _ => name,
    }
}

fn resolve_entry_path(
    group: &RequestGroup,
    resolved_path: Option<&str>,
    index: usize,
    file_path: &str,
) -> String {
    if index == 0
        && let Some(path) = resolved_path
    {
        return path.to_owned();
    }
    if file_path.is_empty() {
        fallback_path_for_group(group, resolved_path)
    } else {
        file_path.to_owned()
    }
}

pub(super) fn build_file_infos(group: &RequestGroup, completed: u64) -> Vec<FileInfo> {
    let bt_bitfield = group.get_bt_bitfield();
    build_file_infos_with_bitfield(group, completed, bt_bitfield.as_deref())
}

pub(super) fn build_file_infos_with_bitfield(
    group: &RequestGroup,
    completed: u64,
    bt_bitfield: Option<&[u8]>,
) -> Vec<FileInfo> {
    let resolved_path = group.resolved_output_path();
    let resolved_ref = resolved_path.as_deref();

    if let Some(context) = group.get_download_context() {
        let (paused_files, file_priorities) = group_file_pause_and_priority(group);
        let completion = bt_completion_bitfield(
            group.get_bt_piece_length(),
            group.get_total_length_atomic(),
            bt_bitfield,
        );
        return context
            .get_file_entries()
            .iter()
            .enumerate()
            .map(|(index, file)| {
                let effective = file.effective_path();
                let path = resolve_entry_path(group, resolved_ref, index, &effective);
                let mut info = FileInfo::new(path, file.length())
                    .with_index(index + 1)
                    .with_completed(completed_length_for_file(
                        completion.as_ref(),
                        completed,
                        file.offset(),
                        file.length(),
                    ))
                    .with_uris(build_uri_entries(file));
                info.selected = file.is_requested();
                if group.knows_torrent() {
                    info.torrent_path = Some(file.original_name().to_owned());
                }
                apply_file_pause_priority(&mut info, index + 1, &paused_files, &file_priorities);
                info.error = group.bt_file_error(index);
                info
            })
            .collect();
    }

    let mut info = FileInfo::new(
        fallback_path_for_group(group, resolved_ref),
        group.get_total_length_atomic(),
    )
    .with_index(1)
    .with_completed(completed)
    .with_uris(group.uris().iter().cloned().map(UriEntry::new).collect());
    info.selected = true;
    vec![info]
}

fn completed_length_for_file(
    completion: Option<&BitfieldMan>,
    total_completed: u64,
    offset: u64,
    length: u64,
) -> u64 {
    completion
        .map(|bitfield| bitfield.get_offset_completed_length(offset, length))
        .unwrap_or_else(|| total_completed.saturating_sub(offset).min(length))
}

fn bt_completion_bitfield(
    piece_length: u32,
    total_length: u64,
    bitfield: Option<&[u8]>,
) -> Option<BitfieldMan> {
    let bitfield = bitfield?;
    let piece_length = piece_length as u64;
    if piece_length == 0 || bitfield.is_empty() {
        return None;
    }
    let mut completion = BitfieldMan::new(piece_length, total_length);
    completion.set_bitfield(bitfield);
    Some(completion)
}

fn build_uri_entries(file: &aria2_core::download::file_entry::FileEntry) -> Vec<UriEntry> {
    let remaining = file.remaining_uris();
    let remaining: HashSet<&str> = remaining.iter().map(String::as_str).collect();
    file.uris()
        .into_iter()
        .map(|uri| UriEntry {
            status: if remaining.contains(uri.as_str()) {
                UriStatus::Waiting
            } else {
                UriStatus::Used
            },
            uri,
        })
        .collect()
}

pub(super) fn build_file_infos_from_result(
    result: &aria2_core::request::request_group::DownloadResult,
) -> Vec<FileInfo> {
    result
        .files
        .iter()
        .map(|file| {
            let mut info = FileInfo::new(file.path.clone(), file.length)
                .with_index(file.index)
                .with_completed(file.completed_length)
                .with_uris(
                    file.uris
                        .iter()
                        .map(|uri| UriEntry {
                            uri: uri.uri.clone(),
                            status: match uri.status.as_str() {
                                "used" | "spent" => UriStatus::Used,
                                _ => UriStatus::Waiting,
                            },
                        })
                        .collect(),
                );
            info.selected = file.selected;
            if !result.info_hash.is_empty() && !file.name.is_empty() {
                info.torrent_path = Some(file.name.clone());
            }
            info
        })
        .collect()
}

pub(super) fn build_files_summary_with_bitfield(
    group: &RequestGroup,
    completed: u64,
    bt_bitfield: Option<&[u8]>,
) -> PathweftFilesSummary {
    let resolved_path = group.resolved_output_path();
    let resolved_ref = resolved_path.as_deref();

    if let Some(context) = group.get_download_context() {
        let (paused_files, file_priorities) = group_file_pause_and_priority(group);
        let entries = context.get_file_entries();
        let count = entries.len();
        let completion = bt_completion_bitfield(
            group.get_bt_piece_length(),
            group.get_total_length_atomic(),
            bt_bitfield,
        );
        let mut selected_count = 0usize;
        let mut first_selected: Option<(usize, &aria2_core::download::file_entry::FileEntry)> =
            None;
        // A download of a link list has only its own files.
        let include_selected = !group.waits_for_choice() || group.is_file_of_list();
        let mut selected_buf: Vec<PathweftSelectedFile> = Vec::new();
        for (index, file) in entries.iter().enumerate() {
            if file.is_requested() {
                selected_count += 1;
                if first_selected.is_none() {
                    first_selected = Some((index, file));
                }
                if include_selected {
                    let one_based = index + 1;
                    let effective = file.effective_path();
                    let completed_length = completed_length_for_file(
                        completion.as_ref(),
                        completed,
                        file.offset(),
                        file.length(),
                    );
                    selected_buf.push(PathweftSelectedFile {
                        index: one_based,
                        name: file.original_name().to_string(),
                        path: resolve_entry_path(group, resolved_ref, index, &effective),
                        length: file.length(),
                        completed_length,
                        paused: paused_files.contains(&one_based),
                        priority: file_priorities
                            .get(&one_based)
                            .map(|p| p.as_str().to_string()),
                        error: group.bt_file_error(index),
                        delivered: completed_length >= file.length()
                            && group.is_file_delivered(index),
                        claimed: group.is_file_claimed(index),
                        asked_path: group.asked_path(index, &effective),
                    });
                }
            }
        }
        let first = first_selected.map(|(index, file)| {
            let effective = file.effective_path();
            PathweftFirstFile {
                index: index + 1,
                path: resolve_entry_path(group, resolved_ref, index, &effective),
                length: file.length(),
                completed_length: completed_length_for_file(
                    completion.as_ref(),
                    completed,
                    file.offset(),
                    file.length(),
                ),
                uris: build_uri_entries(file),
            }
        });
        let selected = (include_selected && !selected_buf.is_empty()).then_some(selected_buf);
        return PathweftFilesSummary {
            count,
            selected_count,
            first,
            selected,
            settled: group.is_selection_settled(),
        };
    }

    PathweftFilesSummary {
        count: 1,
        selected_count: 1,
        first: Some(PathweftFirstFile {
            index: 1,
            path: fallback_path_for_group(group, resolved_ref),
            length: group.get_total_length_atomic(),
            completed_length: completed,
            uris: group.uris().iter().cloned().map(UriEntry::new).collect(),
        }),
        selected: None,
        settled: true,
    }
}

pub(super) fn build_files_summary_from_result(
    result: &aria2_core::request::request_group::DownloadResult,
) -> PathweftFilesSummary {
    let count = result.files.len();
    let mut selected_count = 0usize;
    let mut first_selected: Option<&aria2_core::request::request_group::FileEntry> = None;
    let mut selected_buf: Vec<PathweftSelectedFile> = Vec::new();
    for file in &result.files {
        if file.selected {
            selected_count += 1;
            if first_selected.is_none() {
                first_selected = Some(file);
            }
            selected_buf.push(PathweftSelectedFile {
                index: file.index,
                name: file.name.clone(),
                path: file.path.clone(),
                length: file.length,
                completed_length: file.completed_length,
                paused: false,
                priority: None,
                error: result.file_error(file.index).map(str::to_string),
                delivered: result.is_file_delivered(file),
                claimed: result.is_file_claimed(file),
                asked_path: result.asked_path(file.index, &file.path),
            });
        }
    }
    let first = first_selected.map(|file| PathweftFirstFile {
        index: file.index,
        path: file.path.clone(),
        length: file.length,
        completed_length: file.completed_length,
        uris: file
            .uris
            .iter()
            .map(|uri| UriEntry {
                uri: uri.uri.clone(),
                status: match uri.status.as_str() {
                    "used" | "spent" => UriStatus::Used,
                    _ => UriStatus::Waiting,
                },
            })
            .collect(),
    });
    let selected = (!selected_buf.is_empty()).then_some(selected_buf);
    PathweftFilesSummary {
        count,
        selected_count,
        first,
        selected,
        settled: true,
    }
}

fn group_file_pause_and_priority(
    group: &RequestGroup,
) -> (
    std::collections::BTreeSet<usize>,
    std::collections::BTreeMap<
        usize,
        aria2_core::request::request_group::file_selection::FilePriority,
    >,
) {
    let paused = group
        .options()
        .pathweft_file_pause
        .as_deref()
        .and_then(|s| aria2_core::request::request_group::file_selection::parse_index_list(s).ok())
        .unwrap_or_default();
    let priorities = group
        .options()
        .pathweft_file_priority
        .as_deref()
        .and_then(|s| {
            aria2_core::request::request_group::file_selection::parse_file_priorities(s).ok()
        })
        .unwrap_or_default();
    (paused, priorities)
}

fn apply_file_pause_priority(
    info: &mut FileInfo,
    one_based_index: usize,
    paused: &std::collections::BTreeSet<usize>,
    priorities: &std::collections::BTreeMap<
        usize,
        aria2_core::request::request_group::file_selection::FilePriority,
    >,
) {
    if paused.contains(&one_based_index) {
        info.paused = Some(true);
    }
    if let Some(prio) = priorities.get(&one_based_index) {
        info.priority = Some(prio.as_str().to_string());
    }
}
