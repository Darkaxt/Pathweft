//! Dispose of a short mirror response only when the opened file provably matches the writer's identity.

use std::path::Path;

/// Identity captured from the file handle written by the download engine.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(super) struct WrittenFile {
    pub volume: u32,
    pub index: u64,
    pub len: u64,
    pub write_time: u64,
}

/// The file the engine says it wrote (`writtenFile`): volume, index, length and last write.
pub(super) fn written(d: &serde_json::Value) -> Option<WrittenFile> {
    let mut parts = d["writtenFile"].as_str()?.split('-').map(|n| n.parse::<u64>().ok());
    let mut next = || parts.next().flatten();
    Some(WrittenFile { volume: u32::try_from(next()?).ok()?, index: next()?, len: next()?, write_time: next()? })
}

#[cfg(windows)]
fn file_identity(handle: std::os::windows::io::RawHandle) -> Option<WrittenFile> {
    use windows_sys::Win32::Storage::FileSystem::{BY_HANDLE_FILE_INFORMATION, GetFileInformationByHandle};

    let mut info = BY_HANDLE_FILE_INFORMATION::default();
    // SAFETY: the caller's live file owns this handle; the output structure is writable.
    if unsafe { GetFileInformationByHandle(handle, &mut info) } == 0 || info.nNumberOfLinks != 1 {
        return None;
    }
    Some(WrittenFile {
        volume: info.dwVolumeSerialNumber,
        index: ((info.nFileIndexHigh as u64) << 32) | (info.nFileIndexLow as u64),
        len: ((info.nFileSizeHigh as u64) << 32) | (info.nFileSizeLow as u64),
        write_time: ((info.ftLastWriteTime.dwHighDateTime as u64) << 32) | (info.ftLastWriteTime.dwLowDateTime as u64),
    })
}

/// Remove `path` only when `written` proves the open file is the exact one the download wrote.
/// Without a writer-supplied identity (`None`), keep the file and return `false` so the caller chooses a new name.
#[cfg(windows)]
pub(super) fn remove_page(path: &Path, written: Option<&WrittenFile>) -> bool {
    use std::fs::OpenOptions;
    use std::os::windows::{fs::{MetadataExt, OpenOptionsExt}, io::AsRawHandle};
    use windows_sys::Win32::Storage::FileSystem::{
        DELETE, FILE_ATTRIBUTE_REPARSE_POINT, FILE_DISPOSITION_INFO, FILE_FLAG_OPEN_REPARSE_POINT,
        FILE_READ_ATTRIBUTES, FileDispositionInfo, SetFileInformationByHandle,
    };

    let Some(expected) = written else {
        return false;
    };
    let Ok(file) = OpenOptions::new().access_mode(DELETE | FILE_READ_ATTRIBUTES).share_mode(0)
        .custom_flags(FILE_FLAG_OPEN_REPARSE_POINT).open(path) else { return false };
    let Ok(meta) = file.metadata() else { return false };
    if !meta.is_file() || meta.file_attributes() & FILE_ATTRIBUTE_REPARSE_POINT != 0 || meta.len() != expected.len {
        return false;
    }
    let handle = file.as_raw_handle();
    if file_identity(handle).as_ref() != Some(expected) {
        return false;
    }
    let disposition = FILE_DISPOSITION_INFO { DeleteFile: true };
    // SAFETY: the same open handle is used for the checks and disposition; the buffer is the matching Win32 structure.
    unsafe {
        SetFileInformationByHandle(handle, FileDispositionInfo, (&disposition as *const FILE_DISPOSITION_INFO).cast(), size_of::<FILE_DISPOSITION_INFO>() as u32) != 0
    }
}

#[cfg(not(windows))]
pub(super) fn remove_page(_path: &Path, _written: Option<&WrittenFile>) -> bool { false }

/// As the engine says it of this file.
#[cfg(all(test, windows))]
pub(super) fn said_of(path: &Path) -> String {
    use std::os::windows::io::AsRawHandle;
    let w = file_identity(std::fs::File::open(path).unwrap().as_raw_handle()).unwrap();
    format!("{}-{}-{}-{}", w.volume, w.index, w.len, w.write_time)
}

#[cfg(all(test, windows))]
mod tests {
    use super::*;
    use std::os::windows::io::AsRawHandle;

    #[test]
    fn only_provably_matching_output_is_removed_and_equal_length_replacement_is_kept() {
        let base = std::env::temp_dir().join(format!("pathweft-short-page-{}", rand::random::<u64>()));
        let other = base.with_extension("other");
        std::fs::write(&base, b"page").unwrap();
        let id = {
            let f = std::fs::File::open(&base).unwrap();
            file_identity(f.as_raw_handle()).unwrap()
        };
        assert!(!remove_page(&base, None));
        assert!(base.exists());

        std::fs::write(&other, b"same").unwrap();
        std::fs::remove_file(&base).unwrap();
        std::fs::rename(&other, &base).unwrap();
        assert!(!remove_page(&base, Some(&id)));
        assert_eq!(std::fs::read(&base).unwrap(), b"same");

        let current_id = {
            let f = std::fs::File::open(&base).unwrap();
            file_identity(f.as_raw_handle()).unwrap()
        };
        let said = format!("{}-{}-{}-{}", current_id.volume, current_id.index, current_id.len, current_id.write_time);
        assert_eq!(written(&serde_json::json!({ "writtenFile": said })), Some(current_id));
        assert_eq!(written(&serde_json::json!({ "writtenFile": "1-2-3" })), None);
        assert_eq!(written(&serde_json::json!({})), None);
        assert!(remove_page(&base, Some(&current_id)));
        assert!(!base.exists());
    }
}
