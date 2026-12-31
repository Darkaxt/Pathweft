//! The check of a v2 or hybrid torrent's files at the start: the same as that of a received piece (#830).
//! With a part file every torrent is checked this way: its pieces are partly in there.

use std::path::{Path, PathBuf};

use aria2_protocol::bittorrent::torrent::parser::TorrentMeta;

use super::hash_verification::verify_piece_hash_async;
use crate::checksum::check_integrity::man::CheckIntegrityTask;
use crate::engine::bittorrent::piece::{PieceManager, PieceVerification};
use crate::engine::bittorrent::piece::downloader::read_piece_range_from_files;
use crate::engine::bittorrent::torrent::file_layout::MultiFileLayout;
use crate::error::{Aria2Error, Result};
use crate::filesystem::positioned_disk_writer::platform_io::read_exact_at;

/// Hashes the pieces of `meta` are checked against. They are taken out of it.
pub(super) fn take_piece_manager(
    meta: &mut TorrentMeta,
    num_pieces: u32,
    piece_length: u32,
    total_size: u64,
) -> PieceManager {
    let piece_layers = std::mem::take(&mut meta.piece_layers);
    let sha1_hashes = std::mem::take(&mut meta.info.pieces);
    let v2_files = std::mem::take(&mut meta.info.v2_files);
    if meta.info.meta_version != Some(2) {
        return PieceManager::new_owned(num_pieces, piece_length, total_size, sha1_hashes);
    }
    let files = v2_files
        .as_deref()
        .unwrap_or_default()
        .iter()
        .map(|file| {
            let hashes = file.pieces_root.map_or_else(Vec::new, |root| {
                piece_layers.get(&root).cloned().unwrap_or_else(|| {
                    if file.length <= piece_length as u64 {
                        vec![root]
                    } else {
                        Vec::new()
                    }
                })
            });
            (file.length, hashes)
        })
        .collect();
    if sha1_hashes.is_empty() {
        PieceManager::new_v2(num_pieces, piece_length, total_size, files)
    } else {
        PieceManager::new_hybrid_owned(num_pieces, piece_length, total_size, sha1_hashes, files)
    }
}

/// The bytes of a piece that its hash is made of, with the padding between files.
fn piece_space(hashes: &PieceManager, layout: &MultiFileLayout, index: u32) -> u32 {
    let nominal = u64::from(hashes.piece_length());
    let expected = hashes.expected_piece_verification(index);
    // A piece of a v2 torrent is of one file.
    let space = if matches!(expected, Some(PieceVerification::V2 { .. })) {
        layout.content_bytes_in_piece(index)
    } else {
        let start = u64::from(index) * nominal;
        layout.piece_space_size().saturating_sub(start).min(nominal)
    };
    space as u32
}

/// #937: whether what is on the disk for this piece now is the piece.
pub(super) async fn piece_is_right(
    hashes: &PieceManager,
    layout: &MultiFileLayout,
    index: u32,
) -> Result<bool> {
    let Some(expected) = hashes.expected_piece_verification(index) else {
        return Ok(true);
    };
    let length = piece_space(hashes, layout, index);
    match read_piece_range_from_files(layout, index, 0, length).await {
        Some(data) => Ok(verify_piece_hash_async(Some(expected), data).await?.0),
        None => Ok(false),
    }
}

/// #971: the same for all pieces of a torrent with one file.
pub(super) async fn single_file_is_right(hashes: &PieceManager, path: &Path) -> Result<bool> {
    for index in 0..hashes.num_pieces() {
        if !single_piece_is_right(hashes, path, index).await? {
            return Ok(false);
        }
    }
    Ok(true)
}

pub(super) async fn single_piece_is_right(hashes: &PieceManager, path: &Path, index: u32) -> Result<bool> {
    let Some(expected) = hashes.expected_piece_verification(index) else { return Ok(true) };
    let nominal = u64::from(hashes.piece_length());
    let start = u64::from(index) * nominal;
    let length = hashes.total_size().saturating_sub(start).min(nominal) as usize;
    let parts = vec![(path.to_path_buf(), start, 0, length)];
    let data = crate::filesystem::disk_io_pool::shared()
        .run(move || read_parts(length, &parts), "new place read")
        .await?;
    let Some(data) = data else { return Ok(false) };
    Ok(verify_piece_hash_async(Some(expected), data).await?.0)
}

