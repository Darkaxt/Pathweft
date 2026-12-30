//! Tracker and DHT peer discovery used while resolving magnet metadata.

use super::{MAX_MAGNET_TRACKER_PEERS, MAX_MAGNET_TRACKERS_TO_TRY, MagnetDownloadCommand};
use crate::engine::bittorrent::dht::engine_set::DhtEngineSet;
use crate::engine::bittorrent::tracker::communication::TrackerAnnouncer;
use crate::error::Result;
use crate::http::client_identity::ClientTlsConfig;
use crate::request::request_group::DownloadOptions;
use crate::util::rwlock_ext::RwLockRecover;
use aria2_protocol::bittorrent::tracker::url::classify_tracker_url;
use futures::stream::{FuturesUnordered, StreamExt};
use std::net::{IpAddr, SocketAddr};
use std::sync::Arc;
use std::time::Duration;
use tracing::{info, warn};
pub(super) fn metadata_tracker_urls(
    magnet: &aria2_protocol::bittorrent::magnet::MagnetLink,
    options: &DownloadOptions,
) -> Vec<String> {
    let excluded = options.bt_exclude_tracker.as_deref().unwrap_or_default();
    if excluded.iter().any(|url| url == "*") {
        return Vec::new();
    }

    let mut urls = magnet.trackers.clone();
    if let Some(overrides) = options.bt_tracker.as_ref() {
        urls.extend(overrides.iter().cloned());
    }

    urls.into_iter()
        .map(|url| url.trim().to_owned())
        .filter(|url| {
            !url.is_empty()
                && classify_tracker_url(url).is_some()
                && !excluded.iter().any(|excluded| excluded == url)
        })
        .fold(Vec::new(), |mut unique, url| {
            if !unique.iter().any(|known| known == &url) {
                unique.push(url);
            }
            unique
        })
}

pub(super) fn tracker_peer_socket_addr(ip: &str, port: u16) -> Option<SocketAddr> {
    ip.parse::<IpAddr>()
        .ok()
        .map(|ip| SocketAddr::new(ip, port))
}

pub(super) fn append_unique_tracker_peers(
    discovered: &mut Vec<SocketAddr>,
    peers: Vec<SocketAddr>,
) {
    for peer in peers {
        if !discovered.contains(&peer) {
            discovered.push(peer);
            if discovered.len() >= MAX_MAGNET_TRACKER_PEERS {
                break;
            }
        }
    }
}

impl MagnetDownloadCommand {
    pub(super) fn clear_registered_dht_engines(&self) {
        if let Some(registry) = self.bt_registry.as_ref()
            && let Ok(mut registry) = registry.write()
        {
            let gid = self.group.recover().gid().value();
            for engine in self.dht_engines.iter() {
                registry.clear_dht_engine_for_gid_if(gid, engine);
            }
        }
    }

    pub(super) async fn ensure_dht_engines(&mut self, options: &DownloadOptions) -> Result<()> {
        let gid = self.group.recover().gid().value();
        for (use_ipv6, enabled) in [(false, options.enable_dht), (true, options.enable_dht6)] {
            let family_present = if use_ipv6 {
                self.dht_engines.ipv6().is_some()
            } else {
                self.dht_engines.ipv4().is_some()
            };
            if !enabled || family_present {
                continue;
            }

            if self
                .dht_engines
                .attach_global_if_present(self.bt_registry.as_ref(), gid, use_ipv6)
            {
                continue;
            }

            let dht_options = self
                .bt_registry
                .as_ref()
                .map(|registry| {
                    registry
                        .read()
                        .unwrap_or_else(std::sync::PoisonError::into_inner)
                        .global_dht_options()
                })
                .unwrap_or_else(|| {
                    Arc::new(crate::engine::bittorrent::dht::config::DhtEngineOptions::default())
                });
            let config =
                crate::engine::bittorrent::dht::config::build_dht_engine_config_for_family_with_dns_cache(
                    &dht_options,
                    &self.outbound_network_policy,
                    &self.dns_cache,
                    use_ipv6,
                )
                .await?;
            let Some(config) = config else {
                info!(
                    ipv6 = use_ipv6,
                    "Skipping DHT family without a compatible outbound source"
                );
                continue;
            };
            match self
                .dht_engines
                .start_or_join(
                    self.bt_registry.as_ref(),
                    gid,
                    config,
                    dht_options.protocol_peer_storage_config(),
                )
                .await
            {
                Ok(()) => info!(ipv6 = use_ipv6, "Magnet: DHT family engine ready"),
                Err(error) => {
                    warn!(ipv6 = use_ipv6, %error, "Magnet: DHT family engine start failed")
                }
            }
        }

        Ok(())
    }

    pub(super) async fn handoff_dht_engine_to_bt(
        &mut self,
        bt_command: &mut crate::engine::bittorrent::download::command::BtDownloadCommand,
    ) {
        let options = bt_command.group.recover().options().clone();
        let dht_enabled = !bt_command.is_private && (options.enable_dht || options.enable_dht6);
        if !dht_enabled {
            return;
        }
        bt_command.dht_engines = std::mem::take(&mut self.dht_engines);
    }

