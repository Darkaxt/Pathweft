//! Pathweft (#937): a file of a torrent that gets another place while some of it is there. Its checked pieces go along, and what
//! is at the new place counts only once it has been hashed.

use std::io::{Read, Seek, SeekFrom, Write};
use std::path::{Path, PathBuf};

use crate::engine::bittorrent::download::command::BtDownloadCommand;
use crate::engine::bittorrent::torrent::file_layout::{FileInfo, MultiFileLayout};
use crate::error::{Aria2Error, Result};
use crate::util::rwlock_ext::RwLockRecover;

fn has_piece(bits: &[u8], piece: u32) -> bool {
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

fn copy_ranges(from: &Path, to: &Path, length: u64, ranges: &[(u64, u64)]) -> std::io::Result<()> {
    // Another file that was there may be longer.
    if let Ok(file) = std::fs::OpenOptions::new().write(true).open(to)
        && file.metadata()?.len() > length
    {
        file.set_len(length)?;
    }
    if ranges.is_empty() || !from.is_file() {
        return Ok(());
    }
    if let Some(parent) = to.parent() {
        std::fs::create_dir_all(parent)?;
    }
    let mut source = std::fs::File::open(from)?;
    let mut target =
        std::fs::OpenOptions::new().create(true).truncate(false).write(true).open(to)?;
    let mut buffer = vec![0; 1 << 20];
    for &(start, end) in ranges {
        source.seek(SeekFrom::Start(start))?;
        target.seek(SeekFrom::Start(start))?;
        let mut left = end - start;
        while left > 0 {
            let some = buffer.len().min(usize::try_from(left).unwrap_or(usize::MAX));
            let count = source.read(&mut buffer[..some])?;
            if count == 0 {
                break;
            }
            target.write_all(&buffer[..count])?;
            left -= count as u64;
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
    let Some(file) = layout.get_file_info(index).filter(|_| from != to) else {
        return;
    };
    let ranges = checked_ranges(file, layout.piece_length(), bits);
    let length = file.length;
    let copied =
        tokio::task::spawn_blocking(move || copy_ranges(&from, &to, length, &ranges)).await;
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
                if let (Some(from), Some(to)) = (file.from, layout.file_absolute_path(index)) {
                    self.group.recover().check_files_at_start();
                    bring_along(layout, index, from, to, &bits).await;
                }
            }
        }
        self.check_integrity |= self.group.recover().must_check_files();
    }

    /// #935: a file that cannot be opened at its place fails alone, before space is taken for all of them.
    pub(super) fn find_unwritable_files(&self) -> Result<()> {
        let Some(layout) = self.multi_file_layout.as_ref().filter(|l| l.part_file().is_some())
        else {
            return Ok(());
        };
        for index in (0..layout.num_files()).filter(|&index| layout.is_file_selected(index)) {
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

    /// The start has put every chosen file at its place, but for those with an error.
    pub(super) fn files_are_in_place(&self) {
        let group = self.group.recover();
        group.files_are_checked();
        let Some(layout) = &self.multi_file_layout else {
            // A single file is written at its place only.
            group.file_is_placed(0, &self.output_path);
            return;
        };
        for index in 0..layout.num_files() {
            if layout.is_file_selected(index)
                && layout.is_file_healthy(index)
                && let Some(path) = layout.file_absolute_path(index)
            {
                group.file_is_placed(index, &path);
            }
        }
    }
}

#[cfg(test)]
mod tests {
    use super::copy_ranges;

    #[test]
    fn only_checked_ranges_go_along_and_the_rest_of_a_longer_file_goes() {
        let dir = tempfile::tempdir().unwrap();
        let (from, to) = (dir.path().join("from"), dir.path().join("to"));
        std::fs::write(&from, b"abcdefgh").unwrap();
        std::fs::write(&to, b"0123456789").unwrap();
        copy_ranges(&from, &to, 8, &[(2, 4), (6, 8)]).unwrap();
        assert_eq!(std::fs::read(&to).unwrap(), b"01cd45gh");
    }
}
