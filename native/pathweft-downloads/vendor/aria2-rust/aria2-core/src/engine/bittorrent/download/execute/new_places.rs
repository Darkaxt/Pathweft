//! Pathweft #971: a place that a file of a torrent did not have before is settled before anything is opened for writing there, by the
//! rule for the output of any other download (DL-38): what lies there is kept, unless it is this very file or may be overwritten.

use std::path::{Path, PathBuf};

use aria2_protocol::bittorrent::torrent::parser::TorrentMeta;

use super::start_check::{piece_is_right, single_file_is_right, take_piece_manager};
use crate::engine::active_output_registry::numbered_places;
use crate::engine::bittorrent::download::command::BtDownloadCommand;
use crate::engine::bittorrent::piece::PieceManager;
use crate::error::{Aria2Error, Result};
use crate::filesystem::control_file::ControlFile;
use crate::filesystem::own_files::Mark;
use crate::util::rwlock_ext::RwLockRecover;

/// A file and the place it is to have.
pub(super) struct NewPlace {
    pub(super) index: usize,
    pub(super) asked: PathBuf,
    pub(super) length: u64,
}

pub(super) struct Settled {
    pub(super) path: PathBuf,
    /// The whole file is there already.
    pub(super) right: bool,
    /// False for a folder or a drive that does not answer: opening it tells what is wrong.
    pub(super) own: bool,
}

enum There {
    Nothing,
    Unreadable,
    SameLength,
    Another,
}

fn what_is_at(path: &Path, length: u64) -> There {
    match std::fs::metadata(path) {
        Ok(file) if file.is_file() && file.len() == length => There::SameLength,
        Ok(file) if file.is_file() => There::Another,
        Err(error) if error.kind() == std::io::ErrorKind::NotFound => There::Nothing,
        _ => There::Unreadable,
    }
}

pub(super) fn halted() -> Aria2Error {
    Aria2Error::DownloadFailed("BitTorrent download halted".into())
}

impl BtDownloadCommand {
    /// The files this command can write to. Without a part file also those that nobody chose, for the sake of a shared piece.
    fn written_files(&self) -> Vec<NewPlace> {
        let Some(layout) = &self.multi_file_layout else {
            let context = self.group.recover().get_download_context();
            let length = context.and_then(|c| c.get_file_entries().first().map(|f| f.length()));
            let asked = self.output_path.clone();
            return vec![NewPlace { index: 0, asked, length: length.unwrap_or(0) }];
        };
        let all = layout.part_file().is_none();
        (0..layout.num_files())
            .filter(|&index| all || layout.is_file_selected(index))
            .filter_map(|index| {
                let length = layout.get_file_info(index)?.length;
                Some(NewPlace { index, asked: layout.file_absolute_path(index)?, length })
            })
            .collect()
    }

    /// A download of an earlier version kept no list of its places, and one that was taken off the list left its state. The evidence in
    /// that state tells which files are still its own. Of any other one only the right pieces are used.
    pub(super) async fn recall_own_places(&self) {
        let (known, has_pieces, unplaced, own) = {
            let group = self.group.recover();
            (group.knows_own_places(), group.has_pieces(), group.unplaced_files(), group.own_files())
        };
        let state = self.state_beside(&self.output_path, true).await;
        if let Some(state) = &state {
            let paths: Vec<_> = match &self.multi_file_layout {
                Some(layout) => (0..layout.num_files()).map(|index| (index, layout.file_absolute_path(index))).collect(),
                None => vec![(0, Some(self.output_path.clone()))],
            };
            let there = paths.into_iter().filter_map(|(index, path)| Some((index, path?)));
            let ours = there.filter(|(_, path)| own.recall(path, state.own_files())).collect();
            self.group.recover().recall_places(ours);
        }
        if known {
            return;
        }
        let files = if has_pieces || state.is_some() { self.written_files() } else { Vec::new() };
        let there = files.into_iter().filter(|file| {
            !unplaced.contains_key(&file.index) && file.asked.is_file()
        });
        self.group.recover().recall_places(there.map(|file| (file.index, file.asked)).collect());
    }

