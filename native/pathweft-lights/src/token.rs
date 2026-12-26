//! Who this program runs as.
use std::{ffi::c_void, io, mem::size_of, ptr::null_mut};
use windows_sys::Win32::{
    Foundation::{CloseHandle, LocalFree},
    Security::{Authorization::ConvertSidToStringSidW, GetTokenInformation, TokenElevation, TokenUser, TOKEN_ELEVATION, TOKEN_INFORMATION_CLASS, TOKEN_QUERY, TOKEN_USER},
    System::Threading::{GetCurrentProcess, OpenProcessToken},
};

/// u64 for the alignment of the structures. Boxed: what Windows writes may point into itself, so it must not move.
type Data = Box<[u64; 32]>;

/// `size`: a structure of fixed size is only given for exactly that size.
fn about(what: TOKEN_INFORMATION_CLASS, size: usize) -> io::Result<Data> {
    let (mut token, mut data, mut used) = (null_mut(), Box::new([0u64; 32]), 0);
    assert!(size <= size_of::<[u64; 32]>());
    // SAFETY: Windows writes no more than the size it is told, and the token is closed once
    unsafe {
        if OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &mut token) == 0 {
            return Err(io::Error::last_os_error());
        }
        let done = GetTokenInformation(token, what, data.as_mut_ptr().cast::<c_void>(), size as u32, &mut used);
        let error = io::Error::last_os_error();
        CloseHandle(token);
        if done == 0 { Err(error) } else { Ok(data) }
    }
}

/// The signed-in user as Windows writes it.
pub(crate) fn user() -> io::Result<String> {
    let data = about(TokenUser, size_of::<[u64; 32]>())?;
    let mut text = null_mut();
    // SAFETY: Windows has filled the structure; the text is copied before it is given back
    unsafe {
        if ConvertSidToStringSidW((*data.as_ptr().cast::<TOKEN_USER>()).User.Sid, &mut text) == 0 {
            return Err(io::Error::last_os_error());
        }
        let length = (0..).take_while(|i| *text.add(*i) != 0).count();
        let sid = String::from_utf16_lossy(std::slice::from_raw_parts(text, length));
        LocalFree(text.cast());
        Ok(sid)
    }
}

/// AMB-10: whether it runs with the rights of an administrator.
pub fn is_elevated() -> io::Result<bool> {
    let data = about(TokenElevation, size_of::<TOKEN_ELEVATION>())?;
    // SAFETY: Windows has filled the structure
    Ok(unsafe { (*data.as_ptr().cast::<TOKEN_ELEVATION>()).TokenIsElevated != 0 })
}
