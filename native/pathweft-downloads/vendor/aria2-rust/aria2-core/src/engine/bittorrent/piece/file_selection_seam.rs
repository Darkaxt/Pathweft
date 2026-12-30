//! Seam between live file selection (Part 1) and per-file layout / part file (Part 2).
//!
//! Live selection calls through [`FileLayoutSelectionSeam`] whenever a running
//! torrent widens, narrows, or changes a file's destination place.

use std::path::Path;
use std::sync::Arc;

use async_trait::async_trait;

use crate::download::DownloadContext;
use crate::engine::bittorrent::torrent::file_layout::MultiFileLayout;
use crate::error::Result;
use crate::filesystem::open_file_budget::OpenFileBudget;

/// Hook for per-file layout transitions when a running torrent widens or narrows.
#[async_trait]
pub trait FileLayoutSelectionSeam: Send + Sync {
    /// Make 0-based `file_index` wanted, optionally at a specific target `path`.
    /// Copies any bytes stored in the part file into the target path, syncs,
    /// and frees slots no longer needed by any unselected or errored file.
    async fn make_file_wanted(&mut self, file_index: usize, path: Option<&Path>) -> Result<()>;

    /// Make 0-based `file_index` unwanted. Later pieces of it go to the part
    /// file; bytes already written on disk stay where they are.
    async fn make_file_unwanted(&mut self, file_index: usize) -> Result<()>;
}

/// Real implementation connecting live selection to [`MultiFileLayout`],
/// [`DownloadContext`], and the per-torrent part file.
pub struct MultiFileLayoutSelectionSeam {
    layout: Option<MultiFileLayout>,
    context: Option<Arc<DownloadContext>>,
    budget: Option<Arc<OpenFileBudget>>,
}

impl MultiFileLayoutSelectionSeam {
    pub(crate) fn new(
        layout: Option<MultiFileLayout>,
        context: Option<Arc<DownloadContext>>,
        budget: Option<Arc<OpenFileBudget>>,
    ) -> Self {
        Self {
            layout,
            context,
            budget,
        }
    }
}

#[async_trait]
impl FileLayoutSelectionSeam for MultiFileLayoutSelectionSeam {
    async fn make_file_wanted(&mut self, file_index: usize, path: Option<&Path>) -> Result<()> {
        if let Some(ctx) = &self.context
            && let Some(entry) = ctx.get_file_entries().get(file_index)
        {
            entry.set_requested_live(true);
            if let Some(path) = path {
                entry.set_path_live(path.to_string_lossy().into_owned());
            }
        }
        if let Some(layout) = &self.layout {
            let target_path = path
                .map(Path::to_path_buf)
                .or_else(|| layout.file_absolute_path(file_index));
            if let Some(target_path) = target_path
                && let Err(error) = layout
                    .select_file_at(file_index, target_path, self.budget.as_ref())
                    .await
            {
                layout.set_file_error(file_index, error);
            }
        }
        Ok(())
    }

    async fn make_file_unwanted(&mut self, file_index: usize) -> Result<()> {
        if let Some(ctx) = &self.context
            && let Some(entry) = ctx.get_file_entries().get(file_index)
        {
            entry.set_requested_live(false);
        }
        if let Some(layout) = &self.layout {
            let _ = layout.deselect_file(file_index);
        }
        Ok(())
    }
}
