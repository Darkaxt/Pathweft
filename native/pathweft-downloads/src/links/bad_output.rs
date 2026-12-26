//! Dispose of a short mirror response only when the opened file still matches the engine result.

use std::path::Path;

#[cfg(windows)]
pub(super) fn remove_page(path: &Path, completed: u64, handed: u64) -> bool {
    use std::fs::OpenOptions;
    use std::os::windows::{fs::{MetadataExt, OpenOptionsExt}, io::AsRawHandle};
    use std::time::UNIX_EPOCH;
    use windows_sys::Win32::Storage::FileSystem::{
        BY_HANDLE_FILE_INFORMATION, DELETE, FILE_ATTRIBUTE_REPARSE_POINT, FILE_DISPOSITION_INFO,
        FILE_FLAG_OPEN_REPARSE_POINT, FILE_READ_ATTRIBUTES, FileDispositionInfo,
        GetFileInformationByHandle, SetFileInformationByHandle,
    };

    if handed == 0 {
        return false;
    }
    let Ok(file) = OpenOptions::new().access_mode(DELETE | FILE_READ_ATTRIBUTES).share_mode(0)
        .custom_flags(FILE_FLAG_OPEN_REPARSE_POINT).open(path) else { return false };
    let Ok(meta) = file.metadata() else { return false };
    if !meta.is_file() || meta.file_attributes() & FILE_ATTRIBUTE_REPARSE_POINT != 0 || meta.len() != completed {
        return false;
    }
    let modified = meta.modified().ok().and_then(|t| t.duration_since(UNIX_EPOCH).ok());
    if !modified.is_some_and(|t| t.as_secs() >= handed.saturating_sub(2)) {
        return false;
    }
    let handle = file.as_raw_handle();
    let mut info = BY_HANDLE_FILE_INFORMATION::default();
    // SAFETY: the live file owns this handle; the output structure is writable.
    if unsafe { GetFileInformationByHandle(handle, &mut info) } == 0 || info.nNumberOfLinks != 1 {
        return false;
    }
    let disposition = FILE_DISPOSITION_INFO { DeleteFile: true };
    // SAFETY: the same open handle is used for the checks and disposition; the buffer is the matching Win32 structure.
    unsafe {
        SetFileInformationByHandle(handle, FileDispositionInfo, (&disposition as *const FILE_DISPOSITION_INFO).cast(), size_of::<FILE_DISPOSITION_INFO>() as u32) != 0
    }
}

#[cfg(not(windows))]
pub(super) fn remove_page(_path: &Path, _completed: u64, _handed: u64) -> bool { false }

#[cfg(all(test, windows))]
mod tests {
    use super::*;

    #[test]
    fn matching_output_is_removed_but_a_different_file_is_kept() {
        let path = std::env::temp_dir().join(format!("pathweft-short-page-{}", rand::random::<u64>()));
        let now = super::super::now();
        std::fs::write(&path, b"page").unwrap();
        assert!(!remove_page(&path, 4, now + 60));
        assert!(remove_page(&path, 4, now));
        assert!(!path.exists());
        std::fs::write(&path, b"replacement").unwrap();
        assert!(!remove_page(&path, 4, now));
        assert_eq!(std::fs::read(&path).unwrap(), b"replacement");
        std::fs::remove_file(path).unwrap();
    }
}
