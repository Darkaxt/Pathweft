//! Windows-specific helpers for single-instance mutex, process waiting, and
//! restrictive file ACLs (owner + SYSTEM only).

use std::path::Path;
use sha2::{Digest, Sha256};

/// Derive the per-profile single-instance mutex name:
/// `Local\Pathweft.Downloads.<first 16 hex of SHA-256 of the lower-cased full profile path>`.
pub fn derive_mutex_name(profile_dir: &Path) -> String {
    let full = std::fs::canonicalize(profile_dir).unwrap_or_else(|_| profile_dir.to_path_buf());
    let mut normalized = full.to_string_lossy().to_string();
    // Strip Windows extended-length prefix if canonicalize added it so callers
    // passing either canonical or plain paths derive the same hash.
    if let Some(stripped) = normalized.strip_prefix(r"\\?\") {
        normalized = stripped.to_string();
    }
    derive_mutex_name_from_str(&normalized)
}

/// Pure helper for unit tests: derive the mutex name from an already-resolved path string.
pub fn derive_mutex_name_from_str(full_path: &str) -> String {
    let lowered = full_path.trim_end_matches(['\\', '/']).to_lowercase();
    let hash = Sha256::digest(lowered.as_bytes());
    let hex_full = hex::encode(hash);
    format!("Local\\Pathweft.Downloads.{}", &hex_full[..16])
}

/// Derive the per-instance named stop event for installer shutdown:
/// `Local\Pathweft.Downloads.Stop.<pid>`.
pub fn derive_stop_event_name(pid: u32) -> String {
    format!("Local\\Pathweft.Downloads.Stop.{pid}")
}

#[cfg(windows)]
pub struct StopEvent {
    handle: windows_sys::Win32::Foundation::HANDLE,
}

#[cfg(windows)]
unsafe impl Send for StopEvent {}
#[cfg(windows)]
unsafe impl Sync for StopEvent {}

#[cfg(windows)]
impl StopEvent {
    /// Create a manual-reset named event `Local\Pathweft.Downloads.Stop.<pid>`.
    pub fn create(pid: u32) -> Result<Self, String> {
        use windows_sys::Win32::Foundation::GetLastError;
        use windows_sys::Win32::System::Threading::CreateEventW;

        let wide = to_wide_null(&derive_stop_event_name(pid));
        let handle = unsafe { CreateEventW(std::ptr::null(), 1, 0, wide.as_ptr()) };
        if handle.is_null() {
            let err = unsafe { GetLastError() };
            return Err(format!("CreateEventW failed with Win32 error {err}"));
        }
        Ok(Self { handle })
    }

    /// Block until the event is signalled.
    pub fn wait_forever(&self) {
        use windows_sys::Win32::System::Threading::{INFINITE, WaitForSingleObject};
        unsafe {
            WaitForSingleObject(self.handle, INFINITE);
        }
    }

    /// Signal the event (used to wake the local waiter thread on clean exit).
    pub fn signal(&self) {
        use windows_sys::Win32::System::Threading::SetEvent;
        unsafe {
            SetEvent(self.handle);
        }
    }
}

#[cfg(windows)]
impl Drop for StopEvent {
    fn drop(&mut self) {
        if !self.handle.is_null() {
            unsafe {
                windows_sys::Win32::Foundation::CloseHandle(self.handle);
            }
        }
    }
}

#[cfg(not(windows))]
pub struct StopEvent;

#[cfg(not(windows))]
impl StopEvent {
    pub fn create(_pid: u32) -> Result<Self, String> {
        Ok(Self)
    }
    pub fn wait_forever(&self) {}
    pub fn signal(&self) {}
}

#[cfg(windows)]
fn query_process_image_path(handle: windows_sys::Win32::Foundation::HANDLE) -> Option<String> {
    use windows_sys::Win32::System::Threading::QueryFullProcessImageNameW;

    let mut buf = vec![0u16; 32768];
    let mut len = buf.len() as u32;
    let ok = unsafe { QueryFullProcessImageNameW(handle, 0, buf.as_mut_ptr(), &mut len) };
    if ok == 0 || len == 0 {
        return None;
    }
    Some(String::from_utf16_lossy(&buf[..len as usize]))
}