    /// The pieces in the state of this torrent that lies beside the output. `old`: also of one that names no torrent.
    pub(super) async fn bits_beside(&self, output: &Path, old: bool) -> Option<Vec<u8>> {
        self.state_beside(output, old).await.map(|control| control.bitfield().to_vec())
    }

    pub(super) async fn state_beside(&self, output: &Path, old: bool) -> Option<ControlFile> {
        let hash = self.group.recover().get_bt_info_hash_hex().unwrap_or_default();
        let control = ControlFile::load(&ControlFile::control_path_for(output)).await;
        control.ok().flatten().filter(|control| match control.torrent_info_hash() {
            Some(own) => hash.to_ascii_lowercase().starts_with(&hex::encode(own)),
            None => old && control.is_torrent_checkpoint(),
        })
    }

    /// Before the start touches the disk.
    pub(super) async fn settle_new_places(&mut self) -> Result<()> {
        self.adopted_files.clear();
        if self.output_path_reservation.is_none() {
            return Ok(());
        }
        self.group.recover().forget_refused();
        self.read_unchosen_where_they_were();
        let mut new = self.written_files();
        new.retain(|file| {
            let group = self.group.recover();
            let own = group.is_own_place(file.index, &file.asked);
            if own {
                group.settle_place(file.index);
            }
            !own
        });
        let bits = if new.is_empty() { Vec::new() } else { self.noted_pieces().await };
        let taken = |file: &NewPlace| !matches!(what_is_at(&file.asked, file.length), There::Nothing);
        let hashes = if new.iter().any(taken) { Some(self.start_hashes()?) } else { None };
        for file in new {
            let was_own = self.group.recover().has_place(file.index, &file.asked);
            if was_own {
                self.forget_what_went_with(&file, &bits).await?;
            }
            match self.settle(&file, hashes.as_ref()).await? {
                Ok(settled) => {
                    let real = settled.path;
                    if was_own && !settled.right && real != file.asked && let Some(hashes) = &hashes {
                        self.group.recover().check_files_at_start();
                        self.copy_right_pieces(&file, &real, hashes, &bits).await?;
                    }
                    if settled.right {
                        self.adopted_files.insert(file.index);
                        self.group.recover().check_files_at_start();
                    }
                    match &self.multi_file_layout {
                        Some(layout) => layout
                            .set_file_absolute_path_live(file.index, real.clone())
                            .map_err(Aria2Error::FileIo)?,
                        None => self.output_path.clone_from(&real),
                    }
                    let mut group = self.group.recover_mut();
                    group.file_is_at(file.index, &file.asked, &real, settled.own, settled.right);
                }
                Err(error) => {
                    self.group.recover().lose_place(file.index, &file.asked);
                    self.group.recover().refuse_file(file.index, error.clone());
                    let apart = self.multi_file_layout.as_ref().is_some_and(|l| l.part_file().is_some());
                    if !apart {
                        return Err(Aria2Error::FileIo(error));
                    }
                }
            }
        }
        if let Some(layout) = &self.multi_file_layout
            && !layout.any_selected_file_healthy()
            && let Some(error) = layout.first_selected_file_error()
        {
            return Err(Aria2Error::FileIo(error));
        }
        self.group.recover().notify_activity_changed();
        Ok(())
    }

    pub(super) fn start_hashes(&self) -> Result<PieceManager> {
        let mut meta = TorrentMeta::parse(&self.torrent_data)
            .map_err(|error| Aria2Error::BittorrentParse(format!("Torrent parse error: {error}")))?;
        let (pieces, length, total) =
            (meta.num_pieces() as u32, meta.info.piece_length, meta.total_size());
        Ok(take_piece_manager(&mut meta, pieces, length, total))
    }

