use std::collections::HashMap;
use std::path::{Path, PathBuf};
use std::sync::{Arc, RwLock};

use serde::{Deserialize, Serialize};
use tracing::{debug, info};

use aria2_protocol::bittorrent::torrent::parser::InfoDict;

use crate::engine::bittorrent::torrent::part_file::PartFile;
use crate::filesystem::open_file_budget::OpenFileBudget;

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct TorrentFileEntry {
    pub index: usize,
    pub path: String,
    pub length: u64,
    pub completed_length: u64,
}

#[derive(Debug, Clone)]
pub struct FileInfo {
    pub path: Vec<String>,
    pub length: u64,
    pub start_piece: u32,
    pub end_piece: u32,
    pub start_offset_in_piece: u32,
    pub end_offset_in_piece: u32,
    pub absolute_path: PathBuf,
    pub selected: bool,
}

#[derive(Debug, Clone)]
struct LiveFileState {
    path: Vec<String>,
    absolute_path: PathBuf,
    selected: bool,
}

#[derive(Clone)]
pub struct MultiFileLayout {
    #[allow(dead_code)] // Base directory for multi-file torrent layouts
    base_dir: PathBuf,
    files: Vec<FileInfo>,
    live_files: Arc<RwLock<Vec<LiveFileState>>>,
    file_starts: Vec<u64>,
    piece_length: u32,
    total_pieces: u32,
    total_size: u64,
    piece_space_size: u64,
    is_single_file: bool,
    part_file: Option<Arc<PartFile>>,
    file_errors: Arc<RwLock<HashMap<usize, String>>>,
}

