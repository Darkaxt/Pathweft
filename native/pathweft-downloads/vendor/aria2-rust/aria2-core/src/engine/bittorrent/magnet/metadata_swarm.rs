//! Actor-owned BEP 9 metadata bootstrap, retained for payload downloading.

use std::collections::{HashMap, HashSet};
use std::net::SocketAddr;
use std::sync::Arc;
use std::time::{Duration, Instant};

use aria2_protocol::bittorrent::message::extension::{MetadataCollector, UtMetadataMessage};
use aria2_protocol::bittorrent::peer::connection::PeerAddr;
use tokio::sync::mpsc::error::TrySendError;
use tokio::task::JoinSet;

use crate::engine::bittorrent::dht::engine_set::DhtEngineSet;
use crate::engine::bittorrent::magnet::metadata_exchange::{
    METADATA_MAX_SIZE, MetadataExchangeConfig, MetadataExchangeError,
};
use crate::engine::bittorrent::magnet::peer_turns::WrongGivers;
use crate::engine::bittorrent::peer::connection::{BtPeerConn, PeerActorId};
use crate::engine::bittorrent::peer::interaction::{BtPeerConnectionOptions, BtPeerInteraction};
use crate::engine::bittorrent::peer::message_handler::{PeerCommand, PeerEvent, PeerSwarm};
use crate::network::OutboundNetworkPolicy;
use crate::request::request_group::{BtPeerSource, DownloadOptions};

const MAX_METADATA_INFLIGHT_PER_PEER: usize = 4;

/// Who named a peer: each tracker counts for itself.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(crate) struct MetadataSource {
    pub(crate) kind: BtPeerSource,
    pub(crate) number: usize,
}

/// What a connection to a peer needs.
pub(crate) struct MetadataDialer<'a> {
    pub(crate) info_hash: [u8; 20],
    pub(crate) local_peer_id: [u8; 20],
    pub(crate) options: &'a DownloadOptions,
    pub(crate) outbound_network_policy: &'a Arc<OutboundNetworkPolicy>,
}

/// The size of a description, and the peer when it has to give all of it alone.
type CollectionKey = (u32, Option<PeerActorId>);

struct MetadataPeer {
    endpoint: SocketAddr,
    source: MetadataSource,
    handshake_deadline: Option<Instant>,
    collection: Option<CollectionKey>,
    in_flight: HashMap<u32, Instant>,
    attempts: HashMap<u32, usize>,
    /// Nothing more is expected of it. It stays connected for the payload until its source answers again.
    done: bool,
}

struct Collection {
    collector: MetadataCollector,
    piece_count: u32,
    completed: HashSet<u32>,
    senders: HashSet<PeerActorId>,
}

/// Owns the metadata-phase swarm until it is handed to the payload session.
///
/// Peers can join at any time. Each is dialed and asked by itself, so that a silent one costs only itself.
pub(crate) struct MetadataPeerSwarm {
    swarm: PeerSwarm,
    dials: JoinSet<crate::error::Result<BtPeerConn>>,
    dialing: HashMap<tokio::task::Id, (SocketAddr, MetadataSource)>,
    dht_engines: DhtEngineSet,
    local_peer_id: [u8; 20],
    /// How many peers of one source are asked at a time.
    max_peers: usize,
    connect_timeout: Duration,
    state: MetadataExchangeState,
}

struct MetadataExchangeState {
    peers: HashMap<PeerActorId, MetadataPeer>,
    collections: HashMap<CollectionKey, Collection>,
    piece_size: u32,
    request_timeout: Duration,
    max_attempts: usize,
    /// How many peers were asked so far.
    asked: usize,
    wrong: WrongGivers,
    last_error: String,
}

enum Turn {
    Event(Option<PeerEvent>),
    Dialed(
        std::result::Result<
            (tokio::task::Id, crate::error::Result<BtPeerConn>),
            tokio::task::JoinError,
        >,
    ),
    Late,
}

