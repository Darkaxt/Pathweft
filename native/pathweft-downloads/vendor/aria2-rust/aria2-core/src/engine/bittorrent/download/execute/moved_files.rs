//! Pathweft (#937): a file of a torrent that gets another place while some of it is there. Its checked pieces go along, and what
//! is at the new place counts only once it has been hashed.

use std::io::{Read, Seek, SeekFrom};
use std::path::{Path, PathBuf};

use crate::engine::bittorrent::download::command::BtDownloadCommand;
use crate::engine::bittorrent::torrent::file_layout::{FileInfo, MultiFileLayout};
use crate::error::{Aria2Error, Result};
use crate::filesystem::control_file::ControlFile;
use crate::filesystem::own_files::open_for_writing;
use crate::filesystem::positioned_disk_writer::platform_io::write_all_at;
use crate::util::rwlock_ext::RwLockRecover;

pub(super) fn has_piece(bits: &[u8], piece: u32) -> bool {
    bits.get(piece as usize / 8).is_some_and(|byte| byte & (0x80 >> (piece % 8)) != 0)
}

/// Where the checked pieces of `bits` are in the file.
fn checked_ranges(file: &FileInfo, piece_length: u32, bits: &[u8]) -> Vec<(u64, u64)> {
    let nominal = u64::from(piece_length);
    let start = u64::from(file.start_piece) * nominal + u64::from(file.start_offset_in_piece);
    let mut ranges: Vec<(u64, u64)> = Vec::new();
    for piece in (file.start_piece..=file.end_piece).filter(|&piece| has_piece(bits, piece)) {
        let at = u64::from(piece) * nominal;
        let from = at.max(start) - start;
        let to = (at + nominal).min(start + file.length).saturating_sub(start);
        match ranges.last_mut() {
            Some(last) if last.1 == from => last.1 = to,
            _ if from < to => ranges.push((from, to)),
            _ => {}
        }
    }
    ranges
}

/// `to` is a place of this download (#971).
fn copy_ranges(from: &Path, to: &Path, ranges: &[(u64, u64)]) -> std::io::Result<()> {
    if ranges.is_empty() || !from.is_file() {
        return Ok(());
    }
    if let Some(parent) = to.parent() {
        std::fs::create_dir_all(parent)?;
    }
    let mut source = std::fs::File::open(from)?;
    let target = open_for_writing(to)?;
    let mut buffer = vec![0; 1 << 20];
    for &(start, end) in ranges {
        source.seek(SeekFrom::Start(start))?;
        let mut at = start;
        while at < end {
            let some = buffer.len().min(usize::try_from(end - at).unwrap_or(usize::MAX));
            let count = source.read(&mut buffer[..some])?;
            if count == 0 {
                break;
            }
            write_all_at(&target, &buffer[..count], at).map_err(std::io::Error::other)?;
            at += count as u64;
        }
    }
    target.sync_all()
}

/// Brings the pieces of `bits` along. What cannot be brought is found missing by the check and fetched.
pub(super) async fn bring_along(
    layout: &MultiFileLayout,
    index: usize,
    from: PathBuf,
    to: PathBuf,
    bits: &[u8],
) {
    if let Some(file) = layout.get_file_info(index) {
        bring_ranges(index, from, to, checked_ranges(file, layout.piece_length(), bits)).await;
    }
}

async fn bring_ranges(index: usize, from: PathBuf, to: PathBuf, ranges: Vec<(u64, u64)>) {
    if from == to {
        return;
    }
    let copied = tokio::task::spawn_blocking(move || copy_ranges(&from, &to, &ranges)).await;
    if let Ok(Err(error)) = copied {
        tracing::warn!(file = index + 1, %error, "What was there of a moved file is fetched again");
    }
}

impl BtDownloadCommand {
    /// Before the start looks at what is there.
    pub(super) async fn bring_moved_files(&mut self) {
        let (unplaced, bits) = {
            let group = self.group.recover();
            (group.unplaced_files(), group.get_bt_bitfield().unwrap_or_default())
        };
        if let Some(layout) = &self.multi_file_layout {
            for (index, file) in unplaced {
                if self.adopted_files.contains(&index) {
                    continue;
                }
                // Until it is chosen and its place is settled the source stays noted (#981).
                let is_settled = |to: &PathBuf| {
                    (layout.is_file_selected(index) || layout.part_file().is_none())
                        && self.group.recover().is_settled_at(index, to)
                };
                let to = layout.file_absolute_path(index).filter(is_settled);
                if let (Some(from), Some(to)) = (file.from, to) {
                    self.group.recover().check_files_at_start();
                    bring_along(layout, index, from, to, &bits).await;
                }
            }
        } else if let Some(from) = unplaced.get(&0).and_then(|file| file.from.clone())
            && from != self.output_path
            && self.is_in_place(0, &self.output_path)
        {
            let lengths = {
                let group = self.group.recover();
                (group.get_bt_piece_length(), group.get_total_length_atomic())
            };
            self.bring_single_file(from, &self.output_path, &bits, lengths).await;
        }
        self.check_integrity |= self.group.recover().must_check_files();
    }

