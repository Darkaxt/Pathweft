//! Files that take only the space of what was written to them (NTFS and ReFS).

use std::fs::File;
use std::io;
use std::ops::Range;
use std::os::windows::io::{AsRawHandle, RawHandle};

use windows_sys::Win32::Foundation::ERROR_MORE_DATA;
use windows_sys::Win32::Storage::FileSystem::{
    BY_HANDLE_FILE_INFORMATION, FILE_ATTRIBUTE_COMPRESSED, FILE_ATTRIBUTE_DIRECTORY,
    FILE_ATTRIBUTE_ENCRYPTED, FILE_ATTRIBUTE_READONLY, FILE_ATTRIBUTE_REPARSE_POINT,
    FILE_ATTRIBUTE_SPARSE_FILE, GetFileInformationByHandle, GetVolumeInformationByHandleW,
};
use windows_sys::Win32::System::IO::DeviceIoControl;
use windows_sys::Win32::System::Ioctl::{
    FILE_ALLOCATED_RANGE_BUFFER, FILE_ZERO_DATA_INFORMATION, FSCTL_QUERY_ALLOCATED_RANGES,
    FSCTL_SET_SPARSE, FSCTL_SET_ZERO_DATA,
};

fn control<T>(handle: RawHandle, code: u32, input: Option<&T>) -> io::Result<()> {
    let (data, size) = input.map_or((std::ptr::null(), 0), |input| {
        (std::ptr::from_ref(input).cast(), size_of::<T>() as u32)
    });
    let mut returned = 0;
    // SAFETY: the caller's file is open, `data` points to `size` bytes that live through the call, there is no output.
    let done = unsafe {
        DeviceIoControl(
            handle,
            code,
            data,
            size,
            std::ptr::null_mut(),
            0,
            &mut returned,
            std::ptr::null_mut(),
        )
    };
    if done == 0 {
        return Err(io::Error::last_os_error());
    }
    Ok(())
}

/// From now on the file takes no space for what is not written.
pub(crate) fn mark(handle: RawHandle) -> io::Result<()> {
    control::<()>(handle, FSCTL_SET_SPARSE, None)
}

/// The range reads as zeros and takes no space. The file has to be marked.
pub(crate) fn release(file: &File, range: &Range<u64>) -> io::Result<()> {
    let zeros = FILE_ZERO_DATA_INFORMATION {
        FileOffset: range.start as i64,
        BeyondFinalZero: range.end as i64,
    };
    control(file.as_raw_handle(), FSCTL_SET_ZERO_DATA, Some(&zeros))
}

/// The parts of the range that take space.
pub(crate) fn allocated(file: &File, range: &Range<u64>) -> io::Result<Vec<Range<u64>>> {
    let mut parts = Vec::new();
    let mut from = range.start;
    while from < range.end {
        let asked = FILE_ALLOCATED_RANGE_BUFFER {
            FileOffset: from as i64,
            Length: (range.end - from) as i64,
        };
        let mut found = [FILE_ALLOCATED_RANGE_BUFFER::default(); 256];
        let mut returned = 0;
        // SAFETY: the file is open, and both buffers have the sizes that are told and live through the call.
        let done = unsafe {
            DeviceIoControl(
                file.as_raw_handle(),
                FSCTL_QUERY_ALLOCATED_RANGES,
                (&raw const asked).cast(),
                size_of_val(&asked) as u32,
                (&raw mut found).cast(),
                size_of_val(&found) as u32,
                &mut returned,
                std::ptr::null_mut(),
            )
        };
        let error = (done == 0).then(io::Error::last_os_error);
        let more = error
            .as_ref()
            .is_some_and(|error| error.raw_os_error() == Some(ERROR_MORE_DATA as i32));
        let count = returned as usize / size_of::<FILE_ALLOCATED_RANGE_BUFFER>();
        if let Some(error) = error
            && (!more || count == 0)
        {
            return Err(error);
        }
        for part in &found[..count] {
            let end = (part.FileOffset + part.Length) as u64;
            // The drive tells whole units, also where the range begins or ends within one.
            let part = (part.FileOffset as u64).max(from)..end.min(range.end);
            if !part.is_empty() {
                from = part.end;
                parts.push(part);
            }
        }
        if !more {
            break;
        }
    }
    Ok(parts)
}

pub(crate) fn is_supported(file: &File) -> bool {
    const FILE_SUPPORTS_SPARSE_FILES: u32 = 0x40;
    let mut flags = 0;
    // SAFETY: the file is open, `flags` outlives the call, and every other output may be null.
    let known = unsafe {
        GetVolumeInformationByHandleW(
            file.as_raw_handle(),
            std::ptr::null_mut(),
            0,
            std::ptr::null_mut(),
            std::ptr::null_mut(),
            &mut flags,
            std::ptr::null_mut(),
            0,
        )
    };
    known != 0 && flags & FILE_SUPPORTS_SPARSE_FILES != 0
}

/// Which file it is, and what is special about it.
#[derive(Debug)]
pub(crate) struct FileState {
    id: (u32, u32, u32),
    length: u64,
    attributes: u32,
    links: u32,
}

impl FileState {
    /// Volume and number of the file.
    pub(crate) fn id(&self) -> (u32, u32, u32) {
        self.id
    }

    pub(crate) fn of(file: &File) -> io::Result<Self> {
        let mut info = BY_HANDLE_FILE_INFORMATION::default();
        // SAFETY: the file is open and `info` outlives the call.
        if unsafe { GetFileInformationByHandle(file.as_raw_handle(), &mut info) } == 0 {
            return Err(io::Error::last_os_error());
        }
        Ok(Self {
            id: (
                info.dwVolumeSerialNumber,
                info.nFileIndexHigh,
                info.nFileIndexLow,
            ),
            length: u64::from(info.nFileSizeHigh) << 32 | u64::from(info.nFileSizeLow),
            attributes: info.dwFileAttributes,
            links: info.nNumberOfLinks,
        })
    }

    /// As a reservation leaves it: of this length, under one name, with nothing special about it.
    pub(crate) fn is_plain(&self, length: u64) -> bool {
        self.is_plain_or_sparse(length) && self.attributes & FILE_ATTRIBUTE_SPARSE_FILE == 0
    }

    /// The same, or a part of it was given back already.
    pub(crate) fn is_plain_or_sparse(&self, length: u64) -> bool {
        const SPECIAL: u32 = FILE_ATTRIBUTE_COMPRESSED
            | FILE_ATTRIBUTE_DIRECTORY
            | FILE_ATTRIBUTE_ENCRYPTED
            | FILE_ATTRIBUTE_READONLY
            | FILE_ATTRIBUTE_REPARSE_POINT;
        self.length == length && self.links == 1 && self.attributes & SPECIAL == 0
    }
}