/// Stop every running `pathweft-downloadd.exe` whose full image path matches the
/// current executable's image path (case-insensitive), excluding this process.
/// Signals each instance's `Local\Pathweft.Downloads.Stop.<pid>` event, waits up
/// to `timeout_ms` in total for all of them to exit, and terminates any still running.
#[cfg(windows)]
pub fn stop_matching_instances(timeout_ms: u64) -> Result<(), String> {
    use std::time::{Duration, Instant};
    use windows_sys::Win32::Foundation::{
        CloseHandle, ERROR_NO_MORE_FILES, GetLastError, HANDLE, INVALID_HANDLE_VALUE,
        WAIT_OBJECT_0,
    };
    use windows_sys::Win32::System::Diagnostics::ToolHelp::{
        CreateToolhelp32Snapshot, PROCESSENTRY32W, Process32FirstW, Process32NextW,
        TH32CS_SNAPPROCESS,
    };
    use windows_sys::Win32::System::Threading::{
        EVENT_MODIFY_STATE, GetCurrentProcess, OpenEventW, OpenProcess,
        PROCESS_QUERY_LIMITED_INFORMATION, PROCESS_SYNCHRONIZE, PROCESS_TERMINATE, SetEvent,
        TerminateProcess, WaitForSingleObject,
    };

    let own_path = query_process_image_path(unsafe { GetCurrentProcess() })
        .ok_or_else(|| "QueryFullProcessImageNameW failed for current process".to_string())?;
    let own_pid = std::process::id();

    let snap = unsafe { CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0) };
    if snap == INVALID_HANDLE_VALUE || snap.is_null() {
        let err = unsafe { GetLastError() };
        return Err(format!("CreateToolhelp32Snapshot failed: {err}"));
    }

    let mut targets: Vec<(u32, HANDLE)> = Vec::new();
    let mut unresolved_pids: Vec<u32> = Vec::new();
    let mut entry: PROCESSENTRY32W = unsafe { std::mem::zeroed() };
    entry.dwSize = std::mem::size_of::<PROCESSENTRY32W>() as u32;

    let mut enumeration_error: Option<u32> = None;
    if unsafe { Process32FirstW(snap, &mut entry) } == 0 {
        let err = unsafe { GetLastError() };
        if err != ERROR_NO_MORE_FILES {
            enumeration_error = Some(err);
        }
    } else {
        loop {
            let pid = entry.th32ProcessID;
            if pid != own_pid && pid != 0 {
                let nul_pos = entry
                    .szExeFile
                    .iter()
                    .position(|&c| c == 0)
                    .unwrap_or(entry.szExeFile.len());
                let exe_name = String::from_utf16_lossy(&entry.szExeFile[..nul_pos]);
                if exe_name.eq_ignore_ascii_case("pathweft-downloadd.exe") {
                    let handle = unsafe {
                        OpenProcess(
                            PROCESS_QUERY_LIMITED_INFORMATION
                                | PROCESS_SYNCHRONIZE
                                | PROCESS_TERMINATE,
                            0,
                            pid,
                        )
                    };
                    if handle.is_null() {
                        unresolved_pids.push(pid);
                    } else if let Some(img_path) = query_process_image_path(handle) {
                        if img_path.eq_ignore_ascii_case(&own_path) {
                            let ev_name = to_wide_null(&derive_stop_event_name(pid));
                            let ev = unsafe { OpenEventW(EVENT_MODIFY_STATE, 0, ev_name.as_ptr()) };
                            if !ev.is_null() {
                                unsafe {
                                    SetEvent(ev);
                                    CloseHandle(ev);
                                }
                            }
                            targets.push((pid, handle));
                        } else {
                            unsafe {
                                CloseHandle(handle);
                            }
                        }
                    } else {
                        unsafe {
                            CloseHandle(handle);
                        }
                        unresolved_pids.push(pid);
                    }
                }
            }
            if unsafe { Process32NextW(snap, &mut entry) } == 0 {
                let err = unsafe { GetLastError() };
                if err != ERROR_NO_MORE_FILES {
                    enumeration_error = Some(err);
                }
                break;
            }
        }
    }
    unsafe {
        CloseHandle(snap);
    }
    if let Some(err) = enumeration_error {
        for (_, handle) in targets {
            unsafe {
                CloseHandle(handle);
            }
        }
        return Err(format!("process enumeration failed with Win32 error {err}"));
    }

    if targets.is_empty() && unresolved_pids.is_empty() {
        return Ok(());
    }

    let deadline = Instant::now() + Duration::from_millis(timeout_ms);
    let mut remaining = targets;
    while !remaining.is_empty() && Instant::now() < deadline {
        let mut still_alive = Vec::new();
        for (pid, handle) in remaining {
            let wait = unsafe { WaitForSingleObject(handle, 50) };
            if wait == WAIT_OBJECT_0 {
                unsafe {
                    CloseHandle(handle);
                }
            } else {
                still_alive.push((pid, handle));
            }
        }
        remaining = still_alive;
    }

    let mut failed_pids = unresolved_pids;
    for (pid, handle) in remaining {
        let _ = unsafe { TerminateProcess(handle, 1) };
        let exited = unsafe { WaitForSingleObject(handle, 3_000) } == WAIT_OBJECT_0;
        unsafe {
            CloseHandle(handle);
        }
        if !exited {
            failed_pids.push(pid);
        }
    }

    if failed_pids.is_empty() {
        Ok(())
    } else {
        Err(format!("failed to stop process(es): {failed_pids:?}"))
    }
}