impl MetadataPeerSwarm {
    pub(crate) fn new(config: MetadataExchangeConfig) -> Self {
        Self {
            swarm: PeerSwarm::new(128),
            dials: JoinSet::new(),
            dialing: HashMap::new(),
            dht_engines: DhtEngineSet::default(),
            local_peer_id: [0; 20],
            max_peers: config.max_peers_to_try,
            connect_timeout: config.connect_timeout,
            state: MetadataExchangeState {
                peers: HashMap::new(),
                collections: HashMap::new(),
                piece_size: config.piece_size,
                request_timeout: config.request_timeout,
                max_attempts: config.max_attempts.max(1),
                asked: 0,
                wrong: WrongGivers::default(),
                last_error: String::new(),
            },
        }
    }

    pub(crate) fn into_swarm(self) -> PeerSwarm {
        self.swarm
    }

    pub(crate) async fn shutdown(&mut self) {
        self.dials.shutdown().await;
        self.dialing.clear();
        self.swarm.shutdown_all().await;
    }

    /// The DHT nodes for the peers that connect from now on.
    pub(crate) fn set_dht_engines(&mut self, engines: DhtEngineSet) {
        self.dht_engines = engines;
    }

    /// Nobody is dialed or asked any more.
    pub(crate) fn is_idle(&self) -> bool {
        self.dials.is_empty() && self.state.peers.values().all(|peer| peer.done)
    }

    /// Dial the first of these peers that are not here yet, beside all others, as many as `source` still may have.
    /// Those it named before and that are done go first, so that they can be asked again; who gave a wrong description
    /// rests before that. Returns who is dialed.
    pub(crate) fn ask(
        &mut self,
        source: MetadataSource,
        peers: impl IntoIterator<Item = SocketAddr>,
        dialer: &MetadataDialer<'_>,
    ) -> Vec<SocketAddr> {
        for actor_id in self.state.remove_done(source) {
            self.swarm.mark_dead(actor_id);
        }
        self.swarm.drop_dead();
        self.local_peer_id = dialer.local_peer_id;
        let busy = self
            .dialing
            .values()
            .map(|(_, source)| source)
            .chain(self.state.peers.values().map(|peer| &peer.source))
            .filter(|other| **other == source)
            .count();

        let mut connection_options =
            BtPeerConnectionOptions::from_download_options(dialer.options, dialer.local_peer_id);
        // The previous metadata transport was TCP-only. Do not introduce a
        // transport change during this actor-lifecycle refactor.
        connection_options.enable_utp = false;
        connection_options.connection_timeout = self.connect_timeout;
        connection_options.dht_enabled = !self.dht_engines.is_empty();

        let mut dialed = Vec::new();
        for endpoint in peers {
            if busy + dialed.len() >= self.max_peers {
                break;
            }
            if self.state.wrong.rests(endpoint, Instant::now())
                || self.swarm.has_endpoint(endpoint)
                || self.dialing.values().any(|(known, _)| *known == endpoint)
            {
                continue;
            }
            let address = PeerAddr::new(&endpoint.ip().to_string(), endpoint.port());
            let info_hash = dialer.info_hash;
            let options = connection_options.clone();
            let policy = Arc::clone(dialer.outbound_network_policy);
            let task = self.dials.spawn(async move {
                BtPeerInteraction::connect_peer_ready(
                    &address, &info_hash, &options, 0, 0, 0, None, &policy,
                )
                .await
            });
            self.dialing.insert(task.id(), (endpoint, source));
            dialed.push(endpoint);
        }
        self.state.asked += dialed.len();
        dialed
    }

