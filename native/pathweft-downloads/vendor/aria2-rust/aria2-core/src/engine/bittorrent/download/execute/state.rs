use std::collections::HashSet;
use std::sync::Arc;
use std::time::Instant;

use tracing::{info, warn};

use crate::engine::bittorrent::download::command::BtDownloadCommand;
use crate::engine::bittorrent::piece::selector::build_bitfield_from_completed;
use crate::error::Result;
use crate::util::rwlock_ext::RwLockRecover;

use super::checkpoint::{completed_piece_bytes, initial_bt_progress};
use super::start_check::{StartCheck, take_piece_manager};

pub(super) struct IntegrityPreparation {
    pub(super) payload_exists: bool,
    pub(super) seed_unverified: bool,
    pub(super) verified_piece_indices: Vec<usize>,
    pub(super) integrity_finished_action: crate::checksum::check_integrity::IntegrityFinishedAction,
}

impl BtDownloadCommand {
    pub(super) async fn prepare_integrity_state(
        &mut self,
        meta: &aria2_protocol::bittorrent::torrent::parser::TorrentMeta,
        piece_length: u32,
        total_size: u64,
        num_pieces: u32,
        network_info_hash: [u8; 20],
    ) -> Result<IntegrityPreparation> {
        // If a part file is active, copy any newly selected files' bytes out
        // of the part file before integrity checking or resuming. Failed
        // imports record per-file errors without stopping other files.
        self.bring_moved_files().await;
        if let Some(ref layout) = self.multi_file_layout
            && layout.part_file().is_some()
        {
            let mut but = self.group.recover().refused_files();
            but.extend(&self.adopted_files);
            let (_any_copied, failed_imports) = layout
                .import_selected_files_from_part_file(&but, self.open_file_budget.as_ref())
                .await;
            if !failed_imports.is_empty() {
                warn!(
                    failed_files = ?failed_imports,
                    "Part file import failed for one or more selected files"
                );
            }
        }

        self.find_unwritable_files()?;
        let payload_exists = self.bt_payload_exists();
        let checkpoint =
            crate::engine::bittorrent::persistence::checkpoint::BtCheckpoint::open_checked(
                &self.output_path,
                self.bt_checkpoint_files_exist(),
                total_size,
                piece_length,
                num_pieces as usize,
                network_info_hash,
            )
            .await?
            .with_own_files(self.group.recover().own_files());
        let checkpoint_completed_length = checkpoint.completed_length();
        let (command_completed_length, visible_completed_length) =
            initial_bt_progress(self.check_integrity, checkpoint_completed_length);
        self.completed_bytes = command_completed_length;
        // Integrity checking may take a long time for a large payload. Keep
        // the last durable piece progress visible while it runs; the
        // verified-piece result below replaces it if corruption is found.
        self.progress.set_completed_length(visible_completed_length);
        self.group
            .recover()
            .set_bt_bitfield(checkpoint.bitfield().map(ToOwned::to_owned));
        self.checkpoint = Some(checkpoint);
        self.checkpoint_bytes_since_save = 0;
        self.checkpoint_last_save = Instant::now();

        // C++ `--bt-seed-unverified` marks an existing payload complete before
        // the integrity command is scheduled. Keep hash-check-only explicit:
        // it is a diagnostic request and must still validate the payload.
        let seed_unverified = self.bt_seed_unverified && payload_exists && !self.hash_check_only;
        let mut verified_piece_indices = if seed_unverified {
            info!(
                "bt-seed-unverified enabled; treating existing payload as complete without piece-hash validation"
            );
            self.completed_bytes = total_size;
            self.progress.set_completed_length(total_size);
            (0..num_pieces as usize).collect()
        } else {
            Vec::new()
        };

        // --check-integrity: verify existing data against the torrent's piece
        // hashes before allocating/downloading (mirrors C++
        // CheckIntegrityMan + CheckIntegrityCommand).
        let mut integrity_finished_action =
            crate::checksum::check_integrity::IntegrityFinishedAction::default();
        if self.check_integrity && !seed_unverified {
            use crate::checksum::check_integrity::{IntegrityTrailingGarbageAction, man as ci_man};
            use crate::checksum::message_digest::HashType;
            use crate::util::rwlock_ext::RwLockRecover;
            let gid = self.group.recover().gid().value();
            let is_v2 = meta.info.meta_version == Some(2);
            let piece_hashes_hex: Vec<String> = meta.info.pieces.iter().map(hex::encode).collect();
            let integrity_files = self.integrity_files(total_size);
            if !self.hash_check_only {
                IntegrityTrailingGarbageAction::new(integrity_files.clone())
                    .apply()
                    .await?;
            }
            // Any piece may be partly in the part file, so not every file has to be there.
            let has_part_file = self
                .multi_file_layout
                .as_ref()
                .is_some_and(|layout| layout.part_file().is_some());
            // Files of a download that had ended or that were moved: some may not be there.
            let some_files = has_part_file || self.group.recover().must_check_files();
            let task = if is_v2 || some_files {
                let hashes =
                    take_piece_manager(&mut meta.clone(), num_pieces, piece_length, total_size);
                let check = StartCheck::new(
                    hashes,
                    self.multi_file_layout.clone(),
                    self.output_path.clone(),
                );
                (self.bt_payload_begun() || some_files)
                    .then(|| Box::new(check) as Box<dyn ci_man::CheckIntegrityTask>)
            } else if self.multi_file_layout.is_some() {
                ci_man::multi_file_task(
                    integrity_files
                        .iter()
                        .map(|file| (file.path.clone(), file.length))
                        .collect(),
                    piece_length as u64,
                    total_size,
                    piece_hashes_hex,
                    HashType::Sha1,
                )?
            } else {
                ci_man::file_task(
                    &self.output_path,
                    piece_length as u64,
                    total_size,
                    piece_hashes_hex,
                    HashType::Sha1,
                )?
            };
            if let Some(task) = task {
                info!(
                    gid,
                    "Checking integrity of existing data against piece hashes"
                );
                let outcome = ci_man::enqueue_with_outcome_for_group(
                    &ci_man::shared(),
                    Arc::clone(&self.group),
                    task,
                )
                .await?;
                verified_piece_indices = outcome.verified_piece_indices;
                if !outcome.failed_piece_indices.is_empty() {
                    warn!(
                        gid,
                        failed_pieces = ?outcome.failed_piece_indices,
                        "Integrity check found pieces to re-download"
                    );
                }
                // Only verified pieces enter the picker as complete. Failed
                // pieces are intentionally left missing, which makes the
                // runtime piece manager request them again rather than relying
                // on stale control-file state.
                info!(
                    gid,
                    verified_pieces = verified_piece_indices.len(),
                    "Integrity check completed, proceeding with download"
                );
                integrity_finished_action =
                    crate::checksum::check_integrity::IntegrityFinishedAction::for_bt(
                        integrity_files,
                        self.hash_check_only,
                        self.bt_hash_check_seed,
                        self.bt_enable_hook_after_hash_check,
                    );
                self.completed_bytes = match self.multi_file_layout.as_ref().filter(|_| is_v2) {
                    // Every file starts a piece of its own.
                    Some(layout) => verified_piece_indices
                        .iter()
                        .map(|&index| layout.content_bytes_in_piece(index as u32))
                        .sum(),
                    None => {
                        completed_piece_bytes(&verified_piece_indices, piece_length, total_size)
                    }
                };
                self.progress.set_completed_length(self.completed_bytes);
                if let Some(checkpoint) = self.checkpoint.as_mut()
                    && let Err(error) = checkpoint
                        .save_verified_pieces(
                            verified_piece_indices.iter().copied(),
                            self.completed_bytes,
                        )
                        .await
                {
                    warn!(%error, "Failed to rewrite BT checkpoint after integrity checking");
                }

                // A complete integrity check is a distinct lifecycle from a
                // normal piece download. The original public contract emits
                // the BT completion hook at this seam and only continues
                // into peer/seed setup when bt-hash-check-seed is enabled.
                let file_failed = self
                    .multi_file_layout
                    .as_ref()
                    .is_some_and(|layout| layout.first_selected_file_error().is_some());
                // The bytes of a file that cannot be written are right in the part file, but it is not there (#935).
                if verified_piece_indices.len() == num_pieces as usize
                    && !self.hash_check_only
                    && !file_failed
                {
                    self.completed_bytes = total_size;
                    self.progress.set_completed_length(total_size);
                    self.hash_check_completed = true;
                    self.bt_complete_event_emitted = true;
                    if integrity_finished_action.run_completion_hook {
                        crate::engine::download_event_hooks::DownloadEventHooks::shared()
                            .fire_event(
                                crate::engine::download_event_hooks::DownloadEvent::BtComplete,
                                &self.group.recover(),
                            );
                    }
                }
            }
        } else if let Some(ref layout) = self.multi_file_layout
            && layout.part_file().is_some()
            && let Some(checkpoint) = self.checkpoint.as_mut()
            && let Some(bitfield) = checkpoint.bitfield().map(ToOwned::to_owned)
        {
            // Point 2 & Point 3: verify that every piece marked complete has
            // its bytes either in the part file (for unselected/errored files)
            // or on disk at the file's path. Pieces whose bytes are missing
            // (deleted part file or failed import) are cleared and re-fetched.
            let mut valid_pieces = HashSet::new();
            let mut invalidated = false;
            for piece_idx in 0..num_pieces {
                let byte_i = piece_idx as usize / 8;
                let bit_i = 7 - (piece_idx as usize % 8);
                let is_set = bitfield.get(byte_i).is_some_and(|b| (b >> bit_i) & 1 == 1);
                if !is_set {
                    continue;
                }
                if !layout.piece_bytes_available(piece_idx).await {
                    invalidated = true;
                    continue;
                }
                valid_pieces.insert(piece_idx as usize);
            }
            if invalidated {
                self.completed_bytes = valid_pieces
                    .iter()
                    .map(|&index| layout.content_bytes_in_piece(index as u32))
                    .sum();
                self.progress.set_completed_length(self.completed_bytes);
                let new_bf = build_bitfield_from_completed(num_pieces, |index| {
                    valid_pieces.contains(&(index as usize))
                });
                self.group.recover().set_bt_bitfield(Some(new_bf));
                if let Err(error) = checkpoint
                    .save_verified_pieces(valid_pieces.iter().copied(), self.completed_bytes)
                    .await
                {
                    warn!(%error, "Failed to rewrite BT checkpoint after part-file validation");
                }
            }
        }

        // Integrity results and the explicit unverified-seed path both replace
        // the checkpoint's trust state. Publish the same verified-piece view
        // to RPC, CLI, and TUI before the command enters peer/seeding phases.
        if self.check_integrity || seed_unverified {
            let verified_piece_set: HashSet<usize> =
                verified_piece_indices.iter().copied().collect();
            let verified_bitfield = build_bitfield_from_completed(num_pieces, |index| {
                verified_piece_set.contains(&(index as usize))
            });
            self.group
                .recover()
                .set_bt_bitfield(Some(verified_bitfield));
        }
        self.files_are_in_place();
        // For the next start.
        self.check_files_without_checkpoint();
        Ok(IntegrityPreparation {
            payload_exists,
            seed_unverified,
            verified_piece_indices,
            integrity_finished_action,
        })
    }
}