#[cfg(not(windows))]
pub fn stop_matching_instances(_timeout_ms: u64) -> Result<(), String> {
    Ok(())
}

#[cfg(windows)]
pub struct MutexGuard {
    handle: windows_sys::Win32::Foundation::HANDLE,
}

#[cfg(windows)]
impl Drop for MutexGuard {
    fn drop(&mut self) {
        if !self.handle.is_null() {
            unsafe {
                windows_sys::Win32::Foundation::CloseHandle(self.handle);
            }
        }
    }
}

#[cfg(windows)]
fn to_wide_null(s: &str) -> Vec<u16> {
    s.encode_utf16().chain(std::iter::once(0)).collect()
}

/// Acquire the named single-instance mutex.
/// Returns `Ok(Some(guard))` if acquired, `Ok(None)` if another instance already holds it.
#[cfg(windows)]
pub fn acquire_single_instance_mutex(name: &str) -> Result<Option<MutexGuard>, String> {
    use windows_sys::Win32::Foundation::{CloseHandle, ERROR_ALREADY_EXISTS, GetLastError};
    use windows_sys::Win32::System::Threading::CreateMutexW;

    let wide = to_wide_null(name);
    let handle = unsafe { CreateMutexW(std::ptr::null(), 0, wide.as_ptr()) };
    if handle.is_null() {
        let err = unsafe { GetLastError() };
        return Err(format!("CreateMutexW failed with Win32 error {err}"));
    }
    let last_err = unsafe { GetLastError() };
    if last_err == ERROR_ALREADY_EXISTS {
        unsafe {
            CloseHandle(handle);
        }
        return Ok(None);
    }
    Ok(Some(MutexGuard { handle }))
}

#[cfg(not(windows))]
pub struct MutexGuard;

#[cfg(not(windows))]
pub fn acquire_single_instance_mutex(_name: &str) -> Result<Option<MutexGuard>, String> {
    Ok(Some(MutexGuard))
}

