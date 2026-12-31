use crate::engine::bittorrent::torrent::file_layout::MultiFileLayout;
use crate::error::{Aria2Error, FatalError, Result};
use crate::filesystem::disk_writer::SeekableDiskWriter;
use crate::filesystem::open_file_budget::OpenFileBudget;
use crate::filesystem::positioned_disk_writer::PositionedDiskWriter;
use std::collections::{HashMap, hash_map::Entry};
#[cfg(test)]
use std::ops::Range;
use std::sync::Arc;

// ======================================================================
// Multi-File Writer
// ======================================================================

/// Coalesced write entry: tracks (file_index, file_offset, data) for batched I/O.
///
/// Adjacent writes to the same file within [`COALESCE_GAP`] bytes are merged
/// into a single larger write, reducing the number of `seek` + `write_all`
/// syscalls.
struct CoalescedWrite {
    file_idx: usize,
    file_offset: u64,
    piece_offset: u32,
    data: bytes::Bytes,
}

fn map_part_file_io_error(path: &std::path::Path, error: std::io::Error) -> Aria2Error {
    match error.kind() {
        std::io::ErrorKind::PermissionDenied => Aria2Error::Fatal(FatalError::PermissionDenied {
            path: path.display().to_string(),
        }),
        _ => Aria2Error::Fatal(FatalError::Config(format!(
            "part file write failed ({}): {error}",
            path.display()
        ))),
    }
}

/// Maximum gap (in bytes) between two writes to the same file that will still
/// be coalesced into a single write operation.  Gaps are zero-filled so that
/// the resulting sparse region is correct on disk.
const COALESCE_GAP: u64 = 4096;

#[cfg(test)]
fn coalesced_file_batches(file_indices: &[usize], max_open_files: usize) -> Vec<Range<usize>> {
    let max_open_files = max_open_files.max(1);
    let mut batches = Vec::new();
    let mut start = 0;

    while start < file_indices.len() {
        let end = file_batch_end(file_indices, start, max_open_files);

        batches.push(start..end);
        start = end;
    }

    batches
}

fn file_batch_end(file_indices: &[usize], start: usize, max_open_files: usize) -> usize {
    let mut end = start;
    let mut unique_files = 0usize;
    let mut previous_file = None;

    while end < file_indices.len() {
        let file_idx = file_indices[end];
        if previous_file != Some(file_idx) {
            if unique_files == max_open_files {
                break;
            }
            unique_files += 1;
            previous_file = Some(file_idx);
        }
        end += 1;
    }
    end
}