    /// The inner error: another file is there and stays, and no other name is allowed.
    pub(super) async fn settle(
        &self,
        file: &NewPlace,
        hashes: Option<&PieceManager>,
    ) -> Result<std::result::Result<Settled, String>> {
        let own = |path: PathBuf| Settled { path, right: false, own: true };
        let Some(places) = &self.output_path_reservation else {
            return Ok(Ok(own(file.asked.clone())));
        };
        let (overwrite, rename) = {
            let group = self.group.recover();
            (group.options().allow_overwrite, group.options().auto_file_renaming)
        };
        let NewPlace { index, asked, length } = file;
        // First taken, then looked at: two downloads never find the same place free.
        if places.take(*index, asked) {
            match what_is_at(asked, *length) {
                There::Nothing => return Ok(Ok(own(asked.clone()))),
                There::Unreadable => {
                    return Ok(Ok(Settled { path: asked.clone(), right: false, own: false }));
                }
                // It is only read, and stays whose it is.
                _ if self.hash_check_only => {
                    return Ok(Ok(Settled { path: asked.clone(), right: true, own: false }));
                }
                There::SameLength if self.is_right(file, hashes).await? => {
                    return Ok(Ok(Settled { path: asked.clone(), right: true, own: true }));
                }
                // Whoever asks for a check of what is there and allows to overwrite it wants it repaired.
                There::SameLength if overwrite && (self.check_integrity || self.bt_seed_unverified) => {
                    return Ok(match self.group.recover().own_files().accept(asked) {
                        Ok(()) => Ok(own(asked.clone())),
                        Err(error) => {
                            places.release(*index, asked);
                            Err(format!("{} could not be opened: {error}", asked.display()))
                        }
                    });
                }
                _ if overwrite => {
                    return Ok(match self.group.recover().own_files().make_room(asked) {
                        Ok(()) => Ok(own(asked.clone())),
                        Err(error) => {
                            places.release(*index, asked);
                            Err(format!("{} could not be replaced: {error}", asked.display()))
                        }
                    });
                }
                _ => places.release(*index, asked),
            }
        }
        if rename {
            for path in numbered_places(asked) {
                if !places.take(*index, &path) {
                    continue;
                }
                let there = what_is_at(&path, *length);
                if matches!(there, There::Nothing) {
                    tracing::warn!(asked = %asked.display(), real = %path.display(), "Another file is there");
                    return Ok(Ok(own(path)));
                }
                let numbered = NewPlace { index: *index, asked: path, length: *length };
                // It had this name before it was let go or was to go elsewhere.
                if self.group.recover().is_own_place(*index, &numbered.asked) {
                    return Ok(Ok(own(numbered.asked)));
                }
                if matches!(there, There::SameLength) && self.is_right(&numbered, hashes).await? {
                    return Ok(Ok(Settled { path: numbered.asked, right: true, own: true }));
                }
                places.release(*index, &numbered.asked);
            }
        }
        Ok(Err(format!("Another file is at {} already", asked.display())))
    }

    /// Whether all pieces of the file at the place are right. One shared with a file whose bytes are not there cannot be proven.
    async fn is_right(&self, file: &NewPlace, hashes: Option<&PieceManager>) -> Result<bool> {
        let Some(hashes) = hashes else { return Ok(false) };
        let before = Mark::at(&file.asked);
        Ok(self.has_right_pieces(file, hashes).await? && before == Mark::at(&file.asked))
    }

    async fn has_right_pieces(&self, file: &NewPlace, hashes: &PieceManager) -> Result<bool> {
        let Some(layout) = &self.multi_file_layout else {
            return single_file_is_right(hashes, &file.asked).await;
        };
        let layout = layout.with_file_at(file.index, file.asked.clone());
        let Some(info) = layout.get_file_info(file.index).filter(|info| info.length > 0) else {
            return Ok(file.length == 0);
        };
        for piece in info.start_piece..=info.end_piece {
            // A running download looks at that between its pieces.
            if self.checkpoint.is_none() && self.group.recover().must_stop() {
                return Err(halted());
            }
            if !piece_is_right(hashes, &layout, piece).await? {
                return Ok(false);
            }
        }
        Ok(true)
    }
}
