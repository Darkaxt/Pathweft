use std::collections::HashMap;
use std::sync::Arc;
use std::time::Duration;

use crate::engine::bittorrent::peer::message_handler::types::{
    ActorAwarePieceBatchEntry, ActorAwarePieceBatchResult, BLOCK_SIZE, PieceRequestPlan,
};
use crate::engine::bittorrent::peer::message_handler::{EndgamePiece, PeerSwarm, PieceBatch};
use crate::engine::bittorrent::piece::selector::BtPieceSelector;
use crate::error::{Aria2Error, Result};
use crate::util::rwlock_ext::RwLockRecover;
use tokio::time::Instant;
use tracing::info;

use super::super::super::checkpoint::sync_payload;
use super::lifecycle::{save_snapshot, sync_failed};
use super::piece_storage::{MultiFileWriteLimits, stage_received_block};
use super::{PieceDownloadSession, PieceLoopAction};

/// So long may the peers of a transfer be silent once others wait beside it for something to do.
const SILENCE_BEFORE_SHARING: Duration = Duration::from_secs(5);

/// Pieces that are being fetched. Their open requests live on while the loop lets new peers in.
pub(super) struct PieceTransfer {
    pieces: Vec<usize>,
    piece_lengths: HashMap<u32, u32>,
    blocks: BlockRequests,
    last_block: Instant,
    /// Peers joined that can only get what the first ones were not asked for.
    has_newcomers: bool,
    /// The loop had a turn; what changed meanwhile was not notified here.
    resumed: bool,
}

enum BlockRequests {
    Endgame(EndgamePiece),
    Normal(PieceBatch),
}

enum TransferStep {
    Finished(Result<ActorAwarePieceBatchResult>),
    Paused,
    GivenUp,
}

impl PieceTransfer {
    pub(super) fn resume_with(&mut self, swarm: &PeerSwarm) {
        self.resumed = true;
        match &mut self.blocks {
            BlockRequests::Endgame(piece) => {
                piece.add_joined_peers(swarm);
            }
            BlockRequests::Normal(batch) => {
                if batch.add_joined_peers(swarm) {
                    self.has_newcomers = true;
                    self.last_block = Instant::now();
                }
            }
        }
    }
}

