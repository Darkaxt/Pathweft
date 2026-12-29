use std::collections::HashMap;
#[cfg(any(feature = "bittorrent", feature = "metalink"))]
use std::sync::Arc;

use aria2_core::engine::engine_command::EngineCommand;
use aria2_core::request::request_group::{DownloadOptions, GroupId};
use aria2_core::request::request_group_man::IncomingTorrentJoin;
#[cfg(feature = "metalink")]
use aria2_core::util::rwlock_ext::RwLockRecover;
use aria2_rpc::{
    BackendError, BackendEvent, BackendResponse, BackendResult, PathweftAddResult, PositionMode,
};

use super::CoreRpcBackend;

impl CoreRpcBackend {
    pub(super) fn add_group(
        &self,
        gid: GroupId,
        uris: Vec<String>,
        options: DownloadOptions,
        option_snapshot: HashMap<String, serde_json::Value>,
        torrent_data: Option<Vec<u8>>,
        additional_web_seeds: &[String],
    ) -> Result<String, BackendError> {
        self.group_man
            .add_group_with_gid(gid, uris, options)
            .map_err(|error| Self::execution(format!("Failed to add group: {error}")))?;
        let group = self
            .group_man
            .find_group(gid)
            .ok_or_else(|| BackendError::Internal("Group not found after insert".into()))?;
        #[cfg(feature = "bittorrent")]
        if let Some(data) = torrent_data.as_deref() {
            let options = group
                .read()
                .map_err(|_| BackendError::Internal("Failed to lock request group".into()))?
                .options()
                .clone();
            if let Err(error) =
                aria2_core::engine::bittorrent::download::command::prepare_group_metadata(
                    Arc::clone(&group),
                    data,
                    &options,
                    options.dir.as_deref(),
                    additional_web_seeds,
                )
            {
                let _ = self.group_man.remove_group_by_id(gid);
                let message = error.to_string();
                return Err(
                    if matches!(&error, aria2_core::error::Aria2Error::BittorrentParse(_)) {
                        Self::execution(message)
                    } else {
                        Self::invalid(message)
                    },
                );
            }
        }
        {
            let mut group = group
                .write()
                .map_err(|_| BackendError::Internal("Failed to lock request group".into()))?;
            group.set_option_snapshot(option_snapshot);
            #[cfg(feature = "bittorrent")]
            if let Some(data) = torrent_data {
                group.set_bt_metadata_data(data);
            }
        }
        self.send(EngineCommand::AddDownload { group })?;
        Ok(gid.to_hex_string())
    }

    /// Pathweft DL-46: the id the caller chose for the new download, as
    /// aria2's `gid` option. One that is in any list already is refused.
    fn chosen_gid(
        &self,
        given: Option<serde_json::Value>,
    ) -> Result<Option<GroupId>, BackendError> {
        let Some(given) = given else {
            return Ok(None);
        };
        let gid = given
            .as_str()
            .filter(|hex| hex.len() == 16 && hex.bytes().all(|b| b.is_ascii_hexdigit()))
            .and_then(GroupId::from_hex_string)
            .filter(|gid| gid.value() != 0)
            .ok_or_else(|| Self::invalid("The option gid takes 16 hexadecimal digits"))?;
        let hex = gid.to_hex_string();
        if self.group_man.find_group(gid).is_some()
            || self.group_man.find_stopped_result(&hex).is_some()
        {
            return Err(Self::execution(format!("GID {hex} is already used")));
        }
        Ok(Some(gid))
    }

