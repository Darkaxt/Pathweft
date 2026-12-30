//! Resolve magnet metadata from exact sources, trackers, DHT, and BEP 9 peers.

use super::discovery::DhtSearch;
use super::{MAX_MAGNET_METADATA_PEERS_PER_SOURCE, MagnetDownloadCommand};
use crate::engine::bittorrent::dht::starter::DhtStarter;
use crate::engine::bittorrent::magnet::metadata_exchange::MetadataExchangeConfig;
use crate::engine::bittorrent::magnet::metadata_swarm::{
    MetadataDialer, MetadataPeerSwarm, MetadataSource,
};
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
use futures::stream::{FuturesUnordered, StreamExt};
use std::collections::HashMap;
use std::net::SocketAddr;
use std::sync::{Arc, RwLock};
use std::time::Duration;
use tracing::{info, warn};

impl MagnetDownloadCommand {
    fn metadata_exchange_config(options: &DownloadOptions) -> MetadataExchangeConfig {
        MetadataExchangeConfig {
            max_peers_to_try: MAX_MAGNET_METADATA_PEERS_PER_SOURCE,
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
                        warn!(source = %crate::session::session_entry::uri_for_log(&source), "Magnet exact-source file URL has no local path");
                        continue;
                    }
                };
                match tokio::fs::read(&path).await {
                    Ok(body) => body,
                    Err(error) => {
                        warn!(source = %crate::session::session_entry::uri_for_log(&source), path = %path.display(), %error, "Magnet exact-source file read failed");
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
                        warn!(source = %crate::session::session_entry::uri_for_log(&source), error = %crate::session::session_entry::text_for_log(&error), "Magnet exact-source request failed");
                        continue;
                    }
                };
                if !response.status().is_success() {
                    warn!(
                        source = %crate::session::session_entry::uri_for_log(&source),
                        status = %response.status(),
                        "Magnet exact-source request returned an error status"
                    );
                    continue;
                }

                match response.bytes().await {
                    Ok(body) => body.to_vec(),
                    Err(error) => {
                        warn!(source = %crate::session::session_entry::uri_for_log(&source), error = %crate::session::session_entry::text_for_log(&error), "Magnet exact-source response read failed");
                        continue;
                    }
                }
            };
            match Self::metadata_matches_magnet(magnet, &body) {
                Ok(()) => {
                    info!(source = %crate::session::session_entry::uri_for_log(&source), bytes = body.len(), "Loaded magnet metadata from exact source");
                    return Some(body);
                }
                Err(error) => {
                    warn!(source = %crate::session::session_entry::uri_for_log(&source), %error, "Ignoring exact-source metadata with mismatched info-hash");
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

        let metadata = self.ask_for_metadata(magnet, &options).await?;
        self.initial_peer_swarm = self
            .metadata_swarm
            .take()
            .map(MetadataPeerSwarm::into_swarm);
        Ok(metadata)
    }

    /// Every tracker and DHT keep to their own time, and the peers they name join those that are being asked: none of
    /// them waits for another (#818, #819).
    async fn ask_for_metadata(
        &mut self,
        magnet: &MagnetLink,
        options: &DownloadOptions,
    ) -> Result<Vec<u8>> {
        let peer_id = self.local_peer_id;
        let gid = self.group.recover().gid().value();
        let mut trackers = self
            .magnet_tracker_announcers(magnet, options)
            .into_iter()
            .enumerate()
            .map(|(number, announcer)| ask_tracker(number, announcer, magnet, peer_id))
            .collect::<FuturesUnordered<_>>();
        let swarm =
            self.metadata_swarm
                .insert(MetadataPeerSwarm::new(Self::metadata_exchange_config(
                    options,
                )));
        let mut lookups = FuturesUnordered::new();
        if options.enable_dht || options.enable_dht6 {
            let starter = DhtStarter {
                gid,
                registry: self.bt_registry.as_ref(),
                outbound_network_policy: &self.outbound_network_policy,
                dns_cache: &self.dns_cache,
                options,
            };
            let search = DhtSearch::new(&mut self.dht_engines, starter);
            lookups.push(search.next(magnet.info_hash));
        }
        let dialer = MetadataDialer {
            info_hash: magnet.info_hash,
            local_peer_id: peer_id,
            options,
            outbound_network_policy: &self.outbound_network_policy,
        };
        let matches = |metadata: &[u8]| {
            aria2_protocol::bittorrent::torrent::metainfo::normalize_magnet_metadata(
                metadata,
                &magnet.trackers,
            )
            .and_then(|torrent| Self::metadata_matches_magnet(magnet, &torrent))
            .is_ok()
        };
        // When each peer was asked last.
        let mut asked = HashMap::new();
        let mut turn = 0u64;
        let mut dht_error = None;
        loop {
            if trackers.is_empty() && lookups.is_empty() && swarm.is_idle() {
                return Err(dht_error.unwrap_or_else(|| {
                    Aria2Error::Recoverable(RecoverableError::TemporaryNetworkFailure {
                        message: "No peers found via trackers or DHT".to_string(),
                    })
                }));
            }
            let (kind, number, mut peers) = tokio::select! {
                Some((number, announcer, peers)) = trackers.next(), if !trackers.is_empty() => {
                    if announcer.next_default_announce_delay().is_some() {
                        trackers.push(ask_tracker(number, announcer, magnet, peer_id));
                    }
                    (BtPeerSource::Tracker, number, peers)
                }
                Some((search, found)) = lookups.next(), if !lookups.is_empty() => match found {
                    Ok(peers) => {
                        swarm.set_dht_engines(search.engines.clone());
                        lookups.push(search.next(magnet.info_hash));
                        (BtPeerSource::Dht, 0, peers)
                    }
                    // That is no reason to give up the trackers; without them it is why the search ends.
                    Err(error) => {
                        warn!(%error, "Magnet: DHT cannot be used");
                        dht_error = Some(error);
                        continue;
                    }
                },
                found = swarm.step(&matches) => match found {
                    Ok(Some(metadata)) => return Ok(metadata),
                    Ok(None) => continue,
                    Err(error) => return Err(Aria2Error::DownloadFailed(error.to_string())),
                },
            };
            // Of a long list only some are asked at a time: those that were not asked for the longest time.
            peers.sort_by_key(|peer| asked.get(peer).copied());
            let dialed = swarm.ask(MetadataSource { kind, number }, peers, &dialer);
            info!(count = dialed.len(), source = ?kind, "Magnet: asking more peers for the description");
            turn += 1;
            asked.extend(dialed.into_iter().map(|peer| (peer, turn)));
        }
    }
}

async fn ask_tracker(
    number: usize,
    announcer: TrackerAnnouncer,
    magnet: &MagnetLink,
    peer_id: [u8; 20],
) -> (usize, TrackerAnnouncer, Vec<SocketAddr>) {
    let (announcer, peers) =
        MagnetDownloadCommand::next_tracker_answer(announcer, magnet, peer_id).await;
    (number, announcer, peers)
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
            MAX_MAGNET_METADATA_PEERS_PER_SOURCE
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