impl PieceDownloadSession<'_> {
    pub(super) fn actual_piece_length(&self, next_piece_idx: usize) -> u32 {
        if self.meta.info.meta_version == Some(2) && !self.has_v1_piece_hashes {
            self.command
                .multi_file_layout
                .as_ref()
                .map(|layout| layout.content_bytes_in_piece(next_piece_idx as u32))
                .filter(|&length| length > 0)
                .map(|length| length as u32)
                .unwrap_or_else(|| {
                    self.piece_selector.calculate_piece_length(
                        next_piece_idx,
                        self.piece_length,
                        self.total_size,
                    )
                })
        } else if self.meta.info.meta_version == Some(2) {
            self.command
                .multi_file_layout
                .as_ref()
                .map(|layout| {
                    self.piece_selector.calculate_piece_length(
                        next_piece_idx,
                        self.piece_length,
                        layout.piece_space_size(),
                    )
                })
                .unwrap_or_else(|| {
                    self.piece_selector.calculate_piece_length(
                        next_piece_idx,
                        self.piece_length,
                        self.total_size,
                    )
                })
        } else {
            self.piece_selector.calculate_piece_length(
                next_piece_idx,
                self.piece_length,
                self.total_size,
            )
        }
    }

    pub(super) async fn begin_transfer(&mut self, pieces: &[usize]) -> Result<PieceTransfer> {
        self.swarm
            .set_wanted_pieces(Arc::from(self.piece_picker.missing_pieces_bitfield()));
        let mut plans = Vec::with_capacity(pieces.len());
        for &piece_index in pieces {
            let piece_length = self.actual_piece_length(piece_index);
            let resume_blocks = self
                .load_resumed_blocks(piece_index as u32, piece_length)
                .await?;
            plans.push(PieceRequestPlan {
                piece_index: piece_index as u32,
                piece_length,
                num_blocks: BtPieceSelector::calculate_num_blocks(piece_length, BLOCK_SIZE),
                resume_blocks,
            });
        }
        let piece_lengths = plans
            .iter()
            .map(|plan| (plan.piece_index, plan.piece_length))
            .collect::<HashMap<_, _>>();
        info!(
            ?pieces,
            peers = self.swarm.len(),
            endgame = self.endgame_state.is_endgame_active(),
            "[BT] Downloading pieces"
        );
        let blocks = if plans.len() == 1 && self.endgame_state.is_endgame_active() {
            let plan = plans.remove(0);
            BlockRequests::Endgame(EndgamePiece::new(self.swarm, plan, &mut self.endgame_state))
        } else {
            BlockRequests::Normal(PieceBatch::new(self.swarm, plans))
        };
        Ok(PieceTransfer {
            pieces: pieces.to_vec(),
            piece_lengths,
            blocks,
            last_block: Instant::now(),
            has_newcomers: false,
            resumed: false,
        })
    }

    /// Fetches until the pieces are done, or until `pause` or a finished DHT lookup asks for a turn of
    /// the loop (`None`). The transfer goes on with the next call; dropping it gives it up.
    pub(super) async fn continue_transfer(
        &mut self,
        transfer: &mut PieceTransfer,
        pause: &tokio::sync::Notify,
    ) -> Result<Option<Vec<(usize, PieceLoopAction)>>> {
        let result = match self.transfer_blocks(transfer, pause).await? {
            TransferStep::Finished(result) => result?,
            TransferStep::Paused => return Ok(None),
            TransferStep::GivenUp => {
                let halt_requested = {
                    let group = self.command.group.recover();
                    group.is_force_halt_requested() || group.is_halt_requested()
                };
                self.sync_checkpoint_payload().await?;
                self.save_checkpoint_snapshot().await?;
                if halt_requested {
                    self.close_halted_writer().await?;
                    return Err(Aria2Error::DownloadFailed(
                        "BitTorrent download halted".into(),
                    ));
                }
                return Ok(Some(
                    transfer
                        .pieces
                        .iter()
                        .map(|&piece_index| (piece_index, PieceLoopAction::Retry))
                        .collect(),
                ));
            }
        };

        self.pending_pex_peers.extend(result.pex_peers);
        self.pending_tracker_peers.extend(result.tracker_peers);
        super::availability::sync_swarm_actor_availability(
            self.swarm,
            &result.availability_changed_actor_ids,
            &mut self.peer_tracker,
            &mut self.piece_picker,
            &mut self.peer_last_data_time,
        );

        let mut actions = Vec::with_capacity(result.pieces.len());
        for entry in result.pieces {
            let piece_index = entry.piece_index as usize;
            let piece_length = self.actual_piece_length(piece_index);
            let action = self
                .process_piece_download_result(
                    piece_index,
                    piece_length,
                    entry.result.map_err(Aria2Error::Network),
                    entry.peer_actor_ids,
                )
                .await?;
            actions.push((piece_index, action));
        }
        Ok(Some(actions))
    }

    async fn transfer_blocks(
        &mut self,
        transfer: &mut PieceTransfer,
        pause: &tokio::sync::Notify,
    ) -> Result<TransferStep> {
        let (max_attempts, max_open_files, lifecycle_notify) = {
            let group = self.command.group.recover();
            (
                group.options().max_retries,
                group.options().bt_max_open_files,
                group.lifecycle_notifier(),
            )
        };
        let write_limits = MultiFileWriteLimits {
            per_download: max_open_files,
            process_budget: self.command.open_file_budget.clone(),
        };
        // A block read can otherwise wait for the full protocol timeout after a pause or a removal.
        let lifecycle_wait = lifecycle_notify.notified();
        tokio::pin!(lifecycle_wait);
        lifecycle_wait.as_mut().enable();
        let mut lifecycle_changed = transfer.resumed;
        let dht_notify = self.command.dht_periodic_lookup.completion_notifier();
        let (block_sender, mut block_receiver) = tokio::sync::mpsc::channel(64);
        let request_timeout = self.request_timeout;
        let nominal_length = self.piece_length;
        let writer = &mut self.writer;
        let layout = self.command.multi_file_layout.as_ref();
        let in_flight = &mut self.in_flight_pieces;
        let dirty_multi_file_indices = &mut self.command.dirty_multi_file_indices;
        let checkpoint = &mut self.command.checkpoint;
        let completed_bitfield = &self.completed_bitfield;
        let completed_bytes = self.command.completed_bytes;
        let group = &self.command.group;
        let swarm = &mut *self.swarm;
        let choking_algo = self.command.choking_algo.as_mut();
        let endgame_state = &mut self.endgame_state;
        let PieceTransfer {
            piece_lengths,
            blocks,
            last_block,
            has_newcomers,
            ..
        } = transfer;
        let download = async {
            match blocks {
                BlockRequests::Endgame(piece) => piece
                    .run(
                        swarm,
                        endgame_state,
                        request_timeout,
                        max_attempts,
                        choking_algo,
                        Some(&block_sender),
                        pause,
                    )
                    .await
                    .map(|result| {
                        result.map(|result| ActorAwarePieceBatchResult {
                            pieces: vec![ActorAwarePieceBatchEntry {
                                piece_index: piece.piece_index(),
                                result: result.piece.map_err(|error| match error {
                                    Aria2Error::Network(message) => message,
                                    error => error.to_string(),
                                }),
                                peer_actor_ids: result.peer_actor_ids,
                            }],
                            availability_changed_actor_ids: result.availability_changed_actor_ids,
                            pex_peers: result.pex_peers,
                            tracker_peers: result.tracker_peers,
                        })
                    }),
                BlockRequests::Normal(batch) => {
                    batch
                        .run(
                            swarm,
                            request_timeout,
                            max_attempts,
                            choking_algo,
                            Some(&block_sender),
                            pause,
                        )
                        .await
                }
            }
        };
        tokio::pin!(download);
        let step = loop {
            if std::mem::take(&mut lifecycle_changed) {
                if group.recover().must_stop() {
                    break TransferStep::GivenUp;
                }
                if group.recover().is_save_control_file_requested() {
                    sync_payload(writer, layout, dirty_multi_file_indices)
                        .await
                        .map_err(sync_failed)?;
                    save_snapshot(
                        checkpoint.as_mut(),
                        completed_bitfield,
                        completed_bytes,
                        in_flight,
                        group,
                    )
                    .await?;
                }
            }
            tokio::select! {
                result = &mut download => break match result {
                    Ok(Some(result)) => TransferStep::Finished(Ok(result)),
                    Ok(None) => TransferStep::Paused,
                    Err(error) => TransferStep::Finished(Err(error)),
                },
                block = block_receiver.recv() => {
                    if let Some(block) = block {
                        *last_block = Instant::now();
                        stage_received_block(
                            writer,
                            layout,
                            nominal_length,
                            piece_lengths,
                            in_flight,
                            dirty_multi_file_indices,
                            &write_limits,
                            block,
                        ).await?;
                    }
                }
                _ = &mut lifecycle_wait => {
                    lifecycle_wait.set(lifecycle_notify.notified());
                    lifecycle_wait.as_mut().enable();
                    lifecycle_changed = true;
                }
                // The peers it found are dialed beside the open requests.
                _ = dht_notify.notified() => pause.notify_one(),
                _ = tokio::time::sleep_until(*last_block + SILENCE_BEFORE_SHARING), if *has_newcomers => {
                    tracing::debug!("[BT] The asked peers are silent; sharing the pieces with the peers that joined");
                    break TransferStep::GivenUp;
                }
            }
        };
        while let Ok(block) = block_receiver.try_recv() {
            stage_received_block(
                writer,
                layout,
                nominal_length,
                piece_lengths,
                in_flight,
                dirty_multi_file_indices,
                &write_limits,
                block,
            )
            .await?;
        }
        Ok(step)
    }
}