/// Wait for a Windows process by PID to exit, up to `timeout_ms`.
/// Returns `true` if the process exited (or was already gone), `false` on timeout.
#[cfg(windows)]
pub fn wait_for_pid_exit(pid: u32, timeout_ms: u32) -> bool {
    use windows_sys::Win32::Foundation::{CloseHandle, WAIT_OBJECT_0};
    use windows_sys::Win32::System::Threading::{
        OpenProcess, PROCESS_SYNCHRONIZE, WaitForSingleObject,
    };

    let handle = unsafe { OpenProcess(PROCESS_SYNCHRONIZE, 0, pid) };
    if handle.is_null() {
        // Process already exited or cannot be opened.
        return true;
    }
    let wait = unsafe { WaitForSingleObject(handle, timeout_ms) };
    unsafe {
        CloseHandle(handle);
    }
    wait == WAIT_OBJECT_0
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum PidState {
    /// No such process (it exited).
    Gone,
    /// The process is running.
    Running,
    /// The process exists but cannot be opened (access denied, for example): treat as running.
    Inaccessible,
}

/// Whether the process `pid` still exists (#219): an OpenProcess failure other than
/// ERROR_INVALID_PARAMETER (no such process) is not proof that it exited.
#[cfg(windows)]
pub fn pid_state(pid: u32) -> PidState {
    use windows_sys::Win32::Foundation::{
        CloseHandle, ERROR_INVALID_PARAMETER, GetLastError, WAIT_OBJECT_0,
    };
    use windows_sys::Win32::System::Threading::{
        OpenProcess, PROCESS_SYNCHRONIZE, WaitForSingleObject,
    };
    let handle = unsafe { OpenProcess(PROCESS_SYNCHRONIZE, 0, pid) };
    if handle.is_null() {
        return if unsafe { GetLastError() } == ERROR_INVALID_PARAMETER {
            PidState::Gone
        } else {
            PidState::Inaccessible
        };
    }
    let wait = unsafe { WaitForSingleObject(handle, 0) };
    unsafe {
        CloseHandle(handle);
    }
    if wait == WAIT_OBJECT_0 {
        PidState::Gone
    } else {
        PidState::Running
    }
}

#[cfg(not(windows))]
pub fn pid_state(_pid: u32) -> PidState {
    PidState::Gone
}

/// Wait until `pid` is gone or `deadline` passes; true only when it is confirmed gone.
pub fn wait_until_gone(pid: u32, deadline: std::time::Instant) -> bool {
    loop {
        if pid_state(pid) == PidState::Gone {
            return true;
        }
        let now = std::time::Instant::now();
        if now >= deadline {
            return false;
        }
        let left = (deadline - now).as_millis().min(250) as u32;
        let _ = wait_for_pid_exit(pid, left.max(1));
    }
}

/// Create a NEW file (CREATE_NEW: never a leftover one, whose ACL could be weaker) with a
/// protected owner+SYSTEM-only security descriptor (`D:P(A;;FA;;;OW)(A;;FA;;;SY)`) set at
/// creation, then write `data` to it. Deletes the file on any write failure (#221).
#[cfg(windows)]
pub fn write_file_with_owner_system_acl(path: &Path, data: &[u8]) -> Result<(), String> {
    use windows_sys::Win32::Foundation::{
        CloseHandle, GetLastError, INVALID_HANDLE_VALUE, LocalFree,
    };
    use windows_sys::Win32::Security::Authorization::{
        ConvertStringSecurityDescriptorToSecurityDescriptorW, SDDL_REVISION_1,
    };
    use windows_sys::Win32::Security::{PSECURITY_DESCRIPTOR, SECURITY_ATTRIBUTES};
    use windows_sys::Win32::Storage::FileSystem::{
        CREATE_NEW, CreateFileW, FILE_ATTRIBUTE_NORMAL, FILE_GENERIC_READ, FILE_GENERIC_WRITE,
        FlushFileBuffers, WriteFile,
    };

    let sddl = to_wide_null("D:P(A;;FA;;;OW)(A;;FA;;;SY)");
    let mut sd: PSECURITY_DESCRIPTOR = std::ptr::null_mut();
    let ok = unsafe {
        ConvertStringSecurityDescriptorToSecurityDescriptorW(
            sddl.as_ptr(),
            SDDL_REVISION_1,
            &mut sd,
            std::ptr::null_mut(),
        )
    };
    if ok == 0 || sd.is_null() {
        let err = unsafe { GetLastError() };
        return Err(format!(
            "ConvertStringSecurityDescriptorToSecurityDescriptorW failed: {err}"
        ));
    }

    let sa = SECURITY_ATTRIBUTES {
        nLength: std::mem::size_of::<SECURITY_ATTRIBUTES>() as u32,
        lpSecurityDescriptor: sd,
        bInheritHandle: 0,
    };
    let wide_path = to_wide_null(&path.to_string_lossy());
    let file = unsafe {
        CreateFileW(
            wide_path.as_ptr(),
            FILE_GENERIC_READ | FILE_GENERIC_WRITE,
            0,
            &sa,
            CREATE_NEW,
            FILE_ATTRIBUTE_NORMAL,
            std::ptr::null_mut(),
        )
    };
    unsafe {
        LocalFree(sd);
    }
    if file == INVALID_HANDLE_VALUE || file.is_null() {
        let err = unsafe { GetLastError() };
        return Err(format!("CreateFileW failed with Win32 error {err}"));
    }

    let mut written_total = 0usize;
    while written_total < data.len() {
        let mut chunk_written: u32 = 0;
        let remaining = &data[written_total..];
        let to_write = remaining.len().min(u32::MAX as usize) as u32;
        let ok = unsafe {
            WriteFile(
                file,
                remaining.as_ptr(),
                to_write,
                &mut chunk_written,
                std::ptr::null_mut(),
            )
        };
        if ok == 0 {
            let err = unsafe { GetLastError() };
            unsafe {
                CloseHandle(file);
            }
            let _ = std::fs::remove_file(path);
            return Err(format!("WriteFile failed with Win32 error {err}"));
        }
        written_total += chunk_written as usize;
    }
    unsafe {
        FlushFileBuffers(file);
        CloseHandle(file);
    }
    Ok(())
}

#[cfg(not(windows))]
pub fn write_file_with_owner_system_acl(path: &Path, data: &[u8]) -> Result<(), String> {
    std::fs::write(path, data).map_err(|e| format!("failed to write {}: {e}", path.display()))
}

#[cfg(windows)]
static SESSION_QUERY_CALLBACK: std::sync::OnceLock<Box<dyn Fn() + Send + Sync>> =
    std::sync::OnceLock::new();
#[cfg(windows)]
static SESSION_END_CALLBACK: std::sync::OnceLock<Box<dyn Fn() + Send + Sync>> =
    std::sync::OnceLock::new();

#[cfg(windows)]
pub struct SessionEndGuard {
    hwnd: isize,
    thread: Option<std::thread::JoinHandle<()>>,
}

#[cfg(windows)]
impl SessionEndGuard {
    pub fn close(mut self) {
        use windows_sys::Win32::UI::WindowsAndMessaging::{PostMessageW, WM_CLOSE};
        if self.hwnd != 0 {
            unsafe {
                PostMessageW(self.hwnd as _, WM_CLOSE, 0, 0);
            }
        }
        if let Some(t) = self.thread.take() {
            let _ = t.join();
        }
    }
}

#[cfg(windows)]
pub fn spawn_session_end_listener(
    on_query_end: impl Fn() + Send + Sync + 'static,
    on_end_session: impl Fn() + Send + Sync + 'static,
) -> Result<SessionEndGuard, String> {
    use std::sync::mpsc;
    use windows_sys::Win32::Foundation::{HWND, LPARAM, LRESULT, WPARAM};
    use windows_sys::Win32::System::LibraryLoader::GetModuleHandleW;
    use windows_sys::Win32::UI::WindowsAndMessaging::{
        CreateWindowExW, DefWindowProcW, DestroyWindow, DispatchMessageW, GetMessageW, MSG,
        PostQuitMessage, RegisterClassW, TranslateMessage, WM_CLOSE, WM_DESTROY, WM_ENDSESSION,
        WM_QUERYENDSESSION, WNDCLASSW, WS_OVERLAPPED,
    };

    let _ = SESSION_QUERY_CALLBACK.set(Box::new(on_query_end));
    let _ = SESSION_END_CALLBACK.set(Box::new(on_end_session));

    unsafe extern "system" fn wnd_proc(
        hwnd: HWND,
        msg: u32,
        wparam: WPARAM,
        lparam: LPARAM,
    ) -> LRESULT {
        match msg {
            WM_QUERYENDSESSION => {
                // Sign-out may still be cancelled: save only, keep running.
                if let Some(cb) = SESSION_QUERY_CALLBACK.get() {
                    cb();
                }
                1
            }
            WM_ENDSESSION => {
                if wparam != 0 {
                    if let Some(cb) = SESSION_END_CALLBACK.get() {
                        cb();
                    }
                }
                0
            }
            WM_CLOSE => {
                unsafe {
                    DestroyWindow(hwnd);
                }
                0
            }
            WM_DESTROY => {
                unsafe {
                    PostQuitMessage(0);
                }
                0
            }
            _ => unsafe { DefWindowProcW(hwnd, msg, wparam, lparam) },
        }
    }

    let (tx, rx) = mpsc::channel::<Result<isize, String>>();
    let thread = std::thread::Builder::new()
        .name("pathweft-session-end".into())
        .spawn(move || {
            let class_name = to_wide_null("PathweftDownloadsSessionEndWindow");
            let hinstance = unsafe { GetModuleHandleW(std::ptr::null()) };
            let wc = WNDCLASSW {
                lpfnWndProc: Some(wnd_proc),
                hInstance: hinstance,
                lpszClassName: class_name.as_ptr(),
                ..unsafe { std::mem::zeroed() }
            };
            if unsafe { RegisterClassW(&wc) } == 0 {
                let _ = tx.send(Err("RegisterClassW failed".to_string()));
                return;
            }
            // A top-level window that is never shown: message-only windows (HWND_MESSAGE)
            // receive no WM_QUERYENDSESSION/WM_ENDSESSION broadcasts.
            let hwnd = unsafe {
                CreateWindowExW(
                    0,
                    class_name.as_ptr(),
                    class_name.as_ptr(),
                    WS_OVERLAPPED,
                    0,
                    0,
                    0,
                    0,
                    std::ptr::null_mut(),
                    std::ptr::null_mut(),
                    hinstance,
                    std::ptr::null(),
                )
            };
            if hwnd.is_null() {
                let _ = tx.send(Err("CreateWindowExW failed".to_string()));
                return;
            }
            let _ = tx.send(Ok(hwnd as isize));
            let mut msg: MSG = unsafe { std::mem::zeroed() };
            while unsafe { GetMessageW(&mut msg, std::ptr::null_mut(), 0, 0) } > 0 {
                unsafe {
                    TranslateMessage(&msg);
                    DispatchMessageW(&msg);
                }
            }
        })
        .map_err(|e| format!("failed to spawn session-end thread: {e}"))?;

    let hwnd = rx
        .recv()
        .map_err(|_| "session-end thread exited before creating window".to_string())??;
    Ok(SessionEndGuard {
        hwnd,
        thread: Some(thread),
    })
}

#[cfg(not(windows))]
pub struct SessionEndGuard;

#[cfg(not(windows))]
impl SessionEndGuard {
    pub fn close(self) {}
}

#[cfg(not(windows))]
pub fn spawn_session_end_listener(
    _on_query_end: impl Fn() + Send + Sync + 'static,
    _on_end_session: impl Fn() + Send + Sync + 'static,
) -> Result<SessionEndGuard, String> {
    Ok(SessionEndGuard)
}

#[cfg(not(windows))]
pub fn wait_for_pid_exit(_pid: u32, _timeout_ms: u32) -> bool {
    true
}

/// Apply a protected DACL granting full access only to the file owner and SYSTEM:
/// SDDL `D:P(A;;FA;;;OW)(A;;FA;;;SY)`.
#[cfg(windows)]
pub fn apply_owner_system_acl(path: &Path) -> Result<(), String> {
    use windows_sys::Win32::Foundation::{ERROR_SUCCESS, GetLastError, LocalFree};
    use windows_sys::Win32::Security::Authorization::{
        ConvertStringSecurityDescriptorToSecurityDescriptorW, SDDL_REVISION_1, SE_FILE_OBJECT,
        SetNamedSecurityInfoW,
    };
    use windows_sys::Win32::Security::{
        ACL, DACL_SECURITY_INFORMATION, GetSecurityDescriptorDacl,
        PROTECTED_DACL_SECURITY_INFORMATION, PSECURITY_DESCRIPTOR,
    };

    let sddl = to_wide_null("D:P(A;;FA;;;OW)(A;;FA;;;SY)");
    let mut sd: PSECURITY_DESCRIPTOR = std::ptr::null_mut();
    let ok = unsafe {
        ConvertStringSecurityDescriptorToSecurityDescriptorW(
            sddl.as_ptr(),
            SDDL_REVISION_1,
            &mut sd,
            std::ptr::null_mut(),
        )
    };
    if ok == 0 || sd.is_null() {
        let err = unsafe { GetLastError() };
        return Err(format!(
            "ConvertStringSecurityDescriptorToSecurityDescriptorW failed: {err}"
        ));
    }

    let mut dacl_present: i32 = 0;
    let mut dacl: *mut ACL = std::ptr::null_mut();
    let mut dacl_defaulted: i32 = 0;
    let dacl_ok = unsafe {
        GetSecurityDescriptorDacl(sd, &mut dacl_present, &mut dacl, &mut dacl_defaulted)
    };
    if dacl_ok == 0 || dacl_present == 0 {
        let err = unsafe { GetLastError() };
        unsafe {
            LocalFree(sd);
        }
        return Err(format!("GetSecurityDescriptorDacl failed: {err}"));
    }

    let mut wide_path = to_wide_null(&path.to_string_lossy());
    let status = unsafe {
        SetNamedSecurityInfoW(
            wide_path.as_mut_ptr(),
            SE_FILE_OBJECT,
            DACL_SECURITY_INFORMATION | PROTECTED_DACL_SECURITY_INFORMATION,
            std::ptr::null_mut(),
            std::ptr::null_mut(),
            dacl,
            std::ptr::null_mut(),
        )
    };
    unsafe {
        LocalFree(sd);
    }
    if status != ERROR_SUCCESS {
        return Err(format!("SetNamedSecurityInfoW failed with status {status}"));
    }
    Ok(())
}

#[cfg(not(windows))]
pub fn apply_owner_system_acl(_path: &Path) -> Result<(), String> {
    Ok(())
}

/// The Downloads known folder (follows a relocated Downloads folder), #238.
#[cfg(windows)]
pub fn known_downloads_folder() -> Option<String> {
    use windows_sys::Win32::System::Com::CoTaskMemFree;
    use windows_sys::Win32::UI::Shell::{FOLDERID_Downloads, SHGetKnownFolderPath};
    let mut raw: windows_sys::core::PWSTR = std::ptr::null_mut();
    let hr =
        unsafe { SHGetKnownFolderPath(&FOLDERID_Downloads, 0, std::ptr::null_mut(), &mut raw) };
    if hr < 0 || raw.is_null() {
        if !raw.is_null() {
            unsafe { CoTaskMemFree(raw as _) };
        }
        return None;
    }
    let mut len = 0usize;
    while unsafe { *raw.add(len) } != 0 {
        len += 1;
    }
    let path = String::from_utf16_lossy(unsafe { std::slice::from_raw_parts(raw, len) });
    unsafe { CoTaskMemFree(raw as _) };
    if path.is_empty() { None } else { Some(path) }
}

#[cfg(not(windows))]
pub fn known_downloads_folder() -> Option<String> {
    None
}

/// A generic credential's text (Credential Manager), as Pathweft writes it: UTF-16 without a terminator.
#[cfg(windows)]
pub fn read_credential(target: &str) -> Option<String> {
    use windows_sys::Win32::Security::Credentials::{CRED_TYPE_GENERIC, CREDENTIALW, CredFree, CredReadW};
    let wide = to_wide_null(target);
    let mut found: *mut CREDENTIALW = std::ptr::null_mut();
    if unsafe { CredReadW(wide.as_ptr(), CRED_TYPE_GENERIC, 0, &mut found) } == 0 || found.is_null() {
        return None;
    }
    // CredReadW gave a valid structure that lives until CredFree.
    unsafe {
        let c = &*found;
        let bytes = if c.CredentialBlob.is_null() { &[][..] } else { std::slice::from_raw_parts(c.CredentialBlob, c.CredentialBlobSize as usize) };
        let text = String::from_utf16_lossy(&bytes.chunks_exact(2).map(|b| u16::from_le_bytes([b[0], b[1]])).collect::<Vec<_>>());
        CredFree(found.cast());
        Some(text)
    }
}

#[cfg(not(windows))]
pub fn read_credential(_target: &str) -> Option<String> {
    None
}

/// Writes a generic credential on this PC only; None removes it, and one that is not there is as good.
#[cfg(windows)]
pub fn write_credential(target: &str, user: &str, secret: Option<&str>) -> Result<(), String> {
    use windows_sys::Win32::Foundation::ERROR_NOT_FOUND;
    use windows_sys::Win32::Security::Credentials::{CRED_PERSIST_LOCAL_MACHINE, CRED_TYPE_GENERIC, CREDENTIALW, CredDeleteW, CredWriteW};
    let (mut wide, mut user) = (to_wide_null(target), to_wide_null(user));
    let failed = || std::io::Error::last_os_error();
    let Some(secret) = secret else {
        if unsafe { CredDeleteW(wide.as_ptr(), CRED_TYPE_GENERIC, 0) } == 0 {
            let e = failed();
            return if e.raw_os_error() == Some(ERROR_NOT_FOUND as i32) { Ok(()) } else { Err(e.to_string()) };
        }
        return Ok(());
    };
    let mut blob: Vec<u8> = secret.encode_utf16().flat_map(u16::to_le_bytes).collect();
    // All zeros is a valid CREDENTIALW; the buffers outlive the call.
    let mut c: CREDENTIALW = unsafe { std::mem::zeroed() };
    c.Type = CRED_TYPE_GENERIC;
    c.TargetName = wide.as_mut_ptr();
    c.UserName = user.as_mut_ptr();
    c.CredentialBlob = blob.as_mut_ptr();
    c.CredentialBlobSize = blob.len() as u32;
    c.Persist = CRED_PERSIST_LOCAL_MACHINE;
    if unsafe { CredWriteW(&c, 0) } == 0 { Err(failed().to_string()) } else { Ok(()) }
}

#[cfg(not(windows))]
pub fn write_credential(_target: &str, _user: &str, _secret: Option<&str>) -> Result<(), String> {
    Err("Credential Manager is part of Windows".into())
}

/// The event Pathweft waits on for links a web page sent (DL-17).
pub fn derive_grab_event_name(profile_dir: &Path) -> String {
    derive_mutex_name(profile_dir).replace("Pathweft.Downloads.", "Pathweft.Downloads.Grab.")
}

/// Sets an event somebody else made; nothing happens when nobody waits.
#[cfg(windows)]
pub fn signal_event(name: &str) {
    use windows_sys::Win32::Foundation::CloseHandle;
    use windows_sys::Win32::System::Threading::{EVENT_MODIFY_STATE, OpenEventW, SetEvent};
    let wide = to_wide_null(name);
    unsafe {
        let h = OpenEventW(EVENT_MODIFY_STATE, 0, wide.as_ptr());
        if !h.is_null() {
            SetEvent(h);
            CloseHandle(h);
        }
    }
}

#[cfg(not(windows))]
pub fn signal_event(_name: &str) {}

/// Current local wall-clock time (DL-27).
#[cfg(windows)]
pub fn local_time() -> crate::schedule::LocalTime {
    use windows_sys::Win32::Foundation::SYSTEMTIME;
    use windows_sys::Win32::System::SystemInformation::GetLocalTime;
    let mut st: SYSTEMTIME = unsafe { std::mem::zeroed() };
    unsafe { GetLocalTime(&mut st) };
    // SYSTEMTIME.wDayOfWeek: 0 = Sunday, 1 = Monday .. 6 = Saturday.
    let weekday = if st.wDayOfWeek == 0 { 7 } else { st.wDayOfWeek as u8 };
    crate::schedule::LocalTime {
        weekday,
        hour: st.wHour as u8,
        minute: st.wMinute as u8,
    }
}

#[cfg(not(windows))]
pub fn local_time() -> crate::schedule::LocalTime {
    crate::schedule::LocalTime { weekday: 1, hour: 0, minute: 0 }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn mutex_name_is_case_insensitive_and_16_hex_chars() {
        let a = derive_mutex_name_from_str(r"C:\Users\Example\AppData\Local\Pathweft");
        let b = derive_mutex_name_from_str(r"c:\users\example\appdata\local\pathweft\");
        assert_eq!(a, b);
        let suffix = a
            .strip_prefix("Local\\Pathweft.Downloads.")
            .expect("prefix matches");
        assert_eq!(suffix.len(), 16);
        assert!(suffix.chars().all(|c| c.is_ascii_hexdigit()));
    }

    #[test]
    fn mutex_name_differs_for_different_profiles() {
        let a = derive_mutex_name_from_str(r"C:\Profiles\Alpha");
        let b = derive_mutex_name_from_str(r"C:\Profiles\Beta");
        assert_ne!(a, b);
    }

    #[test]
    fn stop_event_name_matches_spec() {
        assert_eq!(
            derive_stop_event_name(4242),
            "Local\\Pathweft.Downloads.Stop.4242"
        );
    }
}