    pub(super) async fn add_uri(
        &self,
        uris: Vec<String>,
        mut options: HashMap<String, serde_json::Value>,
        position: Option<usize>,
        detailed: bool,
    ) -> Result<BackendResult, BackendError> {
        let chosen = self.chosen_gid(options.remove("gid"))?;
        let (download_options, snapshot) = self.merged_task_options(options).await?;
        let gid = chosen.unwrap_or_else(|| self.group_man.next_available_gid());

        #[cfg(feature = "bittorrent")]
        if let Some(magnet_idx) = uris
            .iter()
            .position(|u| u.trim().to_ascii_lowercase().starts_with("magnet:?"))
            && let Ok(magnet) =
                aria2_protocol::bittorrent::magnet::MagnetLink::parse(uris[magnet_idx].trim())
        {
            let mut uris = uris;
            uris[magnet_idx] = uris[magnet_idx].trim().to_string();
            let incoming = IncomingTorrentJoin {
                info_hashes:
                    aria2_core::request::request_group_man::info_hash_index::info_hashes_from_magnet(
                        &magnet,
                    ),
                trackers: magnet.trackers,
                web_seeds: magnet.ws,
                is_private: false,
                select_file: download_options.select_file.clone(),
                torrent_data: None,
            };
            let outcome = self
                .group_man
                .add_or_join_torrent_with_gid(gid, uris, download_options, incoming)
                .map_err(|error| Self::execution(format!("Failed to add group: {error}")))?;
            let gid_hex = outcome.gid.to_hex_string();
            if outcome.joined {
                let response = if detailed {
                    BackendResponse::PathweftAdd(PathweftAddResult {
                        gid: gid_hex,
                        joined: true,
                        added: outcome.added,
                        present: outcome.present,
                    })
                } else {
                    BackendResponse::Gid(gid_hex)
                };
                return Ok(BackendResult::response(response));
            }
            let group = self
                .group_man
                .find_group(outcome.gid)
                .ok_or_else(|| BackendError::Internal("Group not found after insert".into()))?;
            group
                .write()
                .map_err(|_| BackendError::Internal("Failed to lock request group".into()))?
                .set_option_snapshot(snapshot);
            self.send(EngineCommand::AddDownload { group })?;
            if let Some(position) = position {
                self.change_position(&gid_hex, position as i32, PositionMode::SetFromStart)?;
            }
            let response = if detailed {
                BackendResponse::PathweftAdd(PathweftAddResult {
                    gid: gid_hex.clone(),
                    joined: false,
                    added: None,
                    present: None,
                })
            } else {
                BackendResponse::Gid(gid_hex.clone())
            };
            return Ok(BackendResult::with_events(
                response,
                vec![BackendEvent::DownloadStart(gid_hex)],
            ));
        }

        let gid_hex = self.add_group(gid, uris, download_options, snapshot, None, &[])?;
        if let Some(position) = position {
            self.change_position(&gid_hex, position as i32, PositionMode::SetFromStart)?;
        }
        let response = if detailed {
            BackendResponse::PathweftAdd(PathweftAddResult {
                gid: gid_hex.clone(),
                joined: false,
                added: None,
                present: None,
            })
        } else {
            BackendResponse::Gid(gid_hex.clone())
        };
        Ok(BackendResult::with_events(
            response,
            vec![BackendEvent::DownloadStart(gid_hex)],
        ))
    }

    /// Pathweft DL-24: the files of a torrent or a link list that is added as a file were known before, so it does not wait
    /// for a choice; `pause-metadata` is for magnets and for links to such files.
    #[cfg(any(feature = "bittorrent", feature = "metalink"))]
    fn without_choice(
        options: &mut DownloadOptions,
        snapshot: &mut HashMap<String, serde_json::Value>,
    ) {
        options.pause_metadata = false;
        snapshot.insert("pause-metadata".to_string(), "false".into());
    }

    pub(super) async fn add_torrent(
        &self,
        data: Vec<u8>,
        additional_uris: Vec<String>,
        options: HashMap<String, serde_json::Value>,
        position: Option<usize>,
        detailed: bool,
    ) -> Result<BackendResult, BackendError> {
        #[cfg(not(feature = "bittorrent"))]
        {
            let _ = (data, additional_uris, options, position, detailed);
            return Err(BackendError::Unsupported(
                "BitTorrent is not enabled".into(),
            ));
        }

        #[cfg(feature = "bittorrent")]
        {
            Self::validate_torrent_data(&data)?;
            let meta = aria2_protocol::bittorrent::torrent::parser::TorrentMeta::parse(&data)
                .map_err(|error| Self::execution(format!("Invalid torrent data: {error}")))?;
            let (mut download_options, mut snapshot) = self.merged_task_options(options).await?;
            Self::without_choice(&mut download_options, &mut snapshot);
            let gid = self.group_man.next_available_gid();
            let uris = vec![format!("bt://{}", gid.to_hex_string())];
            let (trackers, mut web_seeds) =
                aria2_core::request::request_group_man::info_hash_index::trackers_and_web_seeds_from_meta(
                    &meta,
                );
            for uri in &additional_uris {
                if !uri.is_empty() && !web_seeds.contains(uri) {
                    web_seeds.push(uri.clone());
                }
            }
            let incoming = IncomingTorrentJoin {
                info_hashes:
                    aria2_core::request::request_group_man::info_hash_index::info_hashes_from_meta(
                        &meta,
                    ),
                trackers,
                web_seeds,
                is_private: meta.info.private,
                select_file: download_options.select_file.clone(),
                torrent_data: Some(data.clone()),
            };
            let outcome = self
                .group_man
                .add_or_join_torrent_with_gid(gid, uris, download_options, incoming)
                .map_err(|error| Self::execution(format!("Failed to add group: {error}")))?;
            let gid_hex = outcome.gid.to_hex_string();
            if outcome.joined {
                let response = if detailed {
                    BackendResponse::PathweftAdd(PathweftAddResult {
                        gid: gid_hex,
                        joined: true,
                        added: outcome.added,
                        present: outcome.present,
                    })
                } else {
                    BackendResponse::Gid(gid_hex)
                };
                return Ok(BackendResult::response(response));
            }
            let group = self
                .group_man
                .find_group(outcome.gid)
                .ok_or_else(|| BackendError::Internal("Group not found after insert".into()))?;
            let opts = group
                .read()
                .map_err(|_| BackendError::Internal("Failed to lock request group".into()))?
                .options()
                .clone();
            if let Err(error) =
                aria2_core::engine::bittorrent::download::command::prepare_group_metadata(
                    Arc::clone(&group),
                    &data,
                    &opts,
                    opts.dir.as_deref(),
                    &additional_uris,
                )
            {
                let _ = self.group_man.remove_group_by_id(outcome.gid);
                let message = error.to_string();
                return Err(
                    if matches!(&error, aria2_core::error::Aria2Error::BittorrentParse(_)) {
                        Self::execution(message)
                    } else {
                        Self::invalid(message)
                    },
                );
            }
            let added_files = if detailed {
                group.read().ok().and_then(|g| {
                    g.get_download_context().map(|ctx| {
                        ctx.get_file_entries()
                            .iter()
                            .enumerate()
                            .filter(|(_, f)| f.is_requested())
                            .map(|(i, _)| i + 1)
                            .collect::<Vec<_>>()
                    })
                })
            } else {
                None
            };
            {
                let mut g = group
                    .write()
                    .map_err(|_| BackendError::Internal("Failed to lock request group".into()))?;
                g.set_option_snapshot(snapshot);
                g.set_bt_metadata_data(data);
            }
            self.send(EngineCommand::AddDownload { group })?;
            if let Some(position) = position {
                self.change_position(&gid_hex, position as i32, PositionMode::SetFromStart)?;
            }
            let response = if detailed {
                BackendResponse::PathweftAdd(PathweftAddResult {
                    gid: gid_hex.clone(),
                    joined: false,
                    added: added_files,
                    present: Some(Vec::new()),
                })
            } else {
                BackendResponse::Gid(gid_hex.clone())
            };
            Ok(BackendResult::with_events(
                response,
                vec![BackendEvent::DownloadStart(gid_hex)],
            ))
        }
    }