    pub(super) async fn discover_magnet_peers(
        &self,
        engines: &DhtEngineSet,
        info_hash: &[u8; 20],
        attempts: usize,
    ) -> Vec<std::net::SocketAddr> {
        const RETRY_DELAYS: [Duration; 3] = [
            Duration::from_millis(500),
            Duration::from_secs(1),
            Duration::from_secs(2),
        ];

        if engines.is_empty() {
            return Vec::new();
        }
        let readiness = futures::future::join_all(engines.iter().map(|engine| async move {
            (
                engine.local_addr(),
                engine.wait_until_ready(Duration::from_secs(5)).await,
            )
        }))
        .await;
        for (address, result) in readiness {
            if let Err(error) = result {
                warn!(%address, %error, "Magnet: DHT family engine did not become ready before lookup");
            }
        }

        for attempt in 0..attempts {
            match engines.find_peers(info_hash).await {
                Ok(result) if !result.peers.is_empty() => {
                    info!(
                        "Magnet: DHT discovered {} peers (contacted {} nodes, attempt {})",
                        result.peers.len(),
                        result.nodes_contacted,
                        attempt + 1
                    );
                    return result.peers;
                }
                Ok(result) => {
                    warn!(
                        "Magnet: DHT lookup found no peers (contacted {} nodes, attempt {}/{})",
                        result.nodes_contacted,
                        attempt + 1,
                        attempts
                    );
                }
                Err(error) => {
                    warn!(
                        "Magnet: DHT find_peers failed (attempt {}/{}): {}",
                        attempt + 1,
                        attempts,
                        error
                    );
                }
            }

            if attempt + 1 < attempts
                && let Some(delay) = RETRY_DELAYS.get(attempt)
            {
                tokio::time::sleep(*delay).await;
            }
        }

        Vec::new()
    }

    /// One announcer for each tracker: each keeps to the interval its tracker gave.
    pub(super) fn magnet_tracker_announcers(
        &self,
        magnet: &aria2_protocol::bittorrent::magnet::MagnetLink,
        options: &DownloadOptions,
    ) -> Vec<TrackerAnnouncer> {
        let announce_port = options
            .listen_port
            .as_deref()
            .and_then(|value| value.split(['-', ',']).next())
            .and_then(|value| value.parse::<u16>().ok())
            .unwrap_or(0);
        metadata_tracker_urls(magnet, options)
            .into_iter()
            .take(MAX_MAGNET_TRACKERS_TO_TRY)
            .map(|url| {
                let mut announcer = TrackerAnnouncer::new(&[vec![url]], &None);
                announcer.set_outbound_network_policy(Arc::clone(&self.outbound_network_policy));
                announcer.set_dns_resolver(crate::dns::DnsResolver::new(
                    Arc::clone(&self.dns_cache),
                    options.async_dns,
                ));
                announcer.set_http_tls_config(ClientTlsConfig::from_download_options(options));
                announcer.set_websocket_options(options);
                announcer
                    .set_user_defined_interval(Duration::from_secs(options.bt_tracker_interval));
                announcer.set_tcp_port(announce_port);
                announcer
            })
            .collect()
    }

    /// Ask the trackers whose time has come, all at once, until one names peers: a dead one must not hold those up.
    pub(super) async fn discover_magnet_tracker_peers(
        announcers: &mut [TrackerAnnouncer],
        magnet: &aria2_protocol::bittorrent::magnet::MagnetLink,
        peer_id: &[u8; 20],
    ) -> Vec<SocketAddr> {
        let left = magnet.exact_length.unwrap_or(0);
        let mut discovered = Vec::new();
        {
            let mut answers = announcers
                .iter_mut()
                .filter(|announcer| announcer.is_default_announce_ready())
                .map(|announcer| async move {
                    let answer = announcer
                        .announce(&magnet.info_hash, peer_id, 0, left, 0)
                        .await;
                    if announcer.is_all_announce_failed() {
                        // As aria2 (TrackerWatcherCommand, resetAnnounce): asked again after the interval, 120 seconds without one.
                        announcer.reset_announce();
                    }
                    answer
                })
                .collect::<FuturesUnordered<_>>();
            while let Some(answer) = answers.next().await {
                let Some(answer) = answer else {
                    continue;
                };
                info!(
                    tracker = %aria2_protocol::http::redirect::url_origin_for_logging(&answer.tracker_url),
                    peers = answer.peers.len(),
                    "Magnet tracker announce returned peers"
                );
                let peers = answer
                    .peers
                    .iter()
                    .filter_map(|(ip, port)| tracker_peer_socket_addr(ip, *port))
                    .collect();
                append_unique_tracker_peers(&mut discovered, peers);
                if !discovered.is_empty() {
                    break;
                }
            }
        }
        // Those that had not answered are due again at once; without this they would count as being asked for good.
        for announcer in announcers {
            announcer.cancel_pending_announce();
        }
        discovered
    }

    pub(super) async fn shutdown_dht_engine(&mut self) {
        self.clear_registered_dht_engines();
        for engine in std::mem::take(&mut self.dht_engines).into_vec() {
            let is_shared = self
                .bt_registry
                .as_ref()
                .and_then(|registry| registry.read().ok())
                .is_some_and(|registry| registry.is_global_dht_engine(&engine));
            if !is_shared {
                engine.shutdown_async().await;
            }
        }
    }
}