    /// Wait for one thing to happen. Gives the description when `matches` takes it. It can be dropped at any time.
    pub(crate) async fn step(
        &mut self,
        matches: impl Fn(&[u8]) -> bool,
    ) -> std::result::Result<Option<Vec<u8>>, MetadataExchangeError> {
        self.state.request_pieces(&self.swarm);
        let deadline = self.state.next_deadline();
        let turn = {
            let mut events = self.swarm.lease_event_receiver().ok_or_else(|| {
                MetadataExchangeError::IoError("peer event stream is unavailable".into())
            })?;
            let late = deadline.unwrap_or_else(Instant::now);
            tokio::select! {
                event = events.recv() => Turn::Event(event),
                Some(dialed) = self.dials.join_next_with_id(), if !self.dials.is_empty() => {
                    Turn::Dialed(dialed)
                }
                _ = tokio::time::sleep_until(late.into()), if deadline.is_some() => Turn::Late,
            }
        };
        match turn {
            Turn::Event(Some(event)) => self.state.apply_event(event),
            Turn::Event(None) => {
                return Err(MetadataExchangeError::IoError(
                    "peer event stream closed during metadata exchange".into(),
                ));
            }
            Turn::Dialed(Ok((id, Ok(connection)))) => self.admit(id, connection),
            Turn::Dialed(Ok((id, Err(error)))) => {
                self.dialing.remove(&id);
                self.state.last_error = format!("connection failed: {error}");
            }
            Turn::Dialed(Err(error)) => {
                self.dialing.remove(&error.id());
            }
            Turn::Late => self.state.expire_deadlines(Instant::now()),
        }
        Ok(self.state.take_match(matches))
    }

    /// Ask until `matches` takes a description or nobody is left.
    pub(crate) async fn fetch_metadata(
        &mut self,
        matches: impl Fn(&[u8]) -> bool,
    ) -> std::result::Result<Vec<u8>, MetadataExchangeError> {
        while !self.is_idle() {
            if let Some(metadata) = self.step(&matches).await? {
                return Ok(metadata);
            }
        }
        Err(self.state.failure())
    }

    fn admit(&mut self, dial: tokio::task::Id, mut connection: BtPeerConn) {
        let Some((endpoint, source)) = self.dialing.remove(&dial) else {
            return;
        };
        let known = |id| id == self.local_peer_id || self.swarm.has_peer_id(id);
        if connection.peer_id.is_none_or(known) {
            return;
        }
        connection.set_source(source.kind);
        let talks_extensions = connection.remote_supports_extended_messaging();
        let dht_engine = self.dht_engines.for_peer(endpoint);
        let Ok(actor_id) = self.swarm.spawn_metadata_peer(connection, dht_engine) else {
            return;
        };
        tracing::debug!(actor_id = actor_id.0, %endpoint, "Admitted peer actor for magnet metadata bootstrap");
        if !talks_extensions {
            self.state.last_error = "peer did not advertise BEP 10 extension messaging".into();
        }
        self.state.peers.insert(
            actor_id,
            MetadataPeer {
                endpoint,
                source,
                handshake_deadline: talks_extensions
                    .then(|| Instant::now() + self.state.request_timeout),
                collection: None,
                in_flight: HashMap::new(),
                attempts: HashMap::new(),
                done: !talks_extensions,
            },
        );
    }
}

impl MetadataExchangeState {
    /// Forget the peers of `source` that are done, and the parts of descriptions that nobody here can complete.
    fn remove_done(&mut self, source: MetadataSource) -> Vec<PeerActorId> {
        let gone = self
            .peers
            .iter()
            .filter(|(_, peer)| peer.done && peer.source == source)
            .map(|(actor_id, _)| *actor_id)
            .collect::<Vec<_>>();
        for actor_id in &gone {
            self.peers.remove(actor_id);
        }
        let peers = &self.peers;
        self.collections
            .retain(|key, _| peers.values().any(|peer| peer.collection == Some(*key)));
        gone
    }