impl MultiFileLayout {
    pub fn from_info_dict(info: &InfoDict, base_dir: &Path) -> Result<Self, String> {
        info.validate_paths()?;
        let piece_length = info.piece_length;
        let total_pieces =
            if info.meta_version == Some(2) {
                let piece_length = info.piece_length as u64;
                let piece_space = info.v2_files.as_deref().unwrap_or_default().iter().fold(
                    0u64,
                    |offset, file| {
                        if file.length == 0 {
                            offset
                        } else {
                            offset.div_ceil(piece_length) * piece_length + file.length
                        }
                    },
                );
                piece_space.div_ceil(piece_length) as u32
            } else {
                info.pieces.len() as u32
            };

        if let Some(length) = info.length {
            let name = &info.name;
            let absolute_path = base_dir.join(name);

            let total_size = length;

            let start_piece = 0u32;
            let end_piece = if total_size == 0 {
                0
            } else if total_pieces > 0 {
                total_pieces - 1
            } else {
                0
            };
            let start_offset_in_piece = 0u32;
            let end_offset_in_piece = if total_size == 0 {
                0
            } else {
                ((total_size - 1) % piece_length as u64 + 1) as u32
            };

            let file_info = FileInfo {
                path: vec![name.clone()],
                length,
                start_piece,
                end_piece,
                start_offset_in_piece,
                end_offset_in_piece,
                absolute_path,
                selected: true,
            };

            info!(
                "Single-file layout: name={}, length={}, pieces={}",
                name, length, total_pieces
            );

            let live_files = vec![LiveFileState {
                path: file_info.path.clone(),
                absolute_path: file_info.absolute_path.clone(),
                selected: true,
            }];
            Ok(Self {
                base_dir: base_dir.to_path_buf(),
                files: vec![file_info],
                live_files: Arc::new(RwLock::new(live_files)),
                file_starts: vec![0],
                piece_length,
                total_pieces,
                total_size,
                piece_space_size: total_size,
                is_single_file: true,
                part_file: None,
                file_errors: Arc::new(RwLock::new(HashMap::new())),
            })
        } else if let Some(ref files) = info.files {
            if files.is_empty() {
                return Err("files list is empty".to_string());
            }

            let mut file_infos = Vec::with_capacity(files.len());
            let mut file_starts = Vec::with_capacity(files.len());
            let mut running_offset: u64 = 0;
            let mut computed_total_size: u64 = 0;

            for (i, entry) in files.iter().enumerate() {
                let start_byte = running_offset;
                let end_byte = start_byte + entry.length;

                if entry
                    .path
                    .first()
                    .is_some_and(|component| component == ".pad")
                {
                    running_offset = end_byte;
                    continue;
                }

                let pl = piece_length as u64;

                let start_piece = (start_byte / pl) as u32;
                let start_offset_in_piece = (start_byte % pl) as u32;

                let end_piece = if entry.length == 0 && start_byte == 0 || end_byte == 0 {
                    0
                } else {
                    ((end_byte - 1) / pl) as u32
                };
                let end_offset_in_piece = if entry.length == 0 {
                    0
                } else {
                    ((end_byte - 1) % pl + 1) as u32
                };

                // Build path using proper path separators
                let mut path_buf = base_dir.to_path_buf();
                for component in &entry.path {
                    path_buf.push(component);
                }
                let abs_path = path_buf;
                debug!(
                    "File[{}]: path={:?}, bytes=[{}..{}), pieces=[{}..{}] offsets=[{}..{})",
                    i,
                    entry.path,
                    start_byte,
                    end_byte,
                    start_piece,
                    end_piece,
                    start_offset_in_piece,
                    end_offset_in_piece
                );

                file_infos.push(FileInfo {
                    path: entry.path.clone(),
                    length: entry.length,
                    start_piece,
                    end_piece,
                    start_offset_in_piece,
                    end_offset_in_piece,
                    absolute_path: abs_path,
                    selected: true,
                });
                file_starts.push(start_byte);

                running_offset = end_byte;
                computed_total_size += entry.length;
            }

            info!(
                "Multi-file layout: {} files, total_size={}, pieces={}",
                file_infos.len(),
                computed_total_size,
                total_pieces
            );

            let live_files = file_infos
                .iter()
                .map(|f| LiveFileState {
                    path: f.path.clone(),
                    absolute_path: f.absolute_path.clone(),
                    selected: f.selected,
                })
                .collect();
            Ok(Self {
                base_dir: base_dir.to_path_buf(),
                files: file_infos,
                live_files: Arc::new(RwLock::new(live_files)),
                file_starts,
                piece_length,
                total_pieces,
                total_size: computed_total_size,
                piece_space_size: running_offset,
                is_single_file: false,
                part_file: None,
                file_errors: Arc::new(RwLock::new(HashMap::new())),
            })
        } else if let Some(ref files) = info.v2_files {
            if files.is_empty() {
                return Err("v2 file tree contains no files".to_string());
            }
            let mut file_infos = Vec::with_capacity(files.len());
            let mut file_starts = Vec::with_capacity(files.len());
            let mut running_offset = 0u64;
            let mut computed_total_size = 0u64;
            let pl = piece_length as u64;
            for (i, entry) in files.iter().enumerate() {
                // Kept, so that a file has the same number here and in the list of files.
                if entry.length > 0 {
                    running_offset = running_offset.div_ceil(pl) * pl;
                }
                let start_byte = running_offset;
                let end_byte = start_byte + entry.length;
                let mut path_buf = base_dir.to_path_buf();
                for component in &entry.path {
                    path_buf.push(component);
                }
                file_infos.push(FileInfo {
                    path: entry.path.clone(),
                    length: entry.length,
                    start_piece: (start_byte / pl) as u32,
                    end_piece: (end_byte.saturating_sub(1).max(start_byte) / pl) as u32,
                    start_offset_in_piece: 0,
                    end_offset_in_piece: match entry.length {
                        0 => 0,
                        _ => ((end_byte - 1) % pl + 1) as u32,
                    },
                    absolute_path: path_buf,
                    selected: true,
                });
                file_starts.push(start_byte);
                running_offset = end_byte;
                computed_total_size += entry.length;
                debug!(file_index = i, start_byte, end_byte, "v2 aligned file");
            }
            let live_files = file_infos
                .iter()
                .map(|f| LiveFileState {
                    path: f.path.clone(),
                    absolute_path: f.absolute_path.clone(),
                    selected: f.selected,
                })
                .collect();
            Ok(Self {
                base_dir: base_dir.to_path_buf(),
                files: file_infos,
                live_files: Arc::new(RwLock::new(live_files)),
                file_starts,
                piece_length,
                total_pieces: running_offset.div_ceil(pl) as u32,
                total_size: computed_total_size,
                piece_space_size: running_offset,
                is_single_file: false,
                part_file: None,
                file_errors: Arc::new(RwLock::new(HashMap::new())),
            })
        } else {
            Err("InfoDict has neither length nor files field".to_string())
        }
    }

