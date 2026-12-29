use std::sync::Arc;
use std::sync::atomic::{AtomicU64, Ordering};

use crate::engine::bittorrent::peer::connection::BtPeerConn;

use super::PieceLoopAction;

pub(super) enum NoPeerWaitEvent {
    Peer(super::super::peer_events::PeerWaitEvent),
    PeerDial(Option<std::result::Result<Vec<BtPeerConn>, tokio::task::JoinError>>),
    WebSeed(WebSeedTaskCompletion),
    UriChanged,
    SelectionChanged,
    TrackersChanged,
}

type WebSeedTaskCompletion = Option<
    std::result::Result<(u32, std::result::Result<Vec<u8>, String>), tokio::task::JoinError>,
>;

pub(super) enum PieceDownloadWait {
    Completed(Vec<(usize, PieceLoopAction)>),
    Incoming(Option<Box<crate::engine::bittorrent::peer::listener::IncomingPeer>>),
    PeerDial(Option<std::result::Result<Vec<BtPeerConn>, tokio::task::JoinError>>),
    SelectionChanged,
    TrackersChanged,
    StopTimeout,
}

pub(super) async fn wait_for_incoming_peer(
    receiver: Option<crate::engine::bittorrent::peer::listener::IncomingPeerReceiver>,
) -> Option<crate::engine::bittorrent::peer::listener::IncomingPeer> {
    match receiver {
        Some(receiver) => receiver.lock().await.recv().await,
        None => std::future::pending().await,
    }
}

pub(super) async fn wait_for_generation(
    generation: Arc<AtomicU64>,
    notifier: Arc<tokio::sync::Notify>,
    observed: u64,
) {
    loop {
        let notified = notifier.notified();
        if generation.load(Ordering::Acquire) != observed {
            return;
        }
        notified.await;
    }
}
