use crate::engine::bittorrent::peer::connection::BtPeerConn;

pub(super) enum NoPeerWaitEvent {
    Peer(super::super::peer_events::PeerWaitEvent),
    PeerDial(Option<std::result::Result<Vec<BtPeerConn>, tokio::task::JoinError>>),
    WebSeed(WebSeedTaskCompletion),
    UriChanged,
}

type WebSeedTaskCompletion = Option<
    std::result::Result<(u32, std::result::Result<Vec<u8>, String>), tokio::task::JoinError>,
>;

/// What the loop has to let in while pieces are being fetched.
pub(super) enum PeerArrival {
    Incoming(Option<Box<crate::engine::bittorrent::peer::listener::IncomingPeer>>),
    PeerDial(Option<std::result::Result<Vec<BtPeerConn>, tokio::task::JoinError>>),
}

pub(super) async fn wait_for_incoming_peer(
    receiver: Option<crate::engine::bittorrent::peer::listener::IncomingPeerReceiver>,
) -> Option<crate::engine::bittorrent::peer::listener::IncomingPeer> {
    match receiver {
        Some(receiver) => receiver.lock().await.recv().await,
        None => std::future::pending().await,
    }
}

pub(super) async fn wait_for_stop_timeout(deadline: Option<std::time::Instant>) {
    match deadline {
        Some(deadline) => tokio::time::sleep_until(deadline.into()).await,
        None => std::future::pending().await,
    }
}
