use std::sync::Arc;

use async_trait::async_trait;

use crate::engine::command::Command;
use crate::engine::protocol_adapter::{
    ProtocolCommandAdapter, ProtocolCommandRequest, ProtocolServices,
};
use crate::error::{Aria2Error, FatalError, Result};
use crate::session::bt_metadata_store::{BtMetadata, load_metadata_from_ref};
use crate::util::rwlock_ext::RwLockRecover;

#[derive(Clone)]
pub(crate) struct BtCommandServices {
    pub(crate) public_tracker_catalog:
        Arc<aria2_protocol::bittorrent::tracker::public_list::PublicTrackerList>,
    pub(crate) bt_registry: Arc<std::sync::RwLock<crate::engine::bittorrent::registry::BtRegistry>>,
    pub(crate) bt_listener: Arc<crate::engine::bittorrent::peer::listener::BtPeerListenerManager>,
    pub(crate) lpd_manager: Arc<crate::engine::bittorrent::discovery::lpd::LpdManager>,
    pub(crate) open_file_budget: Arc<crate::filesystem::open_file_budget::OpenFileBudget>,
}

struct PauseForChoiceCommand {
    gid: crate::request::request_group::GroupId,
    status: crate::engine::command::CommandStatus,
}

#[async_trait]
impl Command for PauseForChoiceCommand {
    async fn execute(&mut self) -> Result<()> {
        self.status = crate::engine::command::CommandStatus::Completed;
        Ok(())
    }

    fn status(&self) -> crate::engine::command::CommandStatus {
        self.status.clone()
    }

    fn gid(&self) -> crate::request::request_group::GroupId {
        self.gid
    }
}

pub(crate) struct BtCommandAdapter {
    services: BtCommandServices,
}

impl BtCommandAdapter {
    pub(crate) fn new(services: BtCommandServices) -> Self {
        Self { services }
    }
}

#[async_trait]
impl ProtocolCommandAdapter for BtCommandAdapter {
    fn supports(&self, request: &ProtocolCommandRequest) -> bool {
        let uri = request.first_uri.to_ascii_lowercase();
        if uri.starts_with("bt://") || uri.starts_with("magnet:") {
            return true;
        }
        let group = request.group.recover();
        if group.bt_metadata_data().is_some() {
            return true;
        }
        // One whose description could not be read is a torrent all the same; its web addresses are not files of their own. Two do
        // fetch a file: the helper that fetches the description, and a link list's torrent that went on with its plain addresses.
        let fetches_a_file = group.is_in_memory_download()
            || group
                .bt_dependency_descriptor()
                .is_some_and(|(_, plain, _)| plain.contains(&request.first_uri));
        group.unread_bt_metadata().is_some() && !fetches_a_file
    }

    /// `timeout` is the socket limit of web and FTP downloads. A torrent waits for peers; only `bt-stop-timeout` ends it.
    fn inactivity_timeout(
        &self,
        _group: &crate::request::request_group::RequestGroup,
    ) -> Option<std::time::Duration> {
        None
    }