    /// Give every peer something to do. The pieces that fewest others were asked for come first; a piece that is on its
    /// way from one peer is asked of the next too when nothing else is left, as that one may be silent.
    fn request_pieces(&mut self, swarm: &PeerSwarm) {
        let mut asked = HashMap::<(CollectionKey, u32), usize>::new();
        for peer in self.peers.values().filter(|peer| !peer.done) {
            for piece in peer.in_flight.keys() {
                if let Some(key) = peer.collection {
                    *asked.entry((key, *piece)).or_default() += 1;
                }
            }
        }
        let mut disconnected = Vec::new();
        for (actor_id, peer) in self.peers.iter_mut().filter(|(_, peer)| !peer.done) {
            let Some(key) = peer.collection else {
                continue;
            };
            let Some(collection) = self.collections.get(&key) else {
                continue;
            };
            while peer.in_flight.len() < MAX_METADATA_INFLIGHT_PER_PEER {
                let next = (0..collection.piece_count)
                    .filter(|piece| {
                        !collection.completed.contains(piece) && !peer.in_flight.contains_key(piece)
                    })
                    .min_by_key(|piece| asked.get(&(key, *piece)).copied().unwrap_or_default());
                let Some(piece) = next else {
                    break;
                };
                // A full mailbox is that of a peer that takes nothing: its request runs out like any other.
                if let Err(TrySendError::Closed(_)) =
                    swarm.try_send_to(*actor_id, PeerCommand::RequestMetadata { piece })
                {
                    disconnected.push(*actor_id);
                    break;
                }
                *asked.entry((key, piece)).or_default() += 1;
                peer.in_flight
                    .insert(piece, Instant::now() + self.request_timeout);
            }
        }
        for actor_id in disconnected {
            self.disconnect_actor(actor_id);
        }
    }

    fn next_deadline(&self) -> Option<Instant> {
        self.peers
            .values()
            .filter(|peer| !peer.done)
            .flat_map(|peer| {
                peer.handshake_deadline
                    .iter()
                    .chain(peer.in_flight.values())
            })
            .min()
            .copied()
    }

    fn expire_deadlines(&mut self, now: Instant) {
        let mut expired = Vec::new();
        for (actor_id, peer) in &mut self.peers {
            if peer
                .handshake_deadline
                .is_some_and(|deadline| deadline <= now)
            {
                // It is heard again when the handshake comes after all.
                peer.handshake_deadline = None;
                peer.done = true;
            }
            for (piece, deadline) in &peer.in_flight {
                if *deadline <= now {
                    expired.push((*actor_id, *piece));
                }
            }
        }
        for (actor_id, piece) in expired {
            self.fail_piece(actor_id, piece, "ut_metadata request timed out");
        }
    }

    fn apply_event(&mut self, event: PeerEvent) {
        match event {
            PeerEvent::ExtensionHandshakeReceived {
                actor_id,
                ut_metadata_id,
                metadata_size,
                ..
            } => self.accept_extension_handshake(actor_id, ut_metadata_id, metadata_size),
            PeerEvent::MetadataMessage { actor_id, message } => {
                self.accept_metadata_message(actor_id, message)
            }
            PeerEvent::Disconnected { actor_id } | PeerEvent::GracefulDisconnected { actor_id } => {
                self.disconnect_actor(actor_id)
            }
            _ => {}
        }
    }

    fn accept_extension_handshake(
        &mut self,
        actor_id: PeerActorId,
        ut_metadata_id: Option<u8>,
        metadata_size: Option<u32>,
    ) {
        let Some(peer) = self.peers.get_mut(&actor_id) else {
            return;
        };
        peer.handshake_deadline = None;
        if ut_metadata_id.is_none_or(|id| id == 0) {
            peer.done = true;
            peer.in_flight.clear();
            self.last_error = "peer does not support ut_metadata".to_owned();
            return;
        }
        if peer.collection.is_some() {
            // Its first size counts; who is done stays so.
            return;
        }
        let size = metadata_size.filter(|size| *size > 0 && u64::from(*size) <= METADATA_MAX_SIZE);
        peer.done = size.is_none();
        if let Some(size) = size {
            self.collect((size, None), actor_id);
        }
    }

