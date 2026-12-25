//! AMB-11: the engine's door. A pipe with a name nobody can guess, open to the signed-in user of this PC only, and a record
//! beside the settings that tells Pathweft the name and a token. One JSON object a line, answered with one line.
//! After OfficeControlServer.h of Darkaxt/OpenRGB-Ambient at 2fb7f47 (protocol 1).
use crate::config::refused;
use serde_json::{json, Value};
use std::{
    ffi::c_void,
    fs::{self, File},
    io::{self, Read, Write},
    mem::size_of,
    os::windows::io::FromRawHandle,
    path::{Path, PathBuf},
    ptr::null_mut,
    sync::{
        atomic::{AtomicBool, AtomicUsize, Ordering::SeqCst},
        Arc,
    },
};
use windows_sys::Win32::{
    Foundation::{CloseHandle, GetLastError, LocalFree, ERROR_PIPE_CONNECTED, HANDLE, INVALID_HANDLE_VALUE},
    Security::{
        Authorization::{ConvertSidToStringSidW, ConvertStringSecurityDescriptorToSecurityDescriptorW, SDDL_REVISION_1},
        Cryptography::{BCryptGenRandom, BCRYPT_USE_SYSTEM_PREFERRED_RNG},
        GetTokenInformation, TokenUser, SECURITY_ATTRIBUTES, TOKEN_QUERY, TOKEN_USER,
    },
    Storage::FileSystem::{FILE_FLAG_FIRST_PIPE_INSTANCE, PIPE_ACCESS_DUPLEX},
    System::{
        Pipes::{ConnectNamedPipe, CreateNamedPipeW, PIPE_REJECT_REMOTE_CLIENTS, PIPE_TYPE_BYTE, PIPE_UNLIMITED_INSTANCES, PIPE_WAIT},
        Threading::{GetCurrentProcess, OpenProcessToken},
    },
};

/// The largest request; a light map of 512 lights has about 60 KB.
const MOST: usize = 256 * 1024;
/// Windows that ask at the same time.
const CLIENTS: usize = 16;
pub const RECORD: &str = "lights-control.json";

/// Answers a request. `client` tells one connection from another; a `Null` request: this one has gone.
pub type Handler = Arc<dyn Fn(usize, Value) -> io::Result<Value> + Send + Sync>;

pub struct Pipe {
    name: String,
    record: PathBuf,
    ended: Arc<AtomicBool>,
}

fn random() -> io::Result<String> {
    let mut bytes = [0u8; 16];
    // SAFETY: the size is the array's
    let status = unsafe { BCryptGenRandom(null_mut(), bytes.as_mut_ptr(), bytes.len() as u32, BCRYPT_USE_SYSTEM_PREFERRED_RNG) };
    if status != 0 {
        return Err(io::Error::other("Windows gives no random numbers"));
    }
    Ok(bytes.iter().map(|b| format!("{b:02x}")).collect())
}

fn wide(text: &str) -> Vec<u16> {
    text.encode_utf16().chain([0]).collect()
}

/// The signed-in user as Windows writes it.
fn user() -> io::Result<String> {
    let mut token = null_mut();
    // u64 for the alignment of the structure
    let mut data = [0u64; 32];
    let mut size = 0;
    // SAFETY: Windows writes no more than the size it is told; the text is copied before it is given back
    unsafe {
        if OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &mut token) == 0 {
            return Err(io::Error::last_os_error());
        }
        let done = GetTokenInformation(token, TokenUser, data.as_mut_ptr().cast(), size_of::<[u64; 32]>() as u32, &mut size);
        let error = io::Error::last_os_error();
        CloseHandle(token);
        if done == 0 {
            return Err(error);
        }
        let mut text = null_mut();
        if ConvertSidToStringSidW((*data.as_ptr().cast::<TOKEN_USER>()).User.Sid, &mut text) == 0 {
            return Err(io::Error::last_os_error());
        }
        let length = (0..).take_while(|i| *text.add(*i) != 0).count();
        let sid = String::from_utf16_lossy(std::slice::from_raw_parts(text, length));
        LocalFree(text.cast());
        Ok(sid)
    }
}

/// One more end of the pipe that a client can take.
fn instance(name: &str, sid: &str, first: bool) -> io::Result<HANDLE> {
    // full access for this user and nobody else, and only for programs at least as trusted as an ordinary one
    let rights = wide(&format!("D:P(A;;GA;;;{sid})S:(ML;;NW;;;ME)"));
    let mut descriptor: *mut c_void = null_mut();
    // SAFETY: both texts end with a zero, and the descriptor lives until the pipe is made
    unsafe {
        if ConvertStringSecurityDescriptorToSecurityDescriptorW(rights.as_ptr(), SDDL_REVISION_1, &mut descriptor, null_mut()) == 0 {
            return Err(io::Error::last_os_error());
        }
        let security = SECURITY_ATTRIBUTES { nLength: size_of::<SECURITY_ATTRIBUTES>() as u32, lpSecurityDescriptor: descriptor, bInheritHandle: 0 };
        let open = PIPE_ACCESS_DUPLEX | if first { FILE_FLAG_FIRST_PIPE_INSTANCE } else { 0 };
        let kind = PIPE_TYPE_BYTE | PIPE_WAIT | PIPE_REJECT_REMOTE_CLIENTS;
        let pipe = CreateNamedPipeW(wide(&format!(r"\\.\pipe\{name}")).as_ptr(), open, kind, PIPE_UNLIMITED_INSTANCES, 65536, 65536, 0, &security);
        let error = io::Error::last_os_error();
        LocalFree(descriptor);
        if pipe == INVALID_HANDLE_VALUE { Err(error) } else { Ok(pipe) }
    }
}

