use std::sync::{Arc, RwLock};

use crate::engine::bittorrent::peer::connection::BtPeerConn;
use crate::request::request_group::RequestGroup;
use crate::util::rwlock_ext::RwLockRecover;

pub(super) enum NoPeerWaitEvent {
    Peer(super::super::peer_events::PeerWaitEvent),
    PeerDial(Option<std::result::Result<Vec<BtPeerConn>, tokio::task::JoinError>>),
    WebSeed(WebSeedTaskCompletion),
    UriChanged,
    LiveChange,
}

type WebSeedTaskCompletion = Option<
    std::result::Result<(u32, std::result::Result<Vec<u8>, String>), tokio::task::JoinError>,
>;

/// What the loop has to let in while pieces are being fetched.
pub(super) enum PeerArrival {
    Incoming(Option<Box<crate::engine::bittorrent::peer::listener::IncomingPeer>>),
    PeerDial(Option<std::result::Result<Vec<BtPeerConn>, tokio::task::JoinError>>),
    LiveChange,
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

/// What of a running torrent the loop has seen: its choice of files and the trackers that others brought.
#[derive(Clone, Copy, PartialEq, Eq)]
pub(super) struct SeenChanges {
    pub(super) selection: u64,
    pub(super) trackers: u64,
}

impl SeenChanges {
    pub(super) fn now(group: &RwLock<RequestGroup>) -> Self {
        let group = group.recover();
        Self {
            selection: group.bt_selection_generation(),
            trackers: group.bt_trackers_generation(),
        }
    }
}

pub(super) async fn wait_for_live_change(group: Arc<RwLock<RequestGroup>>, seen: SeenChanges) {
    let (selection, trackers) = {
        let group = group.recover();
        (group.bt_selection_notifier(), group.bt_trackers_notifier())
    };
    loop {
        let selection = selection.notified();
        let trackers = trackers.notified();
        if SeenChanges::now(&group) != seen {
            return;
        }
        tokio::select! {
            _ = selection => {}
            _ = trackers => {}
        }
    }
}