    /// Let the peer give its part of this description.
    fn collect(&mut self, key: CollectionKey, actor_id: PeerActorId) {
        let Ok(collector) = MetadataCollector::new(u64::from(key.0), self.piece_size) else {
            return;
        };
        self.collections.entry(key).or_insert_with(|| Collection {
            collector,
            piece_count: key.0.div_ceil(self.piece_size),
            completed: HashSet::new(),
            senders: HashSet::new(),
        });
        if let Some(peer) = self.peers.get_mut(&actor_id) {
            peer.collection = Some(key);
        }
    }

    fn accept_metadata_message(&mut self, actor_id: PeerActorId, message: UtMetadataMessage) {
        match message {
            UtMetadataMessage::Data {
                piece,
                data,
                total_size,
            } => {
                let Some(peer) = self.peers.get_mut(&actor_id) else {
                    return;
                };
                if peer.done || peer.in_flight.remove(&piece).is_none() {
                    return;
                }
                let Some((key, collection)) = peer
                    .collection
                    .and_then(|key| Some((key, self.collections.get_mut(&key)?)))
                else {
                    return;
                };
                if collection.completed.contains(&piece) {
                    return;
                }
                if key.0 == total_size && collection.collector.add_piece(piece, &data) {
                    collection.completed.insert(piece);
                    collection.senders.insert(actor_id);
                } else {
                    self.fail_piece(actor_id, piece, "invalid ut_metadata data piece");
                }
            }
            UtMetadataMessage::Reject { piece } => {
                let asked = self
                    .peers
                    .get(&actor_id)
                    .is_some_and(|peer| peer.in_flight.contains_key(&piece));
                if asked {
                    self.fail_piece(actor_id, piece, "peer rejected ut_metadata piece");
                }
            }
            UtMetadataMessage::Request { .. } => {}
        }
    }

    /// A peer that fails too often with a piece is done.
    fn fail_piece(&mut self, actor_id: PeerActorId, piece: u32, reason: &str) {
        self.last_error = reason.to_owned();
        let Some(peer) = self.peers.get_mut(&actor_id) else {
            return;
        };
        peer.in_flight.remove(&piece);
        let attempts = peer.attempts.entry(piece).or_default();
        *attempts += 1;
        if *attempts >= self.max_attempts {
            peer.done = true;
            peer.in_flight.clear();
        }
    }

    fn disconnect_actor(&mut self, actor_id: PeerActorId) {
        if self.peers.remove(&actor_id).is_some() {
            self.last_error = "peer disconnected during metadata exchange".to_owned();
        }
    }

    /// The complete description that `matches` takes. Who gave a wrong one is done; when several gave parts of it, each of
    /// them has to give all of it alone, as only one may have been wrong.
    fn take_match(&mut self, matches: impl Fn(&[u8]) -> bool) -> Option<Vec<u8>> {
        let key = self
            .collections
            .iter()
            .find(|(_, collection)| collection.collector.is_complete())
            .map(|(key, _)| *key)?;
        let collection = self.collections.remove(&key)?;
        let metadata = collection.collector.into_bytes()?;
        if matches(&metadata) {
            return Some(metadata);
        }
        self.last_error = "the description does not match the magnet".to_owned();
        let single = collection.senders.len() == 1;
        for actor_id in collection.senders {
            let Some(peer) = self.peers.get_mut(&actor_id) else {
                continue;
            };
            if single {
                self.wrong.note(peer.endpoint, Instant::now());
                peer.done = true;
                peer.in_flight.clear();
            } else if !peer.done {
                self.collect((key.0, Some(actor_id)), actor_id);
            }
        }
        // The others start again together.
        let others = self
            .peers
            .iter()
            .filter(|(_, peer)| !peer.done && peer.collection == Some(key))
            .map(|(actor_id, _)| *actor_id)
            .collect::<Vec<_>>();
        for actor_id in others {
            self.collect(key, actor_id);
        }
        None
    }