/// Writes a completed piece's data across multiple files in a multi-file torrent.
///
/// Handles cross-file boundary cases where a single piece spans multiple files.
/// Each file is opened once, written to at the correct offsets, then flushed.
///
/// # Arguments
/// * `layout` - The multi-file layout defining file boundaries
/// * `piece_idx` - Index of the piece being written
/// * `piece_data` - Complete piece data to write
/// * `_piece_length` - Standard piece length (reserved for future use)
///
/// # Errors
/// Returns error if file open, seek, write, or flush operations fail.
pub async fn write_piece_to_multi_files(
    layout: &MultiFileLayout,
    piece_idx: u32,
    piece_data: &[u8],
    _piece_length: u32,
) -> Result<()> {
    let mut file_writers: HashMap<usize, PositionedDiskWriter> = HashMap::new();

    let mut data_offset = 0usize;
    while data_offset < piece_data.len() {
        let piece_offset = data_offset as u32;

        if let Some((file_idx, file_offset)) = layout.resolve_file_offset(piece_idx, piece_offset) {
            let file_info = layout.get_file_info(file_idx).ok_or_else(|| {
                Aria2Error::Fatal(FatalError::Config("invalid file index".to_string()))
            })?;

            let bytes_available_in_file = file_info.length.saturating_sub(file_offset);
            let bytes_remaining_in_piece = (piece_data.len() - data_offset) as u64;
            let write_len = bytes_available_in_file.min(bytes_remaining_in_piece) as usize;

            if write_len == 0 {
                break;
            }

            let chunk = &piece_data[data_offset..data_offset + write_len];

            if (!layout.is_file_selected(file_idx) || !layout.is_file_healthy(file_idx))
                && let Some(part_file) = layout.part_file()
            {
                part_file
                    .stage_piece_range(piece_idx, piece_offset, chunk, None)
                    .await
                    .map_err(|error| map_part_file_io_error(part_file.path(), error))?;
                data_offset += write_len;
                continue;
            }

            let file_path = layout
                .file_absolute_path(file_idx)
                .ok_or_else(|| {
                    Aria2Error::Fatal(FatalError::Config("invalid file index".to_string()))
                })?
                .to_path_buf();

            if let std::collections::hash_map::Entry::Vacant(e) = file_writers.entry(file_idx) {
                if let Some(parent) = file_path.parent()
                    && !parent.as_os_str().is_empty()
                    && !parent.exists()
                    && let Err(error) = tokio::fs::create_dir_all(parent).await
                {
                    let msg = format!("mkdir failed: {error}");
                    layout.set_file_error(file_idx, msg.clone());
                    return Err(Aria2Error::FileIo(msg));
                }
                // NOTE: Do NOT use .truncate(true) — it would destroy existing
                // file content from previously completed pieces (data corruption
                // on partial / resumed downloads).  We seek + write at the
                // correct offset, so the file must be opened for random-access
                // writing without truncation (matching C++ aria2 behavior).
                let mut writer = PositionedDiskWriter::new(&file_path, None);
                if let Err(error) = writer.open().await {
                    let msg = format!("open failed: {error}");
                    layout.set_file_error(file_idx, msg.clone());
                    return Err(Aria2Error::FileIo(msg));
                }
                e.insert(writer);
            }

            let writer = file_writers
                .get_mut(&file_idx)
                .expect("file writer was just inserted above and must exist");
            if let Err(error) = writer.write_at(file_offset, chunk).await {
                let msg = format!("write failed: {error}");
                layout.set_file_error(file_idx, msg.clone());
                return Err(Aria2Error::FileIo(msg));
            }

            data_offset += write_len;
        } else {
            let next = layout.next_content_offset(piece_idx, piece_offset);
            let skip = (next - piece_offset).min((piece_data.len() - data_offset) as u32);
            data_offset += skip as usize;
        }
    }

    for (_, mut writer) in file_writers {
        writer.flush().await.map_err(|error| {
            Aria2Error::Fatal(FatalError::Config(format!("flush failed: {error}")))
        })?;
    }

    if let Some(part_file) = layout.part_file() {
        part_file
            .commit_piece(piece_idx, None)
            .await
            .map_err(|error| map_part_file_io_error(part_file.path(), error))?;
    }

    Ok(())
}

// ======================================================================
// Coalesced Multi-File Writer  (Phase 14 / Task I4)
// ======================================================================

/// Writes a completed piece's data across multiple files using **coalesced
/// writes** to reduce the number of `seek` + `write` syscalls.
///
/// # Algorithm
///
/// 1. **Collect** – iterate over `piece_data`, resolve each byte-range to
///    `(file_idx, file_offset)`, and push a raw write entry.
/// 2. **Sort** – order entries by `(file_idx, file_offset)` so that
///    adjacent regions are neighbours.
/// 3. **Coalesce** – merge consecutive writes to the **same file** whose
///    start offset is within `COALESCE_GAP` bytes of the previous write's
///    end.  Any gap is zero-filled (sparse region).
/// 4. **Execute** – open each unique file **once**, seek + write_all per
///    coalesced entry, then flush.
///
/// # When to use
///
/// Prefer this function over [`write_piece_to_multi_files`] for production
/// downloads where a piece may span many files or many small write
/// operations would otherwise occur.  The original function is retained for
/// reference and as a simpler implementation.
///
/// # Arguments
/// * `layout`      – The multi-file layout defining file boundaries.
/// * `piece_idx`   – Index of the piece being written.
/// * `piece_data`  – Complete piece data to write.
/// * `_piece_length` – Standard piece length (reserved for future use).
pub async fn write_piece_to_multi_files_coalesced(
    layout: &MultiFileLayout,
    piece_idx: u32,
    piece_data: &bytes::Bytes,
    _piece_length: u32,
) -> Result<()> {
    write_piece_to_multi_files_coalesced_with_limit(
        layout,
        piece_idx,
        piece_data,
        _piece_length,
        usize::MAX,
    )
    .await
}