    pub fn create_directories(&self) -> Result<(), String> {
        let only_selected = self.part_file.is_some();
        let live = self
            .live_files
            .read()
            .unwrap_or_else(std::sync::PoisonError::into_inner)
            .clone();
        for (i, file) in live.iter().enumerate() {
            if only_selected && !file.selected {
                continue;
            }
            if let Some(parent) = file.absolute_path.parent() {
                std::fs::create_dir_all(parent).map_err(|e| {
                    format!(
                        "Failed to create directory {:?} for file[{}] {:?}: {}",
                        parent, i, file.path, e
                    )
                })?;
                debug!("Created directory: {:?}", parent);
            }
        }
        Ok(())
    }

    /// With a part file, a folder that cannot be made is the error of the files in it only (#975).
    pub(crate) async fn create_directories_durable(&self) -> Result<(), String> {
        let only_selected = self.part_file.is_some();
        let live = self
            .live_files
            .read()
            .unwrap_or_else(std::sync::PoisonError::into_inner)
            .clone();
        for (i, file) in live.iter().enumerate() {
            if only_selected && !file.selected {
                continue;
            }
            if let Some(parent) = file.absolute_path.parent()
                && let Err(error) = crate::filesystem::durability::create_directories(parent).await
            {
                if !only_selected {
                    return Err(format!(
                        "Failed to durably create directory {:?} for file[{}] {:?}: {}",
                        parent, i, file.path, error
                    ));
                }
                self.set_file_error(i, format!("mkdir failed: {error}"));
            }
        }
        Ok(())
    }

    pub fn resolve_file_offset(
        &self,
        piece_idx: u32,
        offset_in_piece: u32,
    ) -> Option<(usize, u64)> {
        let global_byte = piece_idx as u64 * self.piece_length as u64 + offset_in_piece as u64;

        if global_byte >= self.piece_space_size || self.files.is_empty() {
            return None;
        }

        // Binary search on `file_starts`: find the first file with start > global_byte,
        // then walk backward past any zero-length files at the same start offset.
        let upper = self
            .file_starts
            .partition_point(|&start| start <= global_byte);
        let mut idx = upper;
        while idx > 0 {
            idx -= 1;
            let file_start = self.file_starts[idx];
            let file_end = file_start + self.files[idx].length;
            if global_byte >= file_start && global_byte < file_end {
                return Some((idx, global_byte - file_start));
            }
            if file_start < global_byte && self.files[idx].length > 0 {
                break;
            }
        }

        None
    }

    /// Not chosen, and without a part file: what a piece brings along is written into the file itself.
    #[cfg(windows)]
    pub(crate) fn is_left_out(&self, file_index: usize) -> bool {
        self.part_file.is_none() && !self.is_file_selected(file_index)
    }

    pub fn file_absolute_path(&self, file_index: usize) -> Option<PathBuf> {
        self.live_files
            .read()
            .unwrap_or_else(std::sync::PoisonError::into_inner)
            .get(file_index)
            .map(|f| f.absolute_path.clone())
    }