    async fn create(
        &self,
        request: ProtocolCommandRequest,
        services: &ProtocolServices,
    ) -> Result<Box<dyn Command>> {
        let uri_lower = request.first_uri.to_ascii_lowercase();
        let mut bt_metadata = request.group.recover().bt_metadata_data();
        let unread = request.group.recover().unread_bt_metadata();
        if bt_metadata.is_none()
            && let Some((session_path, sha256)) = unread.clone()
        {
            // What held the file at the start may be over.
            let read = tokio::task::spawn_blocking(move || {
                load_metadata_from_ref(&session_path, &sha256)
            });
            if let Some(metadata) = read.await.ok().flatten() {
                request.group.recover().set_bt_metadata_data(metadata.clone());
                bt_metadata = Some(metadata);
            }
        }
        let is_torrent = uri_lower.starts_with("bt://") || bt_metadata.is_some();
        if is_torrent || (unread.is_some() && !uri_lower.starts_with("magnet:")) {
            let torrent_bytes = match bt_metadata {
                Some(metadata) => Some(metadata),
                None => {
                    let metadata_path = request
                        .group
                        .recover()
                        .metadata_info()
                        .and_then(|info| info.metadata_path().map(std::path::PathBuf::from));
                    match metadata_path {
                        Some(path) => tokio::fs::read(path).await.ok().map(BtMetadata::from_bytes),
                        None => None,
                    }
                }
            }
            .ok_or_else(|| {
                let msg = if unread.is_some() {
                    "Torrent description file is missing; re-add the .torrent file to resume"
                } else {
                    "Resolved BitTorrent payload has no metadata source"
                };
                Aria2Error::Fatal(FatalError::Config(msg.to_string()))
            })?;
            // #764: a torrent with pause-metadata must list its files and pause
            // before any payload command or file reservation runs.
            if request.options.pause_metadata {
                crate::engine::bittorrent::download::command::prepare_group_metadata(
                    Arc::clone(&request.group),
                    &torrent_bytes,
                    &request.options,
                    request.options.dir.as_deref(),
                    &[],
                )?;
                let gid = {
                    let mut group = request.group.recover_mut();
                    group.pause()?;
                    group.gid()
                };
                return Ok(Box::new(PauseForChoiceCommand {
                    gid,
                    status: crate::engine::command::CommandStatus::Pending,
                }));
            }
            let mut command = crate::engine::bittorrent::download::command::BtDownloadCommand::new_with_group_and_mappings_with_policy(
                request.group,
                &torrent_bytes,
                &request.options,
                request.options.dir.as_deref(),
                &[],
                &services.outbound_network_policy,
            )?;
            command.set_dns_cache(Arc::clone(&services.dns_cache));
            command.set_bt_listener(Arc::clone(&self.services.bt_listener));
            command.set_bt_registry(Arc::clone(&self.services.bt_registry));
            command.set_lpd_manager(Arc::clone(&self.services.lpd_manager));
            command.set_open_file_budget(Arc::clone(&self.services.open_file_budget));
            if let Some(limiter) = services.global_limiter.clone() {
                command.set_global_limiter(limiter);
            }
            command.set_public_tracker_catalog(Arc::clone(&self.services.public_tracker_catalog));
            return Ok(Box::new(command));
        }

        let mut command = crate::engine::bittorrent::magnet::download_command::MagnetDownloadCommand::new_with_group(
            request.group,
            request.options.dir.as_deref(),
        )?;
        command.set_dns_cache(Arc::clone(&services.dns_cache));
        command.set_bt_listener(Arc::clone(&self.services.bt_listener));
        command.set_bt_registry(Arc::clone(&self.services.bt_registry));
        command.set_lpd_manager(Arc::clone(&self.services.lpd_manager));
        command.set_open_file_budget(Arc::clone(&self.services.open_file_budget));
        command.set_outbound_network_policy(Arc::clone(&services.outbound_network_policy));
        if let Some(limiter) = services.global_limiter.clone() {
            command.set_global_limiter(limiter);
        }
        command.set_public_tracker_catalog(Arc::clone(&self.services.public_tracker_catalog));
        Ok(Box::new(command))
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::request::request_group::{
        BtDependency, DownloadOptions, DownloadStatus, GroupId, MetadataInfo, RequestGroup,
    };
    use crate::session::bt_metadata_store::{
        SavedBtMetadata, torrents_dir_for_session, write_metadata_file,
    };

    #[tokio::test]
    async fn a_description_that_was_held_at_the_start_is_read_when_the_download_begins() {
        let adapter = BtCommandAdapter::new(BtCommandServices {
            public_tracker_catalog: Arc::new(
                aria2_protocol::bittorrent::tracker::public_list::PublicTrackerList::new(),
            ),
            bt_registry: Arc::new(std::sync::RwLock::new(
                crate::engine::bittorrent::registry::BtRegistry::new(),
            )),
            bt_listener: Arc::new(
                crate::engine::bittorrent::peer::listener::BtPeerListenerManager::new(),
            ),
            lpd_manager: Arc::new(crate::engine::bittorrent::discovery::lpd::LpdManager::new()),
            open_file_budget: crate::filesystem::open_file_budget::OpenFileBudget::new(20),
        });
        let services = ProtocolServices {
            dns_cache: Arc::new(tokio::sync::Mutex::new(
                crate::dns::dns_cache::DnsCache::new(),
            )),
            outbound_network_policy: Arc::new(crate::network::OutboundNetworkPolicy::direct()),
            global_limiter: None,
        };
        let dir = tempfile::tempdir().unwrap();
        let session_path = dir.path().join("session.txt");
        let meta = BtMetadata::from_slice(b"d8:announce27:http://127.0.0.1:1/announce4:infod6:lengthi0e4:name9:empty.bin12:piece lengthi16384e6:pieces0:ee");
        let options = Arc::new(DownloadOptions {
            dir: Some(dir.path().to_string_lossy().into_owned()),
            ..DownloadOptions::default()
        });
        let request = |uri: &str| {
            let group = RequestGroup::new(GroupId::new(90), vec![uri.to_string()], (*options).clone());
            group.set_saved_bt_metadata(SavedBtMetadata::NotRead {
                sha256: meta.sha256().to_string(),
                session_path: session_path.clone(),
            });
            ProtocolCommandRequest {
                group: Arc::new(std::sync::RwLock::new(group)),
                first_uri: uri.to_string(),
                options: Arc::clone(&options),
            }
        };

        // Still not there: a torrent with a web address says so, and a magnet link fetches the description.
        let web = request("http://seed.test/empty.bin");
        assert!(adapter.supports(&web));
        let error = adapter.create(web, &services).await.err().unwrap();
        assert!(error.to_string().contains("description file is missing"));
        let magnet = request("magnet:?xt=urn:btih:abc123def45678901234567890abcdef12345678");
        let group = Arc::clone(&magnet.group);
        assert!(adapter.create(magnet, &services).await.is_ok());
        assert!(group.recover().unread_bt_metadata().is_some());

        // A link list's: its helper fetches the description, and when that fails the plain addresses are files of their own.
        let mirror = "http://mirror.test/empty.bin";
        let helper = request("http://list.test/empty.torrent");
        helper.group.recover().mark_in_memory_download();
        assert!(!adapter.supports(&helper));
        let payload = request(mirror);
        let dependency = BtDependency::new_memory_with_fallback(
            GroupId::new(89),
            Arc::clone(&payload.group),
            Arc::clone(&helper.group),
            dir.path().join("empty.bin"),
            MetadataInfo::new(GroupId::new(89), "http://list.test/empty.torrent"),
            vec![mirror.to_string()],
        );
        dependency.resolve_after_prerequisite(&DownloadStatus::Error("offline".to_string()));
        payload.group.recover().set_dependency(Box::new(dependency));
        assert!(!adapter.supports(&payload));

        write_metadata_file(&torrents_dir_for_session(&session_path), &meta).unwrap();
        let torrent = request("bt://000000000000005a");
        let group = Arc::clone(&torrent.group);
        assert!(adapter.create(torrent, &services).await.is_ok());
        assert_eq!(
            group.recover().bt_metadata_data().as_deref(),
            Some(meta.as_slice())
        );
        assert!(group.recover().unread_bt_metadata().is_none());
    }

    #[tokio::test]
    async fn a_description_held_at_start_with_pause_metadata_pauses_then_starts_on_resume() {
        let adapter = BtCommandAdapter::new(BtCommandServices {
            public_tracker_catalog: Arc::new(
                aria2_protocol::bittorrent::tracker::public_list::PublicTrackerList::new(),
            ),
            bt_registry: Arc::new(std::sync::RwLock::new(
                crate::engine::bittorrent::registry::BtRegistry::new(),
            )),
            bt_listener: Arc::new(
                crate::engine::bittorrent::peer::listener::BtPeerListenerManager::new(),
            ),
            lpd_manager: Arc::new(crate::engine::bittorrent::discovery::lpd::LpdManager::new()),
            open_file_budget: crate::filesystem::open_file_budget::OpenFileBudget::new(20),
        });
        let services = ProtocolServices {
            dns_cache: Arc::new(tokio::sync::Mutex::new(
                crate::dns::dns_cache::DnsCache::new(),
            )),
            outbound_network_policy: Arc::new(crate::network::OutboundNetworkPolicy::direct()),
            global_limiter: None,
        };
        let dir = tempfile::tempdir().unwrap();
        let session_path = dir.path().join("session.txt");
        let mut raw = b"d8:announce27:http://127.0.0.1:1/announce4:infod6:lengthi4096e4:name8:hold.bin12:piece lengthi4096e6:pieces20:".to_vec();
        raw.extend_from_slice(&[0u8; 20]);
        raw.extend_from_slice(b"ee");
        let meta = BtMetadata::from_bytes(raw);
        write_metadata_file(&torrents_dir_for_session(&session_path), &meta).unwrap();

        let options = Arc::new(DownloadOptions {
            dir: Some(dir.path().to_string_lossy().into_owned()),
            pause_metadata: true,
            ..DownloadOptions::default()
        });
        let group = RequestGroup::new(
            GroupId::new(91),
            vec!["bt://000000000000005b".to_string()],
            (*options).clone(),
        );
        group.set_saved_bt_metadata(SavedBtMetadata::NotRead {
            sha256: meta.sha256().to_string(),
            session_path,
        });
        let group = Arc::new(std::sync::RwLock::new(group));
        let req = ProtocolCommandRequest {
            group: Arc::clone(&group),
            first_uri: "bt://000000000000005b".to_string(),
            options: Arc::clone(&options),
        };

        let mut cmd = adapter.create(req, &services).await.expect("pause command");
        cmd.execute().await.expect("harmless command completes");
        {
            let g = group.recover();
            assert_eq!(g.status(), DownloadStatus::Paused);
            assert!(g.waits_for_choice());
            assert_eq!(g.total_length(), 4096);
            assert!(g.get_download_context().is_some());
        }
        assert!(!dir.path().join("hold.bin").exists());

        // Explicit resume clears pause_metadata; next create() produces the real payload command.
        group.recover_mut().resume().unwrap();
        let resumed_opts = Arc::new(group.recover().options().clone());
        assert!(!resumed_opts.pause_metadata);
        let req2 = ProtocolCommandRequest {
            group: Arc::clone(&group),
            first_uri: "bt://000000000000005b".to_string(),
            options: resumed_opts,
        };
        assert!(adapter.create(req2, &services).await.is_ok());
        assert!(!group.recover().waits_for_choice());
    }
}
