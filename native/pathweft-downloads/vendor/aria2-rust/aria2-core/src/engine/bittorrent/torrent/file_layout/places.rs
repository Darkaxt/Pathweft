//! Pathweft: looking at a file somewhere else, and taking one that is whole already (#971).

use std::collections::BTreeSet;
use std::path::PathBuf;
use std::sync::{Arc, PoisonError, RwLock};

use super::MultiFileLayout;
use crate::filesystem::open_file_budget::OpenFileBudget;

impl MultiFileLayout {
    /// The same files, but this one is read at `path`. Nothing changes for whoever writes by this layout.
    pub(crate) fn with_file_at(&self, index: usize, path: PathBuf) -> Self {
        let mut copy = self.clone();
        let live = self.live_files.read().unwrap_or_else(PoisonError::into_inner).clone();
        let errors = self.file_errors.read().unwrap_or_else(PoisonError::into_inner).clone();
        copy.live_files = Arc::new(RwLock::new(live));
        copy.file_errors = Arc::new(RwLock::new(errors));
        copy.adopt_file(index, path);
        copy
    }

    /// The file is wanted and lies whole at `path`: nothing is written there.
    pub(crate) fn adopt_file(&self, index: usize, path: PathBuf) {
        if self.set_file_absolute_path_live(index, path).is_ok() {
            let _ = self.set_file_selected_live(index, true);
            self.clear_file_error(index);
        }
    }

    /// Copy any bytes of currently selected files that reside in the part file
    /// into their destination paths, sync each written file, and free slots
    /// that no unselected or errored file needs. The files `but` are left alone.
    ///
    /// Never stops at the first file error: records each failing file's error,
    /// keeps its part-file slots, and returns `(any_copied, failed_file_indices)`.
    pub(crate) async fn import_selected_files_from_part_file(
        &self,
        but: &BTreeSet<usize>,
        budget: Option<&Arc<OpenFileBudget>>,
    ) -> (bool, Vec<usize>) {
        if self.part_file.is_none() {
            return (false, Vec::new());
        }
        let mut any_copied = false;
        let mut failed_files = Vec::new();
        for idx in 0..self.files.len() {
            if !self.is_file_selected(idx) || but.contains(&idx) {
                continue;
            }
            match self.copy_file_from_part_file(idx, budget).await {
                Ok(copied) => any_copied |= copied,
                Err(error) => {
                    self.set_file_error(idx, error);
                    failed_files.push(idx);
                }
            }
        }
        (any_copied, failed_files)
    }
}