    /// Override the output path for one torrent file (shared across all clones).
    pub fn set_file_absolute_path_live(
        &self,
        file_index: usize,
        path: PathBuf,
    ) -> Result<(), String> {
        let mut live = self
            .live_files
            .write()
            .unwrap_or_else(std::sync::PoisonError::into_inner);
        let entry = live
            .get_mut(file_index)
            .ok_or_else(|| format!("invalid file index {file_index}"))?;
        entry.absolute_path = path.clone();
        let relative = path.strip_prefix(&self.base_dir).unwrap_or(&path);
        entry.path = relative
            .components()
            .filter_map(|component| match component {
                std::path::Component::Normal(value) => Some(value.to_string_lossy().into_owned()),
                _ => None,
            })
            .collect();
        Ok(())
    }

    /// Override the output path for one torrent file.
    ///
    /// Metalink torrent groups may map a torrent-relative `originalName` to a
    /// different user-visible path. The byte offsets remain those from the
    /// torrent; only the destination path changes.
    pub fn set_file_absolute_path(
        &mut self,
        file_index: usize,
        path: PathBuf,
    ) -> Result<(), String> {
        self.set_file_absolute_path_live(file_index, path.clone())?;
        let file = self
            .files
            .get_mut(file_index)
            .ok_or_else(|| format!("invalid file index {file_index}"))?;
        file.absolute_path = path.clone();
        let relative = path.strip_prefix(&self.base_dir).unwrap_or(&path);
        file.path = relative
            .components()
            .filter_map(|component| match component {
                std::path::Component::Normal(value) => Some(value.to_string_lossy().into_owned()),
                _ => None,
            })
            .collect();
        Ok(())
    }

    pub fn file_completed_bytes(&self, file_idx: usize, bitfield: &[u8]) -> u64 {
        let file = match self.files.get(file_idx) {
            Some(f) => f,
            None => return 0,
        };

        if file.length == 0 {
            return 0;
        }

        let pl = self.piece_length as u64;
        let mut completed: u64 = 0;

        for piece_idx in file.start_piece..=file.end_piece {
            let byte_index = piece_idx as usize / 8;
            let bit_index = 7 - (piece_idx as usize % 8);

            if byte_index >= bitfield.len() {
                break;
            }

            let is_complete = (bitfield[byte_index] >> bit_index) & 1 == 1;

            if !is_complete {
                continue;
            }

            if piece_idx == file.start_piece && piece_idx == file.end_piece {
                completed += file.length;
            } else if piece_idx == file.start_piece {
                let bytes_in_this_piece = pl - file.start_offset_in_piece as u64;
                completed += bytes_in_this_piece.min(file.length);
            } else if piece_idx == file.end_piece {
                completed += file.end_offset_in_piece as u64;
            } else {
                completed += pl;
            }
        }

        completed.min(file.length)
    }

    pub fn file_list(&self) -> Vec<TorrentFileEntry> {
        self.files
            .iter()
            .enumerate()
            .map(|(i, f)| TorrentFileEntry {
                index: i,
                path: f.path.join("/"),
                length: f.length,
                completed_length: 0,
            })
            .collect()
    }

    pub fn is_multi_file(&self) -> bool {
        !self.is_single_file
    }

    pub fn num_files(&self) -> usize {
        self.files.len()
    }

    pub fn total_size(&self) -> u64 {
        self.total_size
    }

    /// Number of payload bytes represented by a logical v2 piece. Alignment
    /// gaps are addressable but are not downloaded or written.
    pub fn content_bytes_in_piece(&self, piece_idx: u32) -> u64 {
        let start = piece_idx as u64 * self.piece_length as u64;
        let end = start + self.piece_length as u64;
        self.files
            .iter()
            .zip(&self.file_starts)
            .map(|(file, &file_start)| {
                let file_end = file_start + file.length;
                end.min(file_end).saturating_sub(start.max(file_start))
            })
            .sum()
    }