/// Same as [`write_piece_to_multi_files_coalesced`] but limits the number of
/// simultaneously open torrent files.
pub async fn write_piece_to_multi_files_coalesced_with_limit(
    layout: &MultiFileLayout,
    piece_idx: u32,
    piece_data: &bytes::Bytes,
    _piece_length: u32,
    max_open_files: usize,
) -> Result<()> {
    write_piece_range_to_multi_files_coalesced_with_limit(
        layout,
        piece_idx,
        0,
        piece_data,
        max_open_files,
        None,
        true,
    )
    .await
    .map(|_| ())
}

/// Same write path as [`write_piece_to_multi_files_coalesced_with_limit`],
/// returning the torrent file indices that were actually modified so the BT
/// checkpoint owner can sync only dirty payload files.
pub(crate) async fn write_piece_to_multi_files_coalesced_with_limit_tracked(
    layout: &MultiFileLayout,
    piece_idx: u32,
    piece_data: &bytes::Bytes,
    _piece_length: u32,
    max_open_files: usize,
) -> Result<Vec<usize>> {
    write_piece_range_to_multi_files_coalesced_with_limit(
        layout,
        piece_idx,
        0,
        piece_data,
        max_open_files,
        None,
        true,
    )
    .await
}

/// Writes one received block at its offset within a torrent piece.
pub(crate) async fn write_piece_block_to_multi_files(
    layout: &MultiFileLayout,
    piece_idx: u32,
    block_offset: u32,
    block_data: &bytes::Bytes,
    max_open_files: usize,
) -> Result<Vec<usize>> {
    write_piece_range_to_multi_files_coalesced_with_limit(
        layout,
        piece_idx,
        block_offset,
        block_data,
        max_open_files,
        None,
        false,
    )
    .await
}

pub(crate) async fn write_piece_to_multi_files_coalesced_with_budget_tracked(
    layout: &MultiFileLayout,
    piece_idx: u32,
    piece_data: &bytes::Bytes,
    budget: &Arc<OpenFileBudget>,
) -> Result<Vec<usize>> {
    write_piece_range_to_multi_files_coalesced_with_limit(
        layout,
        piece_idx,
        0,
        piece_data,
        usize::MAX,
        Some(budget),
        true,
    )
    .await
}

pub(crate) async fn write_piece_block_to_multi_files_with_budget(
    layout: &MultiFileLayout,
    piece_idx: u32,
    block_offset: u32,
    block_data: &bytes::Bytes,
    budget: &Arc<OpenFileBudget>,
) -> Result<Vec<usize>> {
    write_piece_range_to_multi_files_coalesced_with_limit(
        layout,
        piece_idx,
        block_offset,
        block_data,
        usize::MAX,
        Some(budget),
        false,
    )
    .await
}

/// Otherwise NTFS gives the new file all the space before its first byte. Other file systems have only that way.
#[cfg(windows)]
fn make_sparse(writer: &PositionedDiskWriter) {
    if let Some(handle) = writer.raw_handle()
        && let Err(error) = crate::filesystem::sparse_file::mark(handle)
    {
        tracing::debug!(%error, "A file that is not chosen takes its full space");
    }
}