    pub(super) async fn add_metalink(
        &self,
        data: Vec<u8>,
        options: HashMap<String, serde_json::Value>,
        position: Option<usize>,
    ) -> Result<BackendResult, BackendError> {
        #[cfg(not(feature = "metalink"))]
        {
            let _ = (data, options, position);
            Err(BackendError::Unsupported("Metalink is not enabled".into()))
        }

        #[cfg(feature = "metalink")]
        {
            let (mut download_options, mut snapshot) = self.merged_task_options(options).await?;
            Self::without_choice(&mut download_options, &mut snapshot);
            let converter =
                aria2_core::engine::metalink::to_request_group::MetalinkToRequestGroup::new();
            let mut gids = std::iter::from_fn(|| Some(self.group_man.next_available_gid()));
            let expansion = converter
                .create_groups_from_bytes(&data, &download_options, &mut gids)
                .map_err(|error| Self::invalid(error.to_string()))?;
            let mut response_gids = Vec::new();
            let mut start_gids = Vec::new();
            for group in expansion.resource_groups {
                let gid = group.recover().gid();
                group.recover_mut().set_option_snapshot(snapshot.clone());
                let wake_group = Arc::clone(&group);
                self.group_man.add_group_arc(group);
                self.send(EngineCommand::AddDownload { group: wake_group })?;
                let gid = gid.to_hex_string();
                response_gids.push(gid.clone());
                start_gids.push(gid);
            }

            #[cfg(all(feature = "metalink", feature = "bittorrent"))]
            {
                for graph in expansion.torrent_graphs {
                    let metadata_gid = graph.metadata.recover().gid();
                    let payload_gid = graph.payload.recover().gid();
                    graph
                        .metadata
                        .recover_mut()
                        .set_option_snapshot(snapshot.clone());
                    graph
                        .payload
                        .recover_mut()
                        .set_option_snapshot(snapshot.clone());
                    let metadata_group = Arc::clone(&graph.metadata);
                    let payload_group = Arc::clone(&graph.payload);
                    self.group_man
                        .add_metalink_graph(graph)
                        .map_err(|error| Self::execution(error.to_string()))?;
                    // The manager insertion above makes the groups visible to
                    // RPC reads immediately. These idempotent commands wake a
                    // running engine so it promotes the newly inserted queue.
                    self.send(EngineCommand::AddDownload {
                        group: metadata_group,
                    })?;
                    self.send(EngineCommand::AddDownload {
                        group: payload_group,
                    })?;
                    let metadata_gid = metadata_gid.to_hex_string();
                    let payload_gid = payload_gid.to_hex_string();
                    response_gids.extend([metadata_gid.clone(), payload_gid.clone()]);
                    start_gids.extend([metadata_gid, payload_gid]);
                }
            }

            if let Some(position) = position {
                // C++ inserts the complete Metalink result vector at one
                // queue position. Groups are already appended in response
                // order above, so moving them in reverse order to the same
                // position keeps that order intact.
                for gid in response_gids.iter().rev() {
                    self.change_position(gid, position as i32, PositionMode::SetFromStart)?;
                }
            }
            Ok(BackendResult::with_events(
                BackendResponse::Gids(response_gids),
                start_gids
                    .into_iter()
                    .map(BackendEvent::DownloadStart)
                    .collect(),
            ))
        }
    }
}
