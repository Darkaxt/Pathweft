//! Seam between live file selection (Part 1) and per-file layout / part file (Part 2).
//!
//! Part 2 (`torrent-places`) owns `MultiFileLayout` and `part_file.rs` and provides
//! making file `N` wanted at path `P` and making file `N` unwanted. Live selection
//! calls through this single trait so the manager can connect Part 2 without
//! touching Part 1's selection loop.

use std::path::Path;
use std::sync::Arc;

use crate::download::DownloadContext;
use crate::error::Result;

/// Hook for per-file layout transitions when a running torrent widens or narrows.
pub trait FileLayoutSelectionSeam: Send + Sync {
    /// Make 0-based `file_index` wanted, optionally at a specific target `path`.
    fn make_file_wanted(&mut self, file_index: usize, path: Option<&Path>) -> Result<()>;

    /// Make 0-based `file_index` unwanted.
    fn make_file_unwanted(&mut self, file_index: usize) -> Result<()>;
}

/// Default implementation preserving today's behavior on `DownloadContext`.
pub struct DefaultFileLayoutSelectionSeam {
    context: Option<Arc<DownloadContext>>,
}

impl DefaultFileLayoutSelectionSeam {
    pub fn new(context: Option<Arc<DownloadContext>>) -> Self {
        Self { context }
    }
}

impl FileLayoutSelectionSeam for DefaultFileLayoutSelectionSeam {
    fn make_file_wanted(&mut self, file_index: usize, _path: Option<&Path>) -> Result<()> {
        if let Some(ctx) = &self.context
            && let Some(entry) = ctx.get_file_entries().get(file_index)
        {
            entry.set_requested_live(true);
        }
        Ok(())
    }

    fn make_file_unwanted(&mut self, file_index: usize) -> Result<()> {
        if let Some(ctx) = &self.context
            && let Some(entry) = ctx.get_file_entries().get(file_index)
        {
            entry.set_requested_live(false);
        }
        Ok(())
    }
}