    /// Return the next logical byte in this piece that belongs to a file.
    /// `piece_length` means the remainder is alignment padding.
    pub fn next_content_offset(&self, piece_idx: u32, offset_in_piece: u32) -> u32 {
        let current = piece_idx as u64 * self.piece_length as u64 + offset_in_piece as u64;
        self.files
            .iter()
            .map(|file| file.start_piece as u64 * self.piece_length as u64)
            .filter(|&start| start > current)
            .map(|start| (start - piece_idx as u64 * self.piece_length as u64) as u32)
            .min()
            .unwrap_or(self.piece_length)
    }

    pub fn piece_space_size(&self) -> u64 {
        self.piece_space_size
    }

    pub fn piece_length(&self) -> u32 {
        self.piece_length
    }

    pub fn total_pieces(&self) -> u32 {
        self.total_pieces
    }

    pub fn get_file_info(&self, index: usize) -> Option<&FileInfo> {
        self.files.get(index)
    }

    pub fn with_part_file(mut self, part_file: Arc<PartFile>) -> Self {
        self.part_file = Some(part_file);
        self
    }

    pub fn set_part_file(&mut self, part_file: Option<Arc<PartFile>>) {
        self.part_file = part_file;
    }

    pub fn part_file(&self) -> Option<&Arc<PartFile>> {
        self.part_file.as_ref()
    }

    pub fn is_file_selected(&self, file_index: usize) -> bool {
        self.live_files
            .read()
            .unwrap_or_else(std::sync::PoisonError::into_inner)
            .get(file_index)
            .is_some_and(|f| f.selected)
    }

    pub fn set_file_selected_live(&self, file_index: usize, selected: bool) -> Result<(), String> {
        let mut live = self
            .live_files
            .write()
            .unwrap_or_else(std::sync::PoisonError::into_inner);
        let file = live
            .get_mut(file_index)
            .ok_or_else(|| format!("invalid file index {file_index}"))?;
        file.selected = selected;
        Ok(())
    }

    pub fn set_file_selected(&mut self, file_index: usize, selected: bool) -> Result<(), String> {
        self.set_file_selected_live(file_index, selected)?;
        if let Some(file) = self.files.get_mut(file_index) {
            file.selected = selected;
        }
        Ok(())
    }

    pub fn set_selected_files(&mut self, selected: &[bool]) {
        {
            let mut live = self
                .live_files
                .write()
                .unwrap_or_else(std::sync::PoisonError::into_inner);
            for (file, &is_sel) in live.iter_mut().zip(selected.iter()) {
                file.selected = is_sel;
            }
        }
        for (file, &is_sel) in self.files.iter_mut().zip(selected.iter()) {
            file.selected = is_sel;
        }
    }

    pub fn all_files_selected(&self) -> bool {
        self.live_files
            .read()
            .unwrap_or_else(std::sync::PoisonError::into_inner)
            .iter()
            .all(|f| f.selected)
    }

    pub fn file_errors_handle(&self) -> Arc<RwLock<HashMap<usize, String>>> {
        Arc::clone(&self.file_errors)
    }

    pub fn set_file_errors_handle(&mut self, handle: Arc<RwLock<HashMap<usize, String>>>) {
        self.file_errors = handle;
    }

    pub fn file_error(&self, file_index: usize) -> Option<String> {
        self.file_errors
            .read()
            .unwrap_or_else(std::sync::PoisonError::into_inner)
            .get(&file_index)
            .cloned()
    }

    pub fn set_file_error(&self, file_index: usize, error: String) {
        self.file_errors
            .write()
            .unwrap_or_else(std::sync::PoisonError::into_inner)
            .insert(file_index, error);
    }

    pub fn clear_file_error(&self, file_index: usize) {
        self.file_errors
            .write()
            .unwrap_or_else(std::sync::PoisonError::into_inner)
            .remove(&file_index);
    }

