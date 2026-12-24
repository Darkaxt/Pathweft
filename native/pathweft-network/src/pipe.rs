//! The local named pipe (NET-07): one JSON request per line, one JSON answer
//! per line. Each connection reads the store through its own read-only SQLite
//! connection (WAL), so readers never block the writer; only Protect changes
//! write, and only for the installed Pathweft.exe (NET-19).

use crate::api;
use crate::ffi::*;
use crate::log::{info, warning};
use crate::service::Service;
use crate::store;
use std::io::{BufRead, BufReader, Read, Write};
use std::sync::atomic::Ordering;
use std::sync::Arc;
use std::time::Duration;

pub const PIPE_NAME: &str = r"\\.\pipe\Pathweft.Network.v1";
const MAX_CONNECTIONS: usize = 16;
/// Room for a filter with many addresses and for the suspicious list.
const MAX_LINE: u64 = 1024 * 1024;

fn create_instance(name: &[u16], sd: &LocalSd, first: bool) -> Result<Handle, String> {
    let sa = sd.attributes();
    let mode = PIPE_ACCESS_DUPLEX | if first { FILE_FLAG_FIRST_PIPE_INSTANCE } else { 0 };
    let h = unsafe {
        CreateNamedPipeW(name.as_ptr(), mode, PIPE_TYPE_BYTE | PIPE_READMODE_BYTE | PIPE_WAIT | PIPE_REJECT_REMOTE_CLIENTS, PIPE_UNLIMITED_INSTANCES, 1 << 16, 1 << 16, 0, &sa)
    };
    Handle::valid(h).ok_or_else(|| format!("CreateNamedPipe failed: error {}", last_error()))
}

fn send(stream: &mut impl Write, v: &serde_json::Value) -> std::io::Result<()> {
    let mut bytes = serde_json::to_vec(v).unwrap_or_default();
    bytes.push(b'\n');
    stream.write_all(&bytes)?;
    stream.flush()
}

/// Accepts connections until shutdown. One thread per connection.
pub fn serve(svc: Arc<Service>) -> Result<(), String> {
    let sd = LocalSd::from_sddl(&crate::config::pipe_sddl(&svc.config.allowed_users)).ok_or("bad pipe security descriptor")?;
    let name = wide(&svc.opts.pipe);
    let mut first = true;
    info!("listening on {}", svc.opts.pipe);
    while !svc.stopping() {
        let h = create_instance(&name, &sd, first)?;
        first = false;
        let ok = unsafe { ConnectNamedPipe(h.raw(), std::ptr::null_mut()) };
        if ok == 0 && last_error() != ERROR_PIPE_CONNECTED {
            continue;
        }
        if svc.stopping() {
            break;
        }
        if svc.connections.load(Ordering::Relaxed) >= MAX_CONNECTIONS {
            let _ = send(&mut PipeStream(h), &api::failure("too many connections"));
            continue;
        }
        svc.connections.fetch_add(1, Ordering::Relaxed);
        let svc2 = svc.clone();
        std::thread::spawn(move || {
            connection(&svc2, PipeStream(h));
            svc2.connections.fetch_sub(1, Ordering::Relaxed);
        });
    }
    Ok(())
}

/// True if the pipe client's image is `<install>\Pathweft.exe` beside this service.
fn client_is_pathweft(pipe: HANDLE) -> bool {
    let mut pid = 0u32;
    if unsafe { GetNamedPipeClientProcessId(pipe, &mut pid) } == 0 {
        return false;
    }
    let Some(image) = crate::procs::query_image(pid) else {
        return false;
    };
    let Some(want) = std::env::current_exe().ok().and_then(|me| crate::protect::installed_pathweft(&me)) else {
        return false;
    };
    crate::protect::same_path(&image, &want.to_string_lossy())
}

fn connection(svc: &Arc<Service>, stream: PipeStream) {
    let raw = stream.0.raw();
    let caller_allowed = client_is_pathweft(raw);
    let mut reader = BufReader::new(stream);
    let db = store::open_read(&svc.store_path);
    loop {
        let mut line = Vec::new();
        match reader.by_ref().take(MAX_LINE + 1).read_until(b'\n', &mut line) {
            Ok(0) | Err(_) => break,
            Ok(_) => {}
        }
        let too_long = line.len() as u64 > MAX_LINE;
        while line.last().is_some_and(|b| *b == b'\n' || *b == b'\r') {
            line.pop();
        }
        if line.is_empty() && !too_long {
            continue;
        }
        let answer = if too_long {
            api::failure(format!("request longer than {MAX_LINE} bytes"))
        } else {
            match &db {
                Ok(conn) => {
                    let runtime = || svc.runtime();
                    let retention = crate::options::Options::load(conn).retention(&svc.live.base);
                    let ctx = api::Context {
                        retention: &retention,
                        now: crate::timeutil::now_unix(),
                        runtime: &runtime,
                        caller_allowed,
                        store_path: Some(svc.store_path.as_path()),
                        runner: &crate::protect::SystemRunner,
                        live: Some(&svc.live),
                    };
                    api::handle(conn, &line, &ctx)
                }
                Err(e) => api::failure(format!("the store is unavailable: {e}")),
            }
        };
        if send(reader.get_mut(), &answer).is_err() || too_long {
            break;
        }
    }
    unsafe {
        FlushFileBuffers(raw);
        DisconnectNamedPipe(raw);
    }
}

/// Opens the pipe as a client.
pub fn connect(pipe: &str, wait: Duration) -> Result<PipeStream, String> {
    let name = wide(pipe);
    let deadline = std::time::Instant::now() + wait;
    loop {
        let h = unsafe { CreateFileW(name.as_ptr(), GENERIC_READ | GENERIC_WRITE, 0, std::ptr::null(), OPEN_EXISTING, SECURITY_SQOS_PRESENT | SECURITY_IDENTIFICATION, std::ptr::null_mut()) };
        if let Some(h) = Handle::valid(h) {
            return Ok(PipeStream(h));
        }
        let e = last_error();
        let left = deadline.saturating_duration_since(std::time::Instant::now());
        if e != ERROR_PIPE_BUSY || left.is_zero() {
            return Err(format!("{pipe}: {}", os_error(e)));
        }
        unsafe {
            WaitNamedPipeW(name.as_ptr(), left.as_millis().max(1) as u32);
        }
    }
}

/// Sends one request line and returns the answer line.
pub fn request(pipe: &str, json: &str) -> Result<String, String> {
    let stream = connect(pipe, Duration::from_secs(5))?;
    let mut reader = BufReader::new(stream);
    let mut line = json.trim().as_bytes().to_vec();
    line.push(b'\n');
    reader.get_mut().write_all(&line).map_err(|e| e.to_string())?;
    let mut answer = String::new();
    reader.read_line(&mut answer).map_err(|e| e.to_string())?;
    Ok(answer.trim_end().to_string())
}

/// Unblocks `serve` at shutdown by connecting once.
pub fn wake(pipe: &str) {
    if let Err(e) = connect(pipe, Duration::from_millis(200)) {
        warning!("pipe wake: {e}");
    }
}
