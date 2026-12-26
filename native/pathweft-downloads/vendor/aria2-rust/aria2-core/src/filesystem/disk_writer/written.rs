//! Pathweft DL-36: tells which file a writer wrote, so that only that one is taken for its output later.

use std::fs::File;
use std::path::Path;

/// "volume-index-length-last write" of the file at `path`, when it is the one `file` has open. The handle is closed in between:
/// Windows settles the time of the last write then.
#[cfg(windows)]
pub(super) fn closed(file: File, path: &Path) -> Option<String> {
    let wrote = identity(&file)?;
    drop(file);
    let there = identity(&File::open(path).ok()?)?;
    (wrote[..3] == there[..3]).then(|| there.map(|n| n.to_string()).join("-"))
}

#[cfg(windows)]
fn identity(file: &File) -> Option<[u64; 4]> {
    use std::os::windows::io::AsRawHandle;
    use windows_sys::Win32::Storage::FileSystem::{BY_HANDLE_FILE_INFORMATION, GetFileInformationByHandle};
    let mut info = BY_HANDLE_FILE_INFORMATION::default();
    // SAFETY: `file` owns the handle for the whole call; the structure is ours to write.
    if unsafe { GetFileInformationByHandle(file.as_raw_handle(), &mut info) } == 0 {
        return None;
    }
    let wide = |high: u32, low: u32| (u64::from(high) << 32) | u64::from(low);
    Some([
        u64::from(info.dwVolumeSerialNumber),
        wide(info.nFileIndexHigh, info.nFileIndexLow),
        wide(info.nFileSizeHigh, info.nFileSizeLow),
        wide(info.ftLastWriteTime.dwHighDateTime, info.ftLastWriteTime.dwLowDateTime),
    ])
}

#[cfg(not(windows))]
pub(super) fn closed(_file: File, _path: &Path) -> Option<String> {
    None
}