    pub fn clear_all_file_errors(&self) {
        self.file_errors
            .write()
            .unwrap_or_else(std::sync::PoisonError::into_inner)
            .clear();
    }

    pub fn any_selected_file_healthy(&self) -> bool {
        let live = self
            .live_files
            .read()
            .unwrap_or_else(std::sync::PoisonError::into_inner);
        let errors = self
            .file_errors
            .read()
            .unwrap_or_else(std::sync::PoisonError::into_inner);
        live.iter()
            .enumerate()
            .any(|(idx, f)| f.selected && !errors.contains_key(&idx))
    }

    pub fn first_selected_file_error(&self) -> Option<String> {
        let live = self
            .live_files
            .read()
            .unwrap_or_else(std::sync::PoisonError::into_inner);
        let errors = self
            .file_errors
            .read()
            .unwrap_or_else(std::sync::PoisonError::into_inner);
        live.iter()
            .enumerate()
            .find_map(|(idx, f)| f.selected.then(|| errors.get(&idx).cloned()).flatten())
    }

    pub fn is_file_healthy(&self, file_index: usize) -> bool {
        self.file_errors
            .read()
            .unwrap_or_else(std::sync::PoisonError::into_inner)
            .get(&file_index)
            .is_none()
    }

    pub fn piece_has_healthy_selected_file(&self, piece_idx: u32) -> bool {
        let live = self
            .live_files
            .read()
            .unwrap_or_else(std::sync::PoisonError::into_inner);
        let errors = self
            .file_errors
            .read()
            .unwrap_or_else(std::sync::PoisonError::into_inner);
        self.files_overlapping_piece(piece_idx)
            .into_iter()
            .any(|idx| live[idx].selected && !errors.contains_key(&idx))
    }

    /// Pieces needed by at least one selected file that currently has no error.
    pub fn healthy_selected_pieces(&self) -> Vec<u32> {
        let live = self
            .live_files
            .read()
            .unwrap_or_else(std::sync::PoisonError::into_inner);
        let errors = self
            .file_errors
            .read()
            .unwrap_or_else(std::sync::PoisonError::into_inner);
        let mut needed = vec![false; self.total_pieces as usize];
        for (idx, file) in self.files.iter().enumerate() {
            if !live[idx].selected || errors.contains_key(&idx) || file.length == 0 {
                continue;
            }
            for p in file.start_piece..=file.end_piece {
                if let Some(slot) = needed.get_mut(p as usize) {
                    *slot = true;
                }
            }
        }
        needed
            .into_iter()
            .enumerate()
            .filter_map(|(p, want)| want.then_some(p as u32))
            .collect()
    }

    /// Returns whether any file overlapping `piece_idx` still relies on the
    /// part file (either unselected or currently errored).
    pub fn piece_needs_part_file(&self, piece_idx: u32) -> bool {
        let live = self
            .live_files
            .read()
            .unwrap_or_else(std::sync::PoisonError::into_inner);
        let errors = self
            .file_errors
            .read()
            .unwrap_or_else(std::sync::PoisonError::into_inner);
        self.files_overlapping_piece(piece_idx)
            .into_iter()
            .any(|idx| !live[idx].selected || errors.contains_key(&idx))
    }

