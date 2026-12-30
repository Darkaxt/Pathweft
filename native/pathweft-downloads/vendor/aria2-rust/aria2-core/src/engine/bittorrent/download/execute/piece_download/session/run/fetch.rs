use std::sync::Arc;

use crate::error::Result;

use super::super::live_selection::PieceQueues;
use super::super::peer_dials::{PeerDialConfig, PeerDialQueue};
use super::super::wait::{
    PeerArrival, SeenChanges, wait_for_incoming_peer, wait_for_live_change, wait_for_stop_timeout,
};
use super::super::{PieceDownloadSession, PieceLoopAction};

impl PieceDownloadSession<'_> {
    /// Fetch these pieces and let in the peers and the files that come meanwhile; the open requests stay open.
    /// `None` when the stop timeout is over, or when a piece of them is not wanted any more.
    pub(super) async fn fetch_pieces(
        &mut self,
        pieces: &[usize],
        peer_dials: &mut PeerDialQueue,
        peer_dial_config: &PeerDialConfig,
        mut queues: PieceQueues<'_>,
        seen: &mut SeenChanges,
    ) -> Result<Option<Vec<(usize, PieceLoopAction)>>> {
        let group = Arc::clone(&self.command.group);
        let mut transfer = self.begin_transfer(pieces).await?;
        loop {
            let pause = tokio::sync::Notify::new();
            let incoming_receiver = self.command.incoming_peers.clone();
            let stop_deadline = self.stop_timeout.deadline();
            let mut arrival = None;
            let step = {
                let step = self.continue_transfer(&mut transfer, &pause);
                tokio::pin!(step);
                loop {
                    tokio::select! {
                        step = &mut step => break Some(step?),
                        incoming = wait_for_incoming_peer(incoming_receiver.clone()), if arrival.is_none() => {
                            arrival = Some(PeerArrival::Incoming(incoming.map(Box::new)));
                            pause.notify_one();
                        }
                        joined = peer_dials.join_next(), if arrival.is_none() && peer_dials.has_active_batch() => {
                            arrival = Some(PeerArrival::PeerDial(joined));
                            pause.notify_one();
                        }
                        _ = wait_for_live_change(Arc::clone(&group), *seen), if arrival.is_none() => {
                            arrival = Some(PeerArrival::LiveChange);
                            pause.notify_one();
                        }
                        _ = wait_for_stop_timeout(stop_deadline) => break None,
                    }
                }
            };
            match arrival {
                Some(PeerArrival::Incoming(Some(incoming))) => {
                    let context = self.peer_actor_admission_context();
                    self.command
                        .admit_incoming_peer_to_swarm(self.swarm, *incoming, &context);
                    self.announce_available_pieces().await;
                }
                Some(PeerArrival::Incoming(None)) => self.command.incoming_peers = None,
                Some(PeerArrival::PeerDial(Some(result))) => {
                    self.handle_peer_dial_batch_result(result).await;
                    self.start_next_peer_dial_batch(peer_dials, peer_dial_config);
                }
                Some(PeerArrival::LiveChange) if matches!(step, Some(None)) => {
                    self.apply_live_changes(seen, queues.again(), pieces)
                        .await?;
                    if pieces
                        .iter()
                        .any(|&piece| !self.piece_picker.is_allowed(piece as u32))
                    {
                        return Ok(None);
                    }
                }
                Some(PeerArrival::LiveChange | PeerArrival::PeerDial(None)) | None => {}
            }
            match step {
                Some(None) => {
                    self.update_dht_discovery(peer_dials, peer_dial_config)
                        .await;
                    transfer.resume_with(self.swarm);
                }
                Some(actions) => return Ok(actions),
                None => return Ok(None),
            }
        }
    }
}