async fn write_piece_range_to_multi_files_coalesced_with_limit(
    layout: &MultiFileLayout,
    piece_idx: u32,
    start_offset: u32,
    piece_data: &bytes::Bytes,
    max_open_files: usize,
    budget: Option<&Arc<OpenFileBudget>>,
    commit_part_file: bool,
) -> Result<Vec<usize>> {
    // ------------------------------------------------------------------
    // Phase 1: Collect all raw write operations
    // ------------------------------------------------------------------
    // bytes::Bytes::slice() is zero-copy (just bumps the refcount),
    // avoiding a full data clone for each file boundary.
    let mut raw_writes: Vec<(usize, u64, u32, bytes::Bytes)> = Vec::new();
    let mut part_writes: Vec<(u32, bytes::Bytes)> = Vec::new();
    let mut data_offset = 0usize;

    while data_offset < piece_data.len() {
        let piece_offset = start_offset.saturating_add(data_offset as u32);
        if let Some((file_idx, file_offset)) = layout.resolve_file_offset(piece_idx, piece_offset) {
            let file_info = layout.get_file_info(file_idx).ok_or_else(|| {
                Aria2Error::Fatal(FatalError::Config("invalid file index".to_string()))
            })?;

            let bytes_available = file_info.length.saturating_sub(file_offset);
            let bytes_remaining = (piece_data.len() - data_offset) as u64;
            let write_len = bytes_available.min(bytes_remaining) as usize;

            if write_len > 0 {
                let slice = piece_data.slice(data_offset..data_offset + write_len);
                if (!layout.is_file_selected(file_idx) || !layout.is_file_healthy(file_idx))
                    && layout.part_file().is_some()
                {
                    part_writes.push((piece_offset, slice));
                } else {
                    raw_writes.push((file_idx, file_offset, piece_offset, slice));
                }
                data_offset += write_len;
            } else {
                break;
            }
        } else {
            let next_content = layout.next_content_offset(piece_idx, piece_offset);
            let skip = next_content
                .saturating_sub(piece_offset)
                .min((piece_data.len() - data_offset) as u32) as usize;
            if skip == 0 {
                break;
            }
            data_offset += skip;
        }
    }

    if let Some(part_file) = layout.part_file() {
        for (piece_offset, slice) in part_writes {
            part_file
                .stage_piece_range(piece_idx, piece_offset, &slice, budget)
                .await
                .map_err(|error| map_part_file_io_error(part_file.path(), error))?;
        }
    }

    // ------------------------------------------------------------------
    // Phase 2: Sort by (file_idx, file_offset)
    // ------------------------------------------------------------------
    raw_writes.sort_by(|a, b| a.0.cmp(&b.0).then(a.1.cmp(&b.1)));

    // ------------------------------------------------------------------
    // Phase 3: Coalesce adjacent writes within COALESCE_GAP
    // ------------------------------------------------------------------
    // For the common case (no coalescing needed), we keep the zero-copy
    // bytes::Bytes slice. When coalescing is required, we switch to
    // BytesMut for efficient concatenation, then freeze back to Bytes.
    let mut coalesced: Vec<CoalescedWrite> = Vec::new();

    for (file_idx, file_offset, piece_offset, data) in raw_writes {
        if let Some(last) = coalesced.last_mut() {
            let last_end = last.file_offset + last.data.len() as u64;
            if last.file_idx == file_idx && file_offset <= last_end + COALESCE_GAP {
                // Need to concatenate — switch to BytesMut for this entry
                let mut buf = bytes::BytesMut::from(last.data.as_ref());
                if file_offset > last_end {
                    // Fill gap with zeros (sparse region)
                    let gap = (file_offset - last_end) as usize;
                    buf.resize(buf.len() + gap, 0u8);
                }
                buf.extend_from_slice(&data);
                last.data = buf.freeze();
                continue;
            }
        }
        coalesced.push(CoalescedWrite {
            file_idx,
            file_offset,
            piece_offset,
            data,
        });
    }

    // ------------------------------------------------------------------
    // Phase 4: Execute coalesced writes (one open per unique file).
    //
    // A positioned writer removes the seek + write pair from every operation
    // and forwards the Bytes slice directly to pwrite/seek_write. This keeps
    // cross-file writes on the same non-blocking disk path as single-file BT
    // downloads.
    // ------------------------------------------------------------------
    let file_indices: Vec<_> = coalesced.iter().map(|write| write.file_idx).collect();
    let mut touched_file_indices = Vec::new();
    for &file_index in &file_indices {
        if touched_file_indices.last() != Some(&file_index) {
            touched_file_indices.push(file_index);
        }
    }
    let mut batch_start = 0;
    let mut processed_unique_files = 0;
    while batch_start < coalesced.len() {
        let batch_request = max_open_files
            .max(1)
            .min(touched_file_indices.len() - processed_unique_files);
        let reservation = if let Some(budget) = budget {
            Some(budget.reserve_up_to(batch_request).await)
        } else {
            None
        };
        let batch_limit = reservation
            .as_ref()
            .map_or(batch_request, |reservation| reservation.permits());
        let batch_end = file_batch_end(&file_indices, batch_start, batch_limit);
        let batch = batch_start..batch_end;
        let mut file_writers: HashMap<usize, PositionedDiskWriter> = HashMap::new();
        let mut first_file_error: Option<String> = None;
        let mut failed_writes: Vec<(usize, u32, bytes::Bytes)> = Vec::new();

        for cw in &coalesced[batch.clone()] {
            let file_path = layout
                .file_absolute_path(cw.file_idx)
                .ok_or_else(|| {
                    Aria2Error::Fatal(FatalError::Config("invalid file index".to_string()))
                })?
                .to_path_buf();

            let writer = match file_writers.entry(cw.file_idx) {
                Entry::Occupied(entry) => entry.into_mut(),
                Entry::Vacant(entry) => {
                    if let Some(parent) = file_path.parent()
                        && !parent.as_os_str().is_empty()
                        && !parent.exists()
                        && let Err(error) = tokio::fs::create_dir_all(parent).await
                    {
                        let msg = format!("mkdir failed: {error}");
                        layout.set_file_error(cw.file_idx, msg.clone());
                        failed_writes.push((cw.file_idx, cw.piece_offset, cw.data.clone()));
                        if first_file_error.is_none() {
                            first_file_error = Some(msg);
                        }
                        continue;
                    }
                    let mut writer = PositionedDiskWriter::new(&file_path, None);
                    if let Err(error) = writer.open().await {
                        let msg = format!("open failed: {error}");
                        // #971: another file has come there. The download puts its own elsewhere, so that one has no error.
                        if !matches!(error, Aria2Error::FileAlreadyExists(_)) {
                            layout.set_file_error(cw.file_idx, msg.clone());
                        }
                        failed_writes.push((cw.file_idx, cw.piece_offset, cw.data.clone()));
                        if first_file_error.is_none() {
                            first_file_error = Some(msg);
                        }
                        continue;
                    }
                    entry.insert(writer)
                }
            };
            #[cfg(windows)]
            if layout.is_left_out(cw.file_idx) && writer.len().await.is_ok_and(|length| length == 0)
            {
                make_sparse(writer);
            }
            if let Err(error) = writer.write_bytes_at(cw.file_offset, cw.data.clone()).await {
                let msg = format!("write failed: {error}");
                layout.set_file_error(cw.file_idx, msg.clone());
                failed_writes.push((cw.file_idx, cw.piece_offset, cw.data.clone()));
                if first_file_error.is_none() {
                    first_file_error = Some(msg);
                }
            }
        }

        for (file_idx, mut writer) in file_writers {
            if let Err(error) = writer.flush().await {
                let msg = format!("flush failed: {error}");
                layout.set_file_error(file_idx, msg.clone());
                for cw in &coalesced[batch.clone()] {
                    if cw.file_idx == file_idx {
                        failed_writes.push((cw.file_idx, cw.piece_offset, cw.data.clone()));
                    }
                }
                if first_file_error.is_none() {
                    first_file_error = Some(msg);
                }
            }
        }
        drop(reservation);
        if let Some(error) = first_file_error {
            // Point 5: if a healthy selected file shares this piece and a part
            // file is active, route the failed file's bytes into the part file
            // so the piece completes and the healthy neighbour can finish.
            if let Some(part_file) = layout.part_file()
                && layout.piece_has_healthy_selected_file(piece_idx)
            {
                let mut failed_indices = std::collections::HashSet::new();
                for (file_idx, piece_offset, data) in failed_writes {
                    failed_indices.insert(file_idx);
                    part_file
                        .stage_piece_range(piece_idx, piece_offset, &data, budget)
                        .await
                        .map_err(|e| map_part_file_io_error(part_file.path(), e))?;
                }
                touched_file_indices.retain(|idx| !failed_indices.contains(idx));
            } else {
                return Err(Aria2Error::FileIo(error));
            }
        }
        processed_unique_files += file_indices[batch.clone()]
            .windows(2)
            .filter(|pair| pair[0] != pair[1])
            .count()
            + 1;
        batch_start = batch_end;
    }

    if commit_part_file && let Some(part_file) = layout.part_file() {
        part_file
            .commit_piece(piece_idx, budget)
            .await
            .map_err(|e| map_part_file_io_error(part_file.path(), e))?;
    }

    Ok(touched_file_indices)
}

