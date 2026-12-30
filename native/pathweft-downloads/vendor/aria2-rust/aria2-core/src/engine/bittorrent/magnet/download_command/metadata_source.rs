//! Resolve magnet metadata from exact sources, trackers, DHT, and BEP 9 peers.

use super::{MAX_MAGNET_METADATA_PEERS_PER_SOURCE, MagnetDownloadCommand};
use crate::engine::bittorrent::download::execute::DhtPeriodicLookup;
use crate::engine::bittorrent::magnet::metadata_exchange::MetadataExchangeConfig;
use crate::engine::bittorrent::magnet::metadata_swarm::MetadataPeerSwarm;
use crate::engine::bittorrent::tracker::communication::TrackerAnnouncer;
use crate::engine::http::client_config::{ProxyTarget, add_reqwest_proxy};
use crate::error::{Aria2Error, RecoverableError, Result};
use crate::http::client_identity::ClientTlsConfig;
use crate::request::request_group::{
    BtPeerSource, DownloadOptions, DownloadResultCode, HaltReason, RequestGroup,
};
use crate::util::rwlock_ext::RwLockRecover;
use aria2_protocol::bittorrent::magnet::MagnetLink;
use aria2_protocol::proxy::{ProxyProtocol, ProxyUrl};
use std::collections::HashSet;
use std::net::SocketAddr;
use std::sync::{Arc, RwLock};
use std::time::Duration;
use tracing::{info, warn};

const FIRST_DHT_ATTEMPTS: usize = 4;

impl MagnetDownloadCommand {
    fn metadata_exchange_config(options: &DownloadOptions) -> MetadataExchangeConfig {
        MetadataExchangeConfig {
            max_peers_to_try: MAX_MAGNET_METADATA_PEERS_PER_SOURCE * 2,
            connect_timeout: Duration::from_secs(options.peer_connection_timeout.max(1)),
            request_timeout: Duration::from_secs(options.bt_request_timeout.max(1)),
            ..MetadataExchangeConfig::default()
        }
    }

    pub(super) async fn fetch_magnet_exact_source(
        &self,
        magnet: &aria2_protocol::bittorrent::magnet::MagnetLink,
        options: &DownloadOptions,
    ) -> Option<Vec<u8>> {
        let sources = magnet.exact_sources.iter().filter_map(|source| {
            let url = reqwest::Url::parse(source).ok()?;
            matches!(url.scheme(), "file" | "http" | "https").then_some((source, url))
        });
        let sources: Vec<_> = sources.collect();
        if sources.is_empty() {
            return None;
        }

        let request_timeout = options.timeout.unwrap_or(options.bt_tracker_timeout).max(1);
        let connect_timeout = options
            .connect_timeout
            .unwrap_or(options.bt_tracker_connect_timeout)
            .max(1);

        let client = if sources
            .iter()
            .any(|(_, url)| matches!(url.scheme(), "http" | "https"))
        {
            match self.build_magnet_exact_source_client(
                options,
                request_timeout,
                connect_timeout,
                &self.outbound_network_policy,
            ) {
                Ok(client) => Some(client),
                Err(error) => {
                    warn!(%error, "Magnet exact-source HTTP client creation failed");
                    None
                }
            }
        } else {
            None
        };

        for (source, url) in sources {
            let body = if url.scheme() == "file" {
                let path = match url.to_file_path() {
                    Ok(path) => path,
                    Err(()) => {
                        warn!(source = %source, "Magnet exact-source file URL has no local path");
                        continue;
                    }
                };
                match tokio::fs::read(&path).await {
                    Ok(body) => body,
                    Err(error) => {
                        warn!(source = %source, path = %path.display(), %error, "Magnet exact-source file read failed");
                        continue;
                    }
                }
            } else {
                let Some(client) = client.as_ref() else {
                    continue;
                };
                let response = match Self::request_magnet_exact_source(client, &url, options).await
                {
                    Ok(response) => response,
                    Err(error) => {
                        warn!(source = %source, %error, "Magnet exact-source request failed");
                        continue;
                    }
                };
                if !response.status().is_success() {
                    warn!(
                        source = %source,
                        status = %response.status(),
                        "Magnet exact-source request returned an error status"
                    );
                    continue;
                }

                match response.bytes().await {
                    Ok(body) => body.to_vec(),
                    Err(error) => {
                        warn!(source = %source, %error, "Magnet exact-source response read failed");
                        continue;
                    }
                }
            };
            match Self::metadata_matches_magnet(magnet, &body) {
                Ok(()) => {
                    info!(source = %source, bytes = body.len(), "Loaded magnet metadata from exact source");
                    return Some(body);
                }
                Err(error) => {
                    warn!(source = %source, %error, "Ignoring exact-source metadata with mismatched info-hash");
                }
            }
        }

        None
    }