    /// #974: the file of a torrent with one file.
    /// `piece_length` and `length` of the torrent.
    pub(super) async fn bring_single_file(
        &self,
        from: PathBuf,
        to: &Path,
        bits: &[u8],
        (piece_length, length): (u32, u64),
    ) {
        self.group.recover().check_files_at_start();
        if piece_length == 0 || length == 0 {
            return;
        }
        let file = FileInfo {
            path: Vec::new(),
            length,
            start_piece: 0,
            end_piece: (length.div_ceil(u64::from(piece_length)) - 1) as u32,
            start_offset_in_piece: 0,
            end_offset_in_piece: 0,
            absolute_path: from.clone(),
            selected: true,
        };
        let control = ControlFile::control_path_for(&from);
        if !self.adopted_files.contains(&0) {
            let ranges = checked_ranges(&file, piece_length, bits);
            bring_ranges(0, from, to.into(), ranges).await;
        }
        // The state goes on beside the new place. The old one would tell a later download that this file is its own.
        let hash = self.group.recover().get_bt_info_hash_hex().unwrap_or_default();
        let is_ours = ControlFile::load(&control).await.ok().flatten().is_some_and(|state| {
            state.torrent_info_hash().is_some_and(|own| {
                hash.to_ascii_lowercase().starts_with(&hex::encode(own))
            })
        });
        if is_ours && let Err(error) = tokio::fs::remove_file(&control).await {
            tracing::warn!(%error, "The state at the old place stays");
        }
    }

    /// #935: a file that cannot be opened at its place fails alone, before space is taken for all of them.
    pub(super) fn find_unwritable_files(&self) -> Result<()> {
        let Some(layout) = self.multi_file_layout.as_ref().filter(|l| l.part_file().is_some())
        else {
            return Ok(());
        };
        // Nothing is written to one that was whole already, and one whose place is another file's has its error.
        let looks = |index: &usize| {
            layout.is_file_selected(*index)
                && layout.is_file_healthy(*index)
                && !self.adopted_files.contains(index)
        };
        for index in (0..layout.num_files()).filter(looks) {
            if let Some(path) = layout.file_absolute_path(index)
                && let Err(error) = std::fs::OpenOptions::new().write(true).open(path)
                && error.kind() != std::io::ErrorKind::NotFound
            {
                layout.set_file_error(index, format!("open failed: {error}"));
            }
        }
        match layout.first_selected_file_error() {
            Some(error) if !layout.any_selected_file_healthy() => Err(Aria2Error::FileIo(error)),
            _ => Ok(()),
        }
    }

    /// It lies whole at this place, or the place is its own.
    fn is_in_place(&self, index: usize, path: &Path) -> bool {
        self.adopted_files.contains(&index) || self.group.recover().is_settled_at(index, path)
    }

    /// The start has put every chosen file at its place, but for those with an error.
    pub(super) fn files_are_in_place(&self) {
        self.group.recover().files_are_checked();
        let place = |index: usize, path: &Path| {
            if self.is_in_place(index, path) {
                self.group.recover().file_is_placed(index, path);
            }
        };
        let Some(layout) = &self.multi_file_layout else {
            // A single file is written at its place only.
            place(0, &self.output_path);
            return;
        };
        for index in 0..layout.num_files() {
            if layout.is_file_selected(index)
                && layout.is_file_healthy(index)
                && let Some(path) = layout.file_absolute_path(index)
            {
                place(index, &path);
            }
        }
    }
}

#[cfg(test)]
mod tests {
    use super::copy_ranges;

    #[test]
    fn only_checked_ranges_go_along_and_nothing_else_changes() {
        let dir = tempfile::tempdir().unwrap();
        let (from, to) = (dir.path().join("from"), dir.path().join("to"));
        std::fs::write(&from, b"abcdefgh").unwrap();
        std::fs::write(&to, b"0123456789").unwrap();
        copy_ranges(&from, &to, &[]).unwrap();
        copy_ranges(&dir.path().join("none"), &to, &[(2, 4)]).unwrap();
        assert_eq!(std::fs::read(&to).unwrap(), b"0123456789");
        copy_ranges(&from, &to, &[(2, 4), (6, 8)]).unwrap();
        assert_eq!(std::fs::read(&to).unwrap(), b"01cd45gh89");
    }
}