/// Reads the pieces from the files and checks them one after the other.
pub(super) struct StartCheck {
    hashes: PieceManager,
    layout: Option<MultiFileLayout>,
    path: PathBuf,
    current: u32,
    verified: Vec<usize>,
    failed: Vec<usize>,
}

impl StartCheck {
    pub(super) fn new(
        hashes: PieceManager,
        layout: Option<MultiFileLayout>,
        path: PathBuf,
    ) -> Self {
        Self {
            hashes,
            layout,
            path,
            current: 0,
            verified: Vec::new(),
            failed: Vec::new(),
        }
    }

    /// The parts of the piece that are in files: path, place in the file, place in the piece, length. The rest is
    /// padding.
    fn parts(&self, index: u32) -> (usize, Vec<(PathBuf, u64, usize, usize)>) {
        let nominal = self.hashes.piece_length();
        let start = u64::from(index) * u64::from(nominal);
        let Some(layout) = &self.layout else {
            let length = self.hashes.total_size().saturating_sub(start);
            let length = length.min(u64::from(nominal)) as usize;
            return (length, vec![(self.path.clone(), start, 0, length)]);
        };
        let length = piece_space(&self.hashes, layout, index);
        let mut parts = Vec::new();
        let mut at = 0;
        while at < length {
            let part = layout
                .resolve_file_offset(index, at)
                .and_then(|(file, place)| {
                    let left = layout.get_file_info(file)?.length - place;
                    let path = layout.file_absolute_path(file)?.to_path_buf();
                    Some((path, place, left.min(u64::from(length - at)) as u32))
                });
            at = match part {
                Some((path, place, count)) => {
                    parts.push((path, place, at as usize, count as usize));
                    at + count
                }
                None => layout.next_content_offset(index, at).max(at + 1),
            };
        }
        (length as usize, parts)
    }
}

#[async_trait::async_trait]
impl CheckIntegrityTask for StartCheck {
    fn total_length(&self) -> u64 {
        self.hashes.total_size()
    }

    fn current_length(&self) -> u64 {
        (u64::from(self.current) * u64::from(self.hashes.piece_length())).min(self.total_length())
    }

    fn is_finished(&self) -> bool {
        self.current >= self.hashes.num_pieces()
    }

    async fn validate_chunk(&mut self) -> Result<()> {
        if self.is_finished() {
            return Ok(());
        }
        let index = self.current;
        let verified = match self.hashes.expected_piece_verification(index) {
            // Nothing of the content is in it.
            None => true,
            expected => {
                let (length, parts) = self.parts(index);
                let part_layout = self.layout.as_ref().filter(|l| l.part_file().is_some());
                let data = if let Some(layout) = part_layout {
                    read_piece_range_from_files(layout, index, 0, length as u32).await
                } else {
                    crate::filesystem::disk_io_pool::shared()
                        .run(move || read_parts(length, &parts), "start check read")
                        .await?
                };
                match data {
                    Some(data) => verify_piece_hash_async(expected, data).await?.0,
                    None => false,
                }
            }
        };
        if verified {
            self.verified.push(index as usize);
        } else {
            self.failed.push(index as usize);
        }
        self.current += 1;
        Ok(())
    }

    fn passed(&self) -> bool {
        self.is_finished() && self.failed.is_empty()
    }

    fn failed_piece_indices(&self) -> Vec<usize> {
        self.failed.clone()
    }

    fn verified_piece_indices(&self) -> Vec<usize> {
        self.verified.clone()
    }
}

/// `None` when a file is not there or too short. Another error says nothing about the piece and ends the check.
fn read_parts(length: usize, parts: &[(PathBuf, u64, usize, usize)]) -> Result<Option<Vec<u8>>> {
    let mut data = vec![0; length];
    for (path, place, at, count) in parts {
        let file = match std::fs::File::open(path) {
            Ok(file) => file,
            Err(error) if error.kind() == std::io::ErrorKind::NotFound => return Ok(None),
            Err(error) => {
                return Err(Aria2Error::FileIo(format!(
                    "A file cannot be read for its check: {error}"
                )));
            }
        };
        if read_exact_at(&file, &mut data[*at..at + count], *place)? < *count {
            return Ok(None);
        }
    }
    Ok(Some(data))
}