    pub(super) fn build_magnet_exact_source_client(
        &self,
        options: &DownloadOptions,
        request_timeout: u64,
        connect_timeout: u64,
        policy: &crate::network::OutboundNetworkPolicy,
    ) -> std::result::Result<reqwest::Client, String> {
        crate::http::client_pool::ensure_rustls_provider();
        let mut builder = reqwest::Client::builder()
            .timeout(Duration::from_secs(request_timeout))
            .connect_timeout(Duration::from_secs(connect_timeout))
            .gzip(false)
            .user_agent(
                options
                    .http_user_agent()
                    .unwrap_or(crate::constants::USER_AGENT),
            )
            .redirect(reqwest::redirect::Policy::limited(5));
        if let Some(address) = policy.addresses().into_iter().next() {
            builder = builder.local_address(address);
        }
        builder = builder.dns_resolver(
            crate::dns::DnsResolver::new(Arc::clone(&self.dns_cache), options.async_dns)
                .reqwest_resolver(Arc::new(policy.clone())),
        );
        let no_proxy = options.no_proxy.as_deref();

        if let Some(proxy) = options
            .http_proxy
            .as_deref()
            .filter(|proxy| !proxy.is_empty())
        {
            builder = add_reqwest_proxy(
                builder,
                ProxyTarget::Http,
                proxy,
                options.proxy_credentials_for_scheme("http"),
                no_proxy,
            );
        }
        if let Some(proxy) = options
            .https_proxy
            .as_deref()
            .filter(|proxy| !proxy.is_empty())
        {
            builder = add_reqwest_proxy(
                builder,
                ProxyTarget::Https,
                proxy,
                options.proxy_credentials_for_scheme("https"),
                no_proxy,
            );
        }
        if let Some(proxy) = options
            .all_proxy
            .as_deref()
            .filter(|proxy| !proxy.is_empty())
            && matches!(
                ProxyUrl::parse(proxy).map(|parsed| parsed.protocol),
                Ok(ProxyProtocol::Http) | Ok(ProxyProtocol::Https)
            )
        {
            builder = add_reqwest_proxy(
                builder,
                ProxyTarget::All,
                proxy,
                options.proxy_credentials_for_scheme("all"),
                no_proxy,
            );
        }

        let tls = ClientTlsConfig::from_download_options(options);
        let builder = crate::http::client_identity::apply(builder, &tls)
            .map_err(|error| error.to_string())?;
        builder
            .build()
            .map_err(|error| format!("failed to build exact-source HTTP client: {error}"))
    }

    pub(super) async fn request_magnet_exact_source(
        client: &reqwest::Client,
        url: &reqwest::Url,
        options: &DownloadOptions,
    ) -> std::result::Result<reqwest::Response, String> {
        let auth_context = crate::engine::http::auth::from_options(options, url.scheme());
        let (mut auth_factory, auth_options) = (auth_context.factory, auth_context.options);
        let mut request = client.get(url.clone());
        if let Some(authorization) = auth_factory.resolve_basic_authorization(url, &auth_options) {
            request = request.header(reqwest::header::AUTHORIZATION, authorization);
        }
        let response = request.send().await.map_err(|error| error.to_string())?;
        if response.status() != reqwest::StatusCode::UNAUTHORIZED || !options.http_auth_challenge {
            return Ok(response);
        }

        let challenge_header = response
            .headers()
            .get(reqwest::header::WWW_AUTHENTICATE)
            .and_then(|value| value.to_str().ok())
            .map(str::to_owned);
        let scheme = challenge_header
            .as_deref()
            .and_then(crate::http::AuthScheme::from_header)
            .unwrap_or(crate::http::AuthScheme::Basic);
        let challenge = crate::http::HttpAuthChallenge {
            scheme: scheme.clone(),
            realm: challenge_header
                .as_deref()
                .map(crate::http::HttpSkipResponseHandler::extract_realm)
                .unwrap_or_default(),
            is_proxy: false,
            digest_challenge: if scheme == crate::http::AuthScheme::Digest {
                challenge_header.as_deref().and_then(|header| {
                    crate::http::digest_auth::DigestAuthChallenge::parse(header).ok()
                })
            } else {
                None
            },
        };
        let auth_result = crate::http::handle_auth_challenge(
            &challenge,
            &mut auth_factory,
            url,
            &auth_options,
            crate::http::request::HttpMethod::Get,
            false,
            1,
        );
        let crate::http::AuthChallengeResult::RetryWithAuth {
            authorization_header,
            is_proxy: false,
        } = auth_result
        else {
            return Ok(response);
        };

        client
            .get(url.clone())
            .header(reqwest::header::AUTHORIZATION, authorization_header)
            .send()
            .await
            .map_err(|error| error.to_string())
    }