    fn failure(&self) -> MetadataExchangeError {
        let part = |(key, collection): (&CollectionKey, &Collection)| {
            let size = u64::from(key.0);
            let piece_size = u64::from(self.piece_size);
            let length = |piece: &u32| (size - u64::from(*piece) * piece_size).min(piece_size);
            (collection.completed.iter().map(length).sum::<u64>(), size)
        };
        if self.asked == 0 {
            return MetadataExchangeError::NoPeersAvailable;
        }
        match self.collections.iter().map(part).max() {
            Some((received, expected)) => {
                MetadataExchangeError::IncompleteMetadata { expected, received }
            }
            None => MetadataExchangeError::AllPeersFailed {
                attempts: self.asked,
                last_error: self.last_error.clone(),
            },
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    const TOLD_BY: MetadataSource = MetadataSource {
        kind: BtPeerSource::Tracker,
        number: 0,
    };

    fn state(peers: &[u64]) -> MetadataExchangeState {
        let config = MetadataExchangeConfig {
            piece_size: 4,
            ..MetadataExchangeConfig::default()
        };
        let mut state = MetadataPeerSwarm::new(config).state;
        for id in peers {
            let peer = MetadataPeer {
                endpoint: SocketAddr::from(([127, 0, 0, 1], *id as u16)),
                source: TOLD_BY,
                handshake_deadline: None,
                collection: None,
                in_flight: HashMap::new(),
                attempts: HashMap::new(),
                done: false,
            };
            state.peers.insert(PeerActorId(*id), peer);
            state.accept_extension_handshake(PeerActorId(*id), Some(3), Some(8));
        }
        state
    }

    fn give(state: &mut MetadataExchangeState, id: u64, piece: u32, data: &[u8]) {
        let peer = state.peers.get_mut(&PeerActorId(id)).unwrap();
        peer.in_flight.insert(piece, Instant::now());
        let message = UtMetadataMessage::Data {
            piece,
            total_size: 8,
            data: data.to_vec(),
        };
        state.accept_metadata_message(PeerActorId(id), message);
    }

    #[test]
    fn a_wrong_part_does_not_shut_out_who_gave_a_right_one() {
        let mut state = state(&[1, 2]);
        let matches = |metadata: &[u8]| metadata == b"rightone";
        give(&mut state, 1, 0, b"liar");
        give(&mut state, 2, 1, b"tone");
        assert_eq!(state.take_match(matches), None);

        give(&mut state, 1, 0, b"liar");
        give(&mut state, 1, 1, b"tone");
        assert_eq!(state.take_match(matches), None);
        assert!(state.peers[&PeerActorId(1)].done);
        assert!(!state.peers[&PeerActorId(2)].done);
        let rests = |id| {
            state
                .wrong
                .rests(state.peers[&PeerActorId(id)].endpoint, Instant::now())
        };
        assert!(rests(1) && !rests(2));

        give(&mut state, 2, 0, b"righ");
        give(&mut state, 2, 1, b"tone");
        assert_eq!(state.take_match(matches), Some(b"rightone".to_vec()));
        assert_eq!(state.remove_done(TOLD_BY), [PeerActorId(1)]);
    }

    #[test]
    fn a_peer_that_answers_nothing_is_done_after_its_attempts() {
        let mut state = state(&[1]);
        for _ in 0..state.max_attempts {
            assert!(!state.peers[&PeerActorId(1)].done);
            let peer = state.peers.get_mut(&PeerActorId(1)).unwrap();
            peer.in_flight.insert(0, Instant::now());
            state.expire_deadlines(Instant::now());
        }
        assert!(state.peers[&PeerActorId(1)].done);
        assert_eq!(state.next_deadline(), None);
    }
}
