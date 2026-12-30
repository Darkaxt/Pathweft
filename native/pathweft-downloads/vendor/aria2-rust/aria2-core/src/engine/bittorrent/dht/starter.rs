//! Joins or starts the DHT nodes a download needs.

use std::sync::{Arc, RwLock};

use tracing::{info, warn};

use super::config::{DhtEngineOptions, build_dht_engine_config_for_family_with_dns_cache};
use super::engine_set::DhtEngineSet;
use crate::dns::dns_cache::DnsCache;
use crate::engine::bittorrent::registry::BtRegistry;
use crate::error::{Aria2Error, FatalError, Result};
use crate::network::OutboundNetworkPolicy;
use crate::request::request_group::DownloadOptions;

/// What it takes to join or start the DHT nodes.
pub(crate) struct DhtStarter<'a> {
    pub(crate) gid: u64,
    pub(crate) registry: Option<&'a Arc<RwLock<BtRegistry>>>,
    pub(crate) outbound_network_policy: &'a OutboundNetworkPolicy,
    pub(crate) dns_cache: &'a Arc<tokio::sync::Mutex<DnsCache>>,
    pub(crate) options: &'a DownloadOptions,
}

impl DhtStarter<'_> {
    /// Join or start the nodes of the enabled families that are not there yet. A family that cannot be set up leaves
    /// the other one alone; it is an error only when no enabled family can work.
    pub(crate) async fn start(&self, engines: &mut DhtEngineSet) -> Result<()> {
        let options = self.options;
        let mut unusable = None;
        let mut tried_again = false;
        for (use_ipv6, enabled) in [(false, options.enable_dht), (true, options.enable_dht6)] {
            let family_present = if use_ipv6 {
                engines.ipv6().is_some()
            } else {
                engines.ipv4().is_some()
            };
            if !enabled
                || family_present
                || engines.attach_global_if_present(self.registry, self.gid, use_ipv6)
            {
                continue;
            }
            match self.start_family(engines, use_ipv6).await {
                Ok(()) => info!(ipv6 = use_ipv6, "DHT family engine ready"),
                Err(StartError::Unusable(error)) => {
                    info!(ipv6 = use_ipv6, %error, "DHT family cannot be used");
                    unusable.get_or_insert(error);
                }
                Err(StartError::Socket(error)) => {
                    warn!(ipv6 = use_ipv6, %error, "DHT family engine start failed");
                    tried_again = true;
                }
            }
        }
        match unusable {
            Some(error) if engines.is_empty() && !tried_again => Err(error),
            _ => Ok(()),
        }
    }

    async fn start_family(
        &self,
        engines: &mut DhtEngineSet,
        use_ipv6: bool,
    ) -> std::result::Result<(), StartError> {
        let dht_options = self
            .registry
            .map(|registry| {
                registry
                    .read()
                    .unwrap_or_else(std::sync::PoisonError::into_inner)
                    .global_dht_options()
            })
            .unwrap_or_else(|| Arc::new(DhtEngineOptions::default()));
        let config = build_dht_engine_config_for_family_with_dns_cache(
            &dht_options,
            self.outbound_network_policy,
            self.dns_cache,
            use_ipv6,
        )
        .await
        .map_err(StartError::Unusable)?
        .ok_or_else(|| {
            StartError::Unusable(Aria2Error::Fatal(FatalError::Config(
                "no outbound source address for DHT".into(),
            )))
        })?;
        engines
            .start_or_join(
                self.registry,
                self.gid,
                config,
                dht_options.protocol_peer_storage_config(),
            )
            .await
            .map_err(StartError::Socket)
    }
}

enum StartError {
    /// The options or the network policy leave this family out.
    Unusable(Aria2Error),
    /// The next lookup tries again.
    Socket(std::io::Error),
}