    /// Look for the description until it is there, as aria2 does (#816). Only a stop ends it, `bt-stop-timeout`, or a
    /// magnet that has nowhere to look.
    pub(super) async fn fetch_magnet_metadata(&mut self, magnet: &MagnetLink) -> Result<Vec<u8>> {
        let group = Arc::clone(&self.group);
        let result = tokio::select! {
            result = self.look_for_metadata(magnet) => result,
            stopped = stopped(&group) => Err(stopped),
        };
        self.close_metadata_swarm().await;
        result
    }

    pub(super) async fn close_metadata_swarm(&mut self) {
        if let Some(mut swarm) = self.metadata_swarm.take() {
            swarm.shutdown().await;
        }
    }

    async fn look_for_metadata(&mut self, magnet: &MagnetLink) -> Result<Vec<u8>> {
        let options = self.group.recover().options().clone();

        // `xs` points to complete torrent metadata. Try it before starting
        // DHT so a magnet with a working exact source does not pay the DHT
        // bootstrap/lookup cost at all.
        if let Some(metadata) = self.fetch_magnet_exact_source(magnet, &options).await {
            return Ok(metadata);
        }

        let mut trackers = self.magnet_tracker_announcers(magnet, &options);
        // Later lookups keep the pace of a running torrent; only the first one tries several times at once.
        let uses_dht = options.enable_dht || options.enable_dht6;
        let mut dht = DhtPeriodicLookup::new();
        let mut dht_attempts = FIRST_DHT_ATTEMPTS;
        let mut asked = HashSet::new();
        loop {
            self.metadata_swarm = Some(MetadataPeerSwarm::new(Self::metadata_exchange_config(
                &options,
            )));

            // Tracker discovery is available even when DHT bootstrap is
            // blocked by NAT or a firewall, so its peers come first.
            let peers =
                Self::discover_magnet_tracker_peers(&mut trackers, magnet, &self.local_peer_id)
                    .await;
            let source = BtPeerSource::Tracker;
            if let Some(metadata) = self
                .ask_peers(magnet, &options, peers, source, &mut asked)
                .await
            {
                return Ok(metadata);
            }

            if uses_dht && dht.should_lookup(0) {
                dht.on_lookup_started();
                self.ensure_dht_engines(&options).await?;
                let peers = self
                    .discover_magnet_peers(&self.dht_engines, &magnet.info_hash, dht_attempts)
                    .await;
                dht_attempts = 1;
                dht.on_lookup_completed(0);
                let source = BtPeerSource::Dht;
                if let Some(metadata) = self
                    .ask_peers(magnet, &options, peers, source, &mut asked)
                    .await
                {
                    return Ok(metadata);
                }
            }
            self.close_metadata_swarm().await;

            let next = trackers
                .iter()
                .filter_map(TrackerAnnouncer::next_default_announce_delay)
                .chain(uses_dht.then(|| dht.next_lookup_delay(0)).flatten())
                .min();
            let Some(delay) = next else {
                return Err(Aria2Error::Recoverable(
                    RecoverableError::TemporaryNetworkFailure {
                        message: "No peers found via trackers or DHT".to_string(),
                    },
                ));
            };
            info!(
                seconds = delay.as_secs(),
                "Magnet: no description yet; looking again later"
            );
            tokio::time::sleep(delay).await;
        }
    }