impl Pipe {
    /// `folder`: where the record goes.
    pub fn open(folder: &Path, handler: Handler) -> io::Result<Self> {
        let pid = std::process::id();
        let (name, token, sid) = (format!("PathweftLights-{pid}-{}", random()?), random()?, user()?);
        let first = instance(&name, &sid, true)?;
        fs::create_dir_all(folder)?;
        let record = folder.join(RECORD);
        crate::replace(&record, json!({"endpoint": name, "token": token, "pid": pid, "protocol": 1}).to_string().as_bytes())?;
        let ended = Arc::new(AtomicBool::new(false));
        let door = Door { name: name.clone(), sid, token: token.into(), handler, ended: ended.clone(), inside: Arc::default() };
        // a handle is a number that every thread may use
        let first = first as usize;
        std::thread::Builder::new().name("pipe".into()).spawn(move || door.keep(first as HANDLE))?;
        Ok(Self { name, record, ended })
    }
}

impl Drop for Pipe {
    fn drop(&mut self) {
        self.ended.store(true, SeqCst);
        // the record of another copy that started meanwhile stays
        let ours = fs::read(&self.record).ok().and_then(|d| serde_json::from_slice::<Value>(&d).ok()).is_some_and(|r| r["endpoint"] == self.name);
        if ours {
            let _ = fs::remove_file(&self.record);
        }
        // the thread waits for a client: this is the last one
        let _ = File::options().read(true).write(true).open(format!(r"\\.\pipe\{}", self.name));
    }
}

struct Door {
    name: String,
    sid: String,
    token: Arc<str>,
    handler: Handler,
    ended: Arc<AtomicBool>,
    inside: Arc<AtomicUsize>,
}

impl Door {
    fn keep(self, first: HANDLE) {
        let mut next = Some(first);
        for client in 1.. {
            let Some(pipe) = next.take().or_else(|| instance(&self.name, &self.sid, false).ok()) else {
                std::thread::sleep(std::time::Duration::from_secs(1)); // Windows is out of memory
                if self.ended.load(SeqCst) {
                    return;
                }
                continue;
            };
            // SAFETY: the pipe is ours, and the file closes it
            let (came, stream) = unsafe {
                let came = ConnectNamedPipe(pipe, null_mut()) != 0 || GetLastError() == ERROR_PIPE_CONNECTED;
                (came, File::from_raw_handle(pipe.cast()))
            };
            if self.ended.load(SeqCst) {
                return;
            }
            if !came || self.inside.load(SeqCst) >= CLIENTS {
                continue;
            }
            self.inside.fetch_add(1, SeqCst);
            let (token, handler, inside) = (self.token.clone(), self.handler.clone(), self.inside.clone());
            let started = std::thread::Builder::new().name("pipe client".into()).spawn(move || {
                let _ = talk(stream, &token, |request| handler(client, request));
                let _ = handler(client, Value::Null);
                inside.fetch_sub(1, SeqCst);
            });
            if started.is_err() {
                self.inside.fetch_sub(1, SeqCst);
            }
        }
    }
}

/// Until the other side goes, or sends what no page of ours would send.
fn talk(mut stream: impl Read + Write, token: &str, mut handler: impl FnMut(Value) -> io::Result<Value>) -> io::Result<()> {
    let (mut pending, mut part) = (Vec::new(), vec![0; 65536]);
    loop {
        let n = stream.read(&mut part)?;
        if n == 0 {
            return Ok(());
        }
        pending.extend_from_slice(&part[..n]);
        while let Some(end) = pending.iter().position(|b| *b == b'\n') {
            let line: Vec<u8> = pending.drain(..=end).collect();
            if line.len() > MOST {
                return Ok(());
            }
            let answer = match serde_json::from_slice::<Value>(&line) {
                Err(_) => json!({"id": null, "ok": false, "error": "the request is not readable"}),
                Ok(request) if request["token"] != token => return Ok(()),
                Ok(mut request) => {
                    let id = request["id"].clone();
                    request["token"] = Value::Null;
                    let result = if id.is_null() { Err(refused("the request has no id")) } else { handler(request) };
                    match result {
                        Ok(result) => json!({"id": id, "ok": true, "result": result}),
                        Err(e) => json!({"id": id, "ok": false, "error": e.to_string()}),
                    }
                }
            };
            stream.write_all(format!("{answer}\n").as_bytes())?;
        }
        if pending.len() > MOST {
            return Ok(());
        }
    }
}

