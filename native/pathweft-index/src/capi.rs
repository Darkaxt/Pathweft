//! C ABI for callers that prefer a DLL over speaking the pipe protocol.
//!
//! ```c
//! // Sends one JSON request (UTF-8, NUL-terminated) and returns 0 with the JSON
//! // response in *response (free it with pwi_free), or a nonzero Win32 error
//! // code with a JSON {"ok":false,"error":...} in *response.
//! int32_t pwi_request(const char *pipe_or_null, const char *request_json,
//!                     uint32_t connect_timeout_ms, char **response);
//! void pwi_free(char *response);
//! ```

use crate::client::Client;
use crate::protocol::PIPE_NAME;
use std::ffi::{c_char, CStr, CString};
use std::time::Duration;

fn error_json(message: &str) -> CString {
    let body = serde_json::json!({ "ok": false, "error": message }).to_string();
    CString::new(body).unwrap_or_default()
}

/// # Safety
/// `request_json` must be a valid NUL-terminated string, `pipe` null or a
/// valid NUL-terminated string, and `response` a valid pointer.
#[no_mangle]
pub unsafe extern "C" fn pwi_request(pipe: *const c_char, request_json: *const c_char, connect_timeout_ms: u32, response: *mut *mut c_char) -> i32 {
    if response.is_null() {
        return 87;
    }
    *response = std::ptr::null_mut();
    // B18.3: a panic must not unwind into (and abort) the host process.
    let result = std::panic::catch_unwind(|| request(pipe, request_json, connect_timeout_ms));
    let (code, body) = result.unwrap_or_else(|_| (ERROR_INTERNAL, error_json("internal error in pwi_request")));
    *response = body.into_raw();
    code
}

/// ERROR_INTERNAL_ERROR
const ERROR_INTERNAL: i32 = 1359;

/// `pwi_request`'s work: the return code and the response text.
unsafe fn request(pipe: *const c_char, request_json: *const c_char, connect_timeout_ms: u32) -> (i32, CString) {
    if request_json.is_null() {
        return (87, error_json("request_json is null"));
    }
    let pipe = if pipe.is_null() { PIPE_NAME.to_string() } else { CStr::from_ptr(pipe).to_string_lossy().into_owned() };
    let request = CStr::from_ptr(request_json).to_bytes();
    let result = Client::connect_to(&pipe, Duration::from_millis(connect_timeout_ms as u64)).and_then(|mut c| c.request_raw(request));
    match result {
        Ok(bytes) => match CString::new(bytes) {
            Ok(s) => (0, s),
            Err(_) => (13, error_json("response contained a NUL byte")),
        },
        Err(e) => (e.raw_os_error().unwrap_or(1), error_json(&e.to_string())),
    }
}

/// # Safety
/// `response` must come from `pwi_request` and be freed once.
#[no_mangle]
pub unsafe extern "C" fn pwi_free(response: *mut c_char) {
    if !response.is_null() {
        drop(CString::from_raw(response));
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_null_request_returns_an_error_response() {
        unsafe {
            let mut out: *mut c_char = std::ptr::null_mut();
            assert_eq!(pwi_request(std::ptr::null(), std::ptr::null(), 0, &mut out), 87);
            assert!(CStr::from_ptr(out).to_str().unwrap().contains("request_json is null"));
            pwi_free(out);
            assert_eq!(pwi_request(std::ptr::null(), std::ptr::null(), 0, std::ptr::null_mut()), 87);
        }
    }
}