    /// Ask these peers for the description. Those not asked before come first, as only some of a long list are asked at a time.
    async fn ask_peers(
        &mut self,
        magnet: &MagnetLink,
        options: &DownloadOptions,
        mut peers: Vec<SocketAddr>,
        source: BtPeerSource,
        asked: &mut HashSet<SocketAddr>,
    ) -> Option<Vec<u8>> {
        if peers.is_empty() {
            return None;
        }
        peers.sort_by_key(|peer| asked.contains(peer));
        peers.truncate(MAX_MAGNET_METADATA_PEERS_PER_SOURCE);
        asked.extend(peers.iter().copied());
        let peers = peers
            .into_iter()
            .map(|peer| (peer, source))
            .collect::<Vec<_>>();

        let swarm = self.metadata_swarm.as_mut()?;
        match swarm
            .add_peers(
                &peers,
                &magnet.info_hash,
                self.local_peer_id,
                options,
                &self.dht_engines,
                Arc::clone(&self.outbound_network_policy),
            )
            .await
        {
            Ok(count) => info!(count, ?source, "Magnet: peers admitted to metadata swarm"),
            Err(error) => {
                warn!(%error, ?source, "Magnet: peers could not join metadata swarm");
            }
        }
        let matches = |metadata: &[u8]| {
            aria2_protocol::bittorrent::torrent::metainfo::normalize_magnet_metadata(
                metadata,
                &magnet.trackers,
            )
            .and_then(|torrent| Self::metadata_matches_magnet(magnet, &torrent))
            .is_ok()
        };
        match swarm.fetch_metadata(matches).await {
            Ok(metadata) => {
                self.initial_peer_swarm = self
                    .metadata_swarm
                    .take()
                    .map(MetadataPeerSwarm::into_swarm);
                Some(metadata)
            }
            Err(error) => {
                warn!(%error, ?source, "Magnet: these peers gave no description");
                None
            }
        }
    }
}

/// Wait until the download has to end; `bt-stop-timeout` counts from the start of the search.
async fn stopped(group: &RwLock<RequestGroup>) -> Aria2Error {
    let started = tokio::time::Instant::now();
    let notifier = group.recover().lifecycle_notifier();
    loop {
        let changed = notifier.notified();
        tokio::pin!(changed);
        changed.as_mut().enable();
        let limit = {
            let group = group.recover();
            if group.must_stop() {
                // With this message a pause that was taken back meanwhile puts the download in the queue again.
                return Aria2Error::DownloadFailed("Download paused".into());
            }
            group.options().bt_stop_timeout.filter(|limit| *limit > 0)
        };
        let limit = limit.map(|limit| started + Duration::from_secs(limit));
        tokio::select! {
            _ = &mut changed => {}
            _ = tokio::time::sleep_until(limit.unwrap_or(started)), if limit.is_some() => {
                let group = group.recover();
                group.request_force_halt(HaltReason::Timeout);
                group.set_last_error(DownloadResultCode::TimeOut, "Download timed out");
                return Aria2Error::DownloadFailed("Download timed out".into());
            }
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn magnet_metadata_exchange_uses_bittorrent_timeouts() {
        let options = DownloadOptions {
            peer_connection_timeout: 23,
            bt_request_timeout: 47,
            ..DownloadOptions::default()
        };

        let config = MagnetDownloadCommand::metadata_exchange_config(&options);

        assert_eq!(config.connect_timeout, Duration::from_secs(23));
        assert_eq!(config.request_timeout, Duration::from_secs(47));
        assert_eq!(
            config.max_peers_to_try,
            MAX_MAGNET_METADATA_PEERS_PER_SOURCE * 2
        );
    }

    #[test]
    fn magnet_metadata_exchange_timeouts_are_never_zero() {
        let options = DownloadOptions {
            peer_connection_timeout: 0,
            bt_request_timeout: 0,
            ..DownloadOptions::default()
        };

        let config = MagnetDownloadCommand::metadata_exchange_config(&options);

        assert_eq!(config.connect_timeout, Duration::from_secs(1));
        assert_eq!(config.request_timeout, Duration::from_secs(1));
    }
}