#[cfg(test)]
pub(crate) mod tests {
    use super::*;
    use crate::store::Scratch;
    use std::{io::BufRead, io::BufReader, sync::Mutex, time::Duration};

    pub(crate) struct Client(BufReader<File>, String);

    impl Client {
        pub(crate) fn new(record: &Value) -> Self {
            let path = format!(r"\\.\pipe\{}", record["endpoint"].as_str().unwrap());
            let mut tries = 0;
            let file = loop {
                match File::options().read(true).write(true).open(&path) {
                    Ok(file) => break file,
                    Err(e) if tries == 200 => panic!("{e}"),
                    Err(_) => std::thread::sleep(Duration::from_millis(5)), // the next end is being made
                }
                tries += 1;
            };
            Self(BufReader::new(file), record["token"].as_str().unwrap().to_owned())
        }
        fn send(&mut self, bytes: &[u8]) {
            let _ = self.0.get_mut().write_all(bytes);
        }
        /// `None`: the door was shut.
        fn answer(&mut self) -> Option<Value> {
            let mut line = String::new();
            self.0.read_line(&mut line).ok().filter(|n| *n > 0)?;
            Some(serde_json::from_str(&line).unwrap())
        }
        pub(crate) fn ask(&mut self, mut request: Value) -> Option<Value> {
            request["token"] = json!(self.1);
            self.send(format!("{request}\n").as_bytes());
            self.answer()
        }
    }

    type Seen = Arc<Mutex<Vec<(usize, Value)>>>;

    fn open(name: &str) -> (Scratch, Pipe, Value, Seen) {
        let (scratch, seen) = (Scratch::new(name), Seen::default());
        let notes = seen.clone();
        let handler: Handler = Arc::new(move |client, request| {
            notes.lock().unwrap().push((client, request.clone()));
            if request["command"] == "echo" { Ok(request["payload"].clone()) } else { Err(refused("not known")) }
        });
        let pipe = Pipe::open(&scratch.0, handler).unwrap();
        let record = serde_json::from_slice(&fs::read(scratch.0.join(RECORD)).unwrap()).unwrap();
        (scratch, pipe, record, seen)
    }

    #[test]
    fn requests_are_answered_also_in_pieces_and_side_by_side() {
        let (scratch, pipe, record, seen) = open("pipe-answers");
        assert_eq!((&record["protocol"], &record["pid"]), (&json!(1), &json!(std::process::id())));
        let (mut one, mut two) = (Client::new(&record), Client::new(&record));
        let text = format!("{}\n", json!({"id": 1, "token": one.1, "command": "echo", "payload": "x".repeat(100_000)}));
        one.send(&text.as_bytes()[..5]);
        assert_eq!(two.ask(json!({"id": 7, "command": "echo", "payload": {"a": 1}})).unwrap(), json!({"id": 7, "ok": true, "result": {"a": 1}}));
        one.send(&text.as_bytes()[5..]);
        assert_eq!(one.answer().unwrap()["result"].as_str().unwrap().len(), 100_000);
        assert_eq!(one.ask(json!({"id": 2, "command": "fly"})).unwrap(), json!({"id": 2, "ok": false, "error": "not known"}));
        assert_eq!(one.ask(json!({"command": "echo"})).unwrap()["ok"], false);
        one.send(b"nonsense\n");
        assert_eq!(one.answer().unwrap()["ok"], false);
        assert!(seen.lock().unwrap().iter().all(|(_, r)| r["token"].is_null()), "the token goes no further");
        drop(one);
        let gone = || seen.lock().unwrap().iter().any(|(_, r)| r.is_null());
        for _ in 0..400 {
            if gone() {
                break;
            }
            std::thread::sleep(Duration::from_millis(5));
        }
        assert!(gone(), "it is told when a client goes");
        drop(pipe);
        assert!(!scratch.0.join(RECORD).exists());
        let path = format!(r"\\.\pipe\{}", record["endpoint"].as_str().unwrap());
        drop(two);
        for _ in 0..400 {
            if File::open(&path).is_err() {
                return;
            }
            std::thread::sleep(Duration::from_millis(5));
        }
        panic!("the pipe is still there");
    }

    #[test]
    fn strangers_and_endless_requests_are_shown_out() {
        let (_scratch, _pipe, record, seen) = open("pipe-strangers");
        let mut stranger = Client::new(&record);
        stranger.1 = "guess".into();
        assert!(stranger.ask(json!({"id": 1, "command": "echo"})).is_none());
        let mut endless = Client::new(&record);
        endless.send(&vec![b'x'; MOST + 70_000]);
        assert!(endless.answer().is_none());
        assert!(seen.lock().unwrap().iter().all(|(_, r)| r.is_null()));
        // the door is still open
        assert_eq!(Client::new(&record).ask(json!({"id": 1, "command": "echo", "payload": 5})).unwrap()["result"], 5);
    }

    #[test]
    fn the_record_of_another_copy_stays() {
        let (scratch, pipe, _, _) = open("pipe-record");
        fs::write(scratch.0.join(RECORD), b"{\"endpoint\": \"another\"}").unwrap();
        drop(pipe);
        assert!(scratch.0.join(RECORD).exists());
    }
}