#[cfg(test)]
mod tests {
    use super::{coalesced_file_batches, write_piece_to_multi_files_coalesced_with_budget_tracked};
    use crate::engine::bittorrent::torrent::file_layout::MultiFileLayout;
    use crate::filesystem::open_file_budget::OpenFileBudget;

    #[tokio::test]
    async fn process_budget_splits_a_piece_across_more_files_than_the_limit() {
        use aria2_protocol::bittorrent::torrent::parser::{FileEntry, InfoDict};

        let info = InfoDict {
            name: "budgeted".to_string(),
            piece_length: 9,
            pieces: vec![[0; 20]],
            length: None,
            files: Some(
                ["a", "b", "c"]
                    .into_iter()
                    .map(|name| FileEntry {
                        length: 3,
                        path: vec![name.to_string()],
                    })
                    .collect(),
            ),
            private: None,
            meta_version: None,
            v2_files: None,
            pieces_root: None,
        };
        let output = tempfile::tempdir().expect("temporary output directory");
        let layout = MultiFileLayout::from_info_dict(&info, output.path()).unwrap();
        layout.create_directories().unwrap();
        let budget = OpenFileBudget::new(1);
        let payload = bytes::Bytes::from_static(b"abcdefghi");

        let touched =
            write_piece_to_multi_files_coalesced_with_budget_tracked(&layout, 0, &payload, &budget)
                .await
                .expect("budgeted multi-file piece write");

        assert_eq!(touched, vec![0, 1, 2]);
        for (index, expected) in [b"abc".as_slice(), b"def".as_slice(), b"ghi".as_slice()]
            .into_iter()
            .enumerate()
        {
            let path = layout.file_absolute_path(index).unwrap();
            assert_eq!(std::fs::read(path).unwrap(), expected);
        }
    }

    #[test]
    fn max_open_files_splits_coalesced_writes_by_unique_file() {
        assert_eq!(
            coalesced_file_batches(&[0, 0, 1, 2, 2, 3], 2),
            vec![0..3, 3..6]
        );
        assert_eq!(
            coalesced_file_batches(&[0, 0, 1, 2], 1),
            vec![0..2, 2..3, 3..4]
        );
    }
}