    /// Returns whether all non-padding bytes of `piece_idx` are currently
    /// available either in the part file (for unselected/errored files) or on
    /// disk at each file's destination path (Point 2 & Point 3).
    pub async fn piece_bytes_available(&self, piece_idx: u32) -> bool {
        let pl = u64::from(self.piece_length);
        let piece_start = u64::from(piece_idx) * pl;
        let piece_end = (piece_start + pl).min(self.piece_space_size);
        for file_idx in self.files_overlapping_piece(piece_idx) {
            let file = &self.files[file_idx];
            let selected = self.is_file_selected(file_idx);
            let Some(abs_path) = self.file_absolute_path(file_idx) else {
                return false;
            };
            let file_start = self.file_starts[file_idx];
            let file_end = file_start + file.length;
            let overlap_start = file_start.max(piece_start);
            let overlap_end = file_end.min(piece_end);
            if overlap_start >= overlap_end {
                continue;
            }
            let offset_in_piece = (overlap_start - piece_start) as u32;
            let len = (overlap_end - overlap_start) as u32;
            let file_offset = overlap_start - file_start;
            let need_end = file_offset + u64::from(len);

            let in_part = if (!selected || !self.is_file_healthy(file_idx))
                && let Some(pf) = self.part_file.as_ref()
            {
                pf.has_piece_range(piece_idx, offset_in_piece, len).await
            } else {
                false
            };
            if in_part {
                continue;
            }
            let on_disk = std::fs::metadata(&abs_path)
                .map(|m| m.len() >= need_end)
                .unwrap_or(false);
            if !on_disk {
                return false;
            }
        }
        true
    }

    pub fn files_overlapping_piece(&self, piece_idx: u32) -> Vec<usize> {
        let piece_start = u64::from(piece_idx) * u64::from(self.piece_length);
        let piece_end = (piece_start + u64::from(self.piece_length)).min(self.piece_space_size);
        if piece_start >= piece_end || self.files.is_empty() {
            return Vec::new();
        }
        let first_after = self.file_starts.partition_point(|&start| start < piece_end);
        let mut idx = self
            .file_starts
            .partition_point(|&start| start <= piece_start)
            .saturating_sub(1);
        let mut result = Vec::new();
        while idx < first_after {
            let file_start = self.file_starts[idx];
            let file_end = file_start + self.files[idx].length;
            if self.files[idx].length > 0 && file_end > piece_start && file_start < piece_end {
                result.push(idx);
            }
            idx += 1;
        }
        result
    }

    pub fn piece_has_unselected_file(&self, piece_idx: u32) -> bool {
        let live = self
            .live_files
            .read()
            .unwrap_or_else(std::sync::PoisonError::into_inner);
        self.files_overlapping_piece(piece_idx)
            .into_iter()
            .any(|idx| !live[idx].selected)
    }

    /// Make file `file_index` wanted at `path`: copy any bytes already stored
    /// in the part file to `path`, sync the destination file, and only then
    /// free part-file slots that no remaining unselected or errored file needs.
    pub(crate) async fn select_file_at(
        &self,
        file_index: usize,
        path: PathBuf,
        budget: Option<&Arc<OpenFileBudget>>,
    ) -> Result<bool, String> {
        self.set_file_absolute_path_live(file_index, path)?;
        self.set_file_selected_live(file_index, true)?;
        self.clear_file_error(file_index);
        if self.part_file.is_some()
            && let Some(folder) = self.file_absolute_path(file_index).as_deref().and_then(Path::parent)
        {
            let made = crate::filesystem::durability::create_directories(folder).await;
            made.map_err(|error| format!("mkdir failed: {error}"))?;
        }
        self.copy_file_from_part_file(file_index, budget).await
    }

    /// Make file `file_index` unwanted: later pieces of it go to the part file,
    /// while bytes already written to its path stay where they are.
    pub fn deselect_file(&self, file_index: usize) -> Result<(), String> {
        self.set_file_selected_live(file_index, false)
    }

    /// Copy any bytes of currently selected files that reside in the part file
    /// into their destination paths, sync each written file, and free slots
    /// that no unselected or errored file needs.
    ///
    /// Never stops at the first file error: records each failing file's error,
    /// keeps its part-file slots, and returns `(any_copied, failed_file_indices)`.
    pub(crate) async fn import_selected_files_from_part_file(
        &self,
        budget: Option<&Arc<OpenFileBudget>>,
    ) -> (bool, Vec<usize>) {
        if self.part_file.is_none() {
            return (false, Vec::new());
        }
        let mut any_copied = false;
        let mut failed_files = Vec::new();
        for idx in 0..self.files.len() {
            if !self.is_file_selected(idx) {
                continue;
            }
            match self.copy_file_from_part_file(idx, budget).await {
                Ok(copied) => {
                    if copied {
                        any_copied = true;
                    }
                }
                Err(error) => {
                    self.set_file_error(idx, error);
                    failed_files.push(idx);
                }
            }
        }
        (any_copied, failed_files)
    }

    async fn copy_file_from_part_file(
        &self,
        file_index: usize,
        budget: Option<&Arc<OpenFileBudget>>,
    ) -> Result<bool, String> {
        let Some(pf) = self.part_file.as_ref() else {
            return Ok(false);
        };
        let file = self
            .files
            .get(file_index)
            .ok_or_else(|| format!("invalid file index {file_index}"))?;
        if file.length == 0 {
            return Ok(false);
        }

        let pl = u64::from(self.piece_length);
        let file_start = self.file_starts[file_index];
        let file_end = file_start + file.length;

        let mut copied_pieces = Vec::new();
        let mut dest_file: Option<tokio::fs::File> = None;

        for piece_idx in file.start_piece..=file.end_piece {
            let piece_start = u64::from(piece_idx) * pl;
            let piece_end = (piece_start + pl).min(self.piece_space_size);
            let overlap_start = file_start.max(piece_start);
            let overlap_end = file_end.min(piece_end);
            if overlap_start >= overlap_end {
                continue;
            }
            let offset_in_piece = (overlap_start - piece_start) as u32;
            let len = (overlap_end - overlap_start) as u32;
            let file_offset = overlap_start - file_start;

            // Point 1: only copy ranges that were actually written to the slot.
            if !pf.has_piece_range(piece_idx, offset_in_piece, len).await {
                continue;
            }

            let bytes = match pf
                .read_piece_range(piece_idx, offset_in_piece, len, budget)
                .await
            {
                Ok(Some(bytes)) => bytes,
                Ok(None) => {
                    return Err(format!(
                        "part file slot for piece {piece_idx} is unreadable or truncated"
                    ));
                }
                Err(e) => return Err(format!("part file read failed: {e}")),
            };

            if dest_file.is_none() {
                let abs_path = self
                    .file_absolute_path(file_index)
                    .ok_or_else(|| format!("invalid file index {file_index}"))?;
                if let Some(parent) = abs_path.parent()
                    && !parent.as_os_str().is_empty()
                {
                    tokio::fs::create_dir_all(parent)
                        .await
                        .map_err(|e| format!("create_dir_all failed: {e}"))?;
                }
                let f = tokio::fs::OpenOptions::new()
                    .create(true)
                    .read(true)
                    .write(true)
                    .open(&abs_path)
                    .await
                    .map_err(|e| format!("open destination failed: {e}"))?;
                dest_file = Some(f);
            }

            use std::io::SeekFrom;
            use tokio::io::{AsyncSeekExt, AsyncWriteExt};
            let f = dest_file.as_mut().unwrap();
            f.seek(SeekFrom::Start(file_offset))
                .await
                .map_err(|e| format!("seek destination failed: {e}"))?;
            f.write_all(&bytes)
                .await
                .map_err(|e| format!("write destination failed: {e}"))?;
            copied_pieces.push(piece_idx);
        }

        if let Some(f) = dest_file {
            f.sync_all()
                .await
                .map_err(|e| format!("sync destination failed: {e}"))?;
            drop(f);
            for piece_idx in copied_pieces {
                if !self.piece_needs_part_file(piece_idx) {
                    pf.free_piece(piece_idx, budget)
                        .await
                        .map_err(|e| format!("part file free failed: {e}"))?;
                }
            }
            return Ok(true);
        }

        Ok(false)
    }
}

#[cfg(test)]
#[path = "file_layout/tests.rs"]
mod tests;
