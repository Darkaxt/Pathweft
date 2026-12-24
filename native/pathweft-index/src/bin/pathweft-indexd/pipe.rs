//! The local named pipe (SPEC IDX-07) and request handling.

use crate::archives::ArchiveStore;
use crate::config::FolderRoot;
use crate::content::{self, ContentStore};
use crate::kinds;
use crate::log::{info, warning};
use crate::scan;
use crate::security::{self, CallerAccess, ClientToken, LocalSd};
use crate::state::{Kind, Service, Slot};
use pathweft_index::ffi::*;
use pathweft_index::protocol::*;
use pathweft_index::magic;
use pathweft_index::query::{self, Access, Outcome, Unknown};
use std::sync::atomic::Ordering;
use std::sync::{Arc, Mutex, PoisonError, Weak};
use std::time::{Duration, Instant};

const MAX_CONNECTIONS: usize = 16;
/// COLS-07: how long `file_kinds` may spend reading files the index has no kind for.
const KIND_READ_BUDGET: Duration = Duration::from_millis(200);
const ACCESS_ROUNDS: usize = 4;

fn create_instance(name: &[u16], sd: &LocalSd, first: bool) -> Result<Handle, String> {
    let sa = sd.attributes();
    let mode = PIPE_ACCESS_DUPLEX | if first { FILE_FLAG_FIRST_PIPE_INSTANCE } else { 0 };
    let h = unsafe {
        CreateNamedPipeW(name.as_ptr(), mode, PIPE_TYPE_BYTE | PIPE_READMODE_BYTE | PIPE_WAIT | PIPE_REJECT_REMOTE_CLIENTS, PIPE_UNLIMITED_INSTANCES, 1 << 16, 1 << 16, 0, &sa)
    };
    Handle::valid(h).ok_or_else(|| format!("CreateNamedPipe failed: error {}", last_error()))
}

/// Accepts connections until shutdown. One thread per connection.
pub fn serve(svc: Arc<Service>) -> Result<(), String> {
    let allowed = svc.config.lock().unwrap_or_else(PoisonError::into_inner).allowed_users.clone();
    let sd = LocalSd::from_sddl(&security::pipe_sddl(&allowed)).ok_or("bad pipe security descriptor")?;
    let name = wide(&svc.opts.pipe);
    let mut first = true;
    let mut backoff = RETRY_FIRST;
    let idle = Arc::new(Idle::default());
    {
        let (svc, idle) = (svc.clone(), idle.clone());
        std::thread::Builder::new()
            .name("pipe idle".into())
            .spawn(move || {
                while !svc.stopping() {
                    std::thread::sleep(IDLE_CHECK);
                    let n = idle.reap(IDLE_TIMEOUT);
                    if n > 0 {
                        info!("closing {n} pipe connection(s) that waited {} s on their client", IDLE_TIMEOUT.as_secs());
                    }
                }
            })
            .map_err(|e| format!("cannot start the idle-connection check: {e}"))?;
    }
    info!("listening on {}", svc.opts.pipe);
    while !svc.stopping() {
        let h = match create_instance(&name, &sd, first) {
            Ok(h) => h,
            // The first instance fails when another server owns the name.
            Err(e) if first => return Err(e),
            Err(e) => {
                // A later failure (out of resources, for one) is retried:
                // the pipe must not stay gone while the service runs.
                warning!("{e}; retrying in {} ms", backoff.as_millis());
                std::thread::sleep(backoff);
                backoff = (backoff * 2).min(RETRY_MAX);
                continue;
            }
        };
        first = false;
        backoff = RETRY_FIRST;
        let ok = unsafe { ConnectNamedPipe(h.raw(), std::ptr::null_mut()) };
        if ok == 0 && last_error() != ERROR_PIPE_CONNECTED {
            continue;
        }
        if svc.stopping() {
            break;
        }
        if svc.connections.load(Ordering::Relaxed) >= MAX_CONNECTIONS {
            let mut s = PipeStream(h);
            let reply = serde_json::to_vec(&Response::failure("too many connections")).unwrap_or_default();
            let _ = write_frame(&mut s, &reply);
            continue;
        }
        svc.connections.fetch_add(1, Ordering::Relaxed);
        let (svc2, idle) = (svc.clone(), idle.clone());
        std::thread::spawn(move || {
            // The slot is given back however the connection ends, a panic
            // included; a panicking request drops only its own connection.
            let _slot = ConnectionSlot(&svc2);
            let stream = PipeStream(h);
            let waiting = idle.register();
            if std::panic::catch_unwind(std::panic::AssertUnwindSafe(|| connection(&svc2, stream, waiting.as_deref()))).is_err() {
                warning!("a request panicked; its connection was closed");
            }
        });
    }
    Ok(())
}

/// I6: how long a connection may wait on its client (for a request, or for
/// the client to take a response) before it is closed, so that stalled
/// clients cannot hold all `MAX_CONNECTIONS`. Clients reconnect when needed.
const IDLE_TIMEOUT: Duration = Duration::from_secs(120);
const IDLE_CHECK: Duration = Duration::from_secs(5);
/// B16: retry pace when a pipe instance cannot be created.
const RETRY_FIRST: Duration = Duration::from_millis(100);
const RETRY_MAX: Duration = Duration::from_secs(5);

/// One connection thread's wait on its client.
struct Waiting {
    /// Since when the thread waits on the client; `None` while it works.
    since: Mutex<Option<Instant>>,
    thread: Handle,
}

/// The connections, for closing idle ones.
#[derive(Default)]
struct Idle {
    list: Mutex<Vec<Weak<Waiting>>>,
}

impl Idle {
    /// Registers the calling connection thread. `None` (no idle limit for
    /// this connection) if its thread handle cannot be opened.
    fn register(&self) -> Option<Arc<Waiting>> {
        let thread = Handle::valid(unsafe { OpenThread(THREAD_TERMINATE, 0, GetCurrentThreadId()) })?;
        let w = Arc::new(Waiting { since: Mutex::new(None), thread });
        let mut list = self.list.lock().unwrap_or_else(PoisonError::into_inner);
        list.retain(|w| w.strong_count() > 0);
        list.push(Arc::downgrade(&w));
        Some(w)
    }

    /// Cancels the client wait of connections that have waited `limit` or
    /// longer; their threads then end the connection. Returns how many.
    fn reap(&self, limit: Duration) -> usize {
        let live: Vec<Arc<Waiting>> = self.list.lock().unwrap_or_else(PoisonError::into_inner).iter().filter_map(Weak::upgrade).collect();
        let mut n = 0;
        for w in live {
            // Held while cancelling: the thread cannot leave the wait (and
            // start other I/O, which must not be cancelled) meanwhile.
            let since = w.since.lock().unwrap_or_else(PoisonError::into_inner);
            if since.is_some_and(|t| t.elapsed() >= limit) {
                unsafe {
                    CancelSynchronousIo(w.thread.raw());
                }
                n += 1;
            }
        }
        n
    }
}

/// Runs `f` (a pipe read or write) as a wait on the client.
fn on_client<T>(waiting: Option<&Waiting>, f: impl FnOnce() -> T) -> T {
    if let Some(w) = waiting {
        *w.since.lock().unwrap_or_else(PoisonError::into_inner) = Some(Instant::now());
    }
    let r = f();
    if let Some(w) = waiting {
        *w.since.lock().unwrap_or_else(PoisonError::into_inner) = None;
    }
    r
}

/// The response frame's payload. B16: a response over the frame limit is
/// replaced by an error the client can act on, instead of a dropped
/// connection.
fn encode(response: &Response, limit: usize) -> Vec<u8> {
    let bytes = serde_json::to_vec(response).unwrap_or_default();
    if bytes.len() <= limit {
        return bytes;
    }
    let mb = |b: usize| b.div_ceil(1 << 20);
    warning!("a response of {} MB exceeds the {} MB frame limit", mb(bytes.len()), mb(limit));
    let mut r = Response::failure(format!(
        "the response ({} MB) exceeds the {} MB frame limit; ask for fewer results (count) or locations",
        mb(bytes.len()),
        mb(limit)
    ));
    r.elapsed_us = response.elapsed_us;
    serde_json::to_vec(&r).unwrap_or_default()
}

/// Counts one open connection until dropped.
struct ConnectionSlot<'a>(&'a Service);

impl Drop for ConnectionSlot<'_> {
    fn drop(&mut self) {
        self.0.connections.fetch_sub(1, Ordering::Relaxed);
    }
}

/// Unblocks `serve` at shutdown by connecting once.
pub fn wake(pipe: &str) {
    let _ = pathweft_index::client::Client::connect_to(pipe, std::time::Duration::from_millis(200));
}

fn connection(svc: &Arc<Service>, mut stream: PipeStream, waiting: Option<&Waiting>) {
    let mut client: Option<ClientToken> = None;
    loop {
        let frame = match on_client(waiting, || read_frame(&mut stream)) {
            Ok(Some(f)) => f,
            _ => break,
        };
        if client.is_none() {
            match security::client_token(stream.0.raw()) {
                Ok(c) => {
                    svc.tokens.remember(&c);
                    client = Some(c);
                }
                Err(e) => {
                    warning!("caller identity: {e}");
                    let reply = serde_json::to_vec(&Response::failure(format!("caller identity unavailable: {e}"))).unwrap_or_default();
                    let _ = on_client(waiting, || write_frame(&mut stream, &reply));
                    break;
                }
            }
        }
        let c = client.as_ref().unwrap();
        let t = Instant::now();
        let mut response = match serde_json::from_slice::<Request>(&frame) {
            Ok(req) => handle(svc, c, req),
            Err(e) => Response::failure(format!("bad request: {e}")),
        };
        response.elapsed_us = t.elapsed().as_micros() as u64;
        let bytes = encode(&response, MAX_FRAME);
        drop(response);
        if on_client(waiting, || write_frame(&mut stream, &bytes)).is_err() {
            break;
        }
    }
    // Waits for the client to take the last response: a wait on the client.
    on_client(waiting, || unsafe { FlushFileBuffers(stream.0.raw()) });
    unsafe {
        DisconnectNamedPipe(stream.0.raw());
    }
}

/// A query that also looks inside archives (IDX-24).
fn query_archives(svc: &Arc<Service>, refs: &[query::StoreRef], q: &QueryRequest, access: &mut CallerAccess) -> Result<query::QueryResult, String> {
    let store = archives(svc)?;
    let mem = store.mem();
    let lookup = svc.content.as_ref().map(|c| c as &dyn query::Content);
    let view = with_access(access, |access| Ok(mem.view(refs, access, store)))?;
    with_access(access, |access| query::query_with(refs, q, access, lookup, Some(&view)))
}

fn mark_updating(slots: &[Arc<Slot>], r: &mut Response) {
    r.updating_stores = slots.iter().filter(|s| s.updating()).map(|s| s.name.clone()).collect();
    r.updating = !r.updating_stores.is_empty();
}

/// Runs `f` until it stops asking for access decisions.
fn with_access<T>(
    access: &mut CallerAccess,
    mut f: impl FnMut(&CallerAccess) -> Result<Outcome<T>, String>,
) -> Result<T, String> {
    for _ in 0..ACCESS_ROUNDS {
        match f(access)? {
            Outcome::Done(v) => return Ok(v),
            Outcome::NeedAccess(u) => access.resolve(&u),
        }
    }
    Err("access evaluation did not converge".into())
}

/// COLS-07: the content kind of each file whose folder the caller may list.
/// Kinds the index does not have yet are read now, as the caller, within
/// `KIND_READ_BUDGET`; the rest are pending.
fn file_kinds(svc: &Arc<Service>, client: &ClientToken, paths: Vec<String>) -> Response {
    let (slots, refs) = svc.snapshot();
    let mut access = CallerAccess::new(svc, client);
    let found = query::resolve_paths(&refs, &paths, false);
    let store_of = |slot: usize| refs.iter().find(|s| s.slot == slot).map(|s| s.store.clone());
    // the security ID of each file the caller may read
    let listable = with_access(&mut access, |access| {
        let mut unknown = Vec::new();
        let mut out = Vec::with_capacity(found.len());
        for f in &found {
            let Some((slot, r)) = *f else {
                out.push(None);
                continue;
            };
            let Some(store) = store_of(slot) else {
                out.push(None);
                continue;
            };
            let st = store.read().unwrap();
            let Some(rec) = st.get(r) else {
                out.push(None);
                continue;
            };
            // A kind tells what the file holds: only for callers who may read
            // the file itself (list access on a file is read access).
            match access.listable(slot, rec.sec) {
                Some(v) => out.push((v && !rec.is_dir()).then_some(rec.sec)),
                None => {
                    unknown.push(Unknown { slot, sec: rec.sec, dir: r });
                    out.push(None);
                }
            }
        }
        Ok(if unknown.is_empty() { Outcome::Done(out) } else { Outcome::NeedAccess(unknown) })
    });
    let listable = match listable {
        Ok(v) => v,
        Err(e) => return Response::failure(e),
    };
    let deadline = Instant::now() + KIND_READ_BUDGET;
    let mut kinds = Vec::with_capacity(paths.len());
    for ((path, f), may) in paths.into_iter().zip(found).zip(listable) {
        let mut k = FileKind { path, ..Default::default() };
        if let (Some((slot, r)), Some(sec)) = (f, may) {
            if let Some(store) = store_of(slot) {
                // The record must still be a file with the security ID that
                // was checked (not deleted and its slot reused meanwhile).
                let same = |st: &pathweft_index::store::Store| st.get(r).is_some_and(|x| x.sec == sec && !x.is_dir());
                let first = {
                    let st = store.read().unwrap();
                    same(&*st).then(|| st.kind(r))
                };
                let Some(mut kind) = first else {
                    kinds.push(k);
                    continue;
                };
                if kind == 0 {
                    if Instant::now() >= deadline {
                        k.pending = true;
                    } else {
                        kind = kinds::read_now(&client.token, &store, r, deadline).unwrap_or(0);
                    }
                }
                let st = store.read().unwrap();
                if kind != 0 && same(&*st) {
                    k.kind = Some(magic::id(kind).to_string());
                    k.label = Some(magic::label(kind).to_string());
                    k.mismatch = magic::mismatch(st.name(r), kind).map(str::to_string);
                }
            }
        }
        kinds.push(k);
    }
    let mut r = Response { ok: true, kinds: Some(kinds), ..Default::default() };
    mark_updating(&slots, &mut r);
    r
}

pub fn handle(svc: &Arc<Service>, client: &ClientToken, req: Request) -> Response {
    match req {
        Request::Query(q) => {
            let (slots, refs) = svc.snapshot();
            let mut access = CallerAccess::new(svc, client);
            let lookup = svc.content.as_ref().map(|c| c as &dyn query::Content);
            let inside = q.archives != ArchiveMode::Hide;
            let result = if inside {
                query_archives(svc, &refs, &q, &mut access)
            } else {
                with_access(&mut access, |access| query::query(&refs, &q, access, lookup))
            };
            match result {
                Ok(result) => {
                    let mut r = Response { ok: true, total: Some(result.total), hits: Some(result.hits), ..Default::default() };
                    mark_updating(&slots, &mut r);
                    if inside && svc.archives.as_ref().is_some_and(|a| !a.loaded()) {
                        r.updating = true;
                        r.updating_stores.push("archives".into());
                    }
                    r
                }
                Err(e) => Response::failure(e),
            }
        }
        Request::FolderSizes { paths } => {
            let (slots, refs) = svc.snapshot();
            let mut access = CallerAccess::new(svc, client);
            let found = match with_access(&mut access, |access| Ok(query::folder_sizes(&refs, &paths, access))) {
                Ok(f) => f,
                Err(e) => return Response::failure(e),
            };
            let sizes = paths
                .into_iter()
                .zip(found)
                .map(|(path, f)| FolderSize {
                    path,
                    size: f.map(|f| f.size),
                    newest: f.map(|f| f.newest).filter(|&t| t > 0),
                    files: f.map(|f| f.files),
                    dirs: f.map(|f| f.dirs),
                    hidden_files: f.map(|f| f.hidden_files),
                    hidden_dirs: f.map(|f| f.hidden_dirs),
                })
                .collect();
            let mut r = Response { ok: true, sizes: Some(sizes), ..Default::default() };
            mark_updating(&slots, &mut r);
            r
        }
        Request::FileKinds { paths } => file_kinds(svc, client, paths),
        Request::Status => {
            let slots = svc.all();
            let mut r = Response { ok: true, status: Some(status(svc, client, &slots)), ..Default::default() };
            mark_updating(&slots, &mut r);
            r
        }
        Request::FolderAdd { path, rescan_minutes } => folder_add(svc, client, path, rescan_minutes),
        Request::FolderRemove { path } => {
            let name = scan::root_name(&path);
            let Some(slot) = svc.find(&name) else { return Response::failure(format!("{name} is not an indexed folder")) };
            match &slot.kind {
                Kind::Folder(f) if f.owner.eq_ignore_ascii_case(&client.sid) => {}
                Kind::Folder(_) => return Response::failure("only the user who added a folder can remove it"),
                Kind::Ntfs => return Response::failure(format!("{name} is an NTFS volume; exclude it in the config instead")),
            }
            if let (Some(removed), Kind::Folder(root)) = (svc.remove_slot(&name), &slot.kind) {
                scan::forget(svc, &removed, root);
            }
            svc.config.lock().unwrap_or_else(PoisonError::into_inner).folders.retain(|f| !scan::root_name(&f.path).eq_ignore_ascii_case(&name));
            if let Err(e) = svc.save_config() {
                return Response::failure(format!("removed, but the config was not saved: {e}"));
            }
            info!("folder removed: {name}");
            Response { ok: true, ..Default::default() }
        }
        Request::Rescan { target } => {
            let name = drive_target(&target).unwrap_or_else(|| scan::root_name(&target));
            let slot = svc.find(&name).or_else(|| svc.find(&scan::root_name(&target)));
            match slot {
                Some(s) => {
                    s.refresh.store(true, Ordering::Relaxed);
                    s.poke();
                    info!("re-read requested for {}", s.name);
                    Response { ok: true, ..Default::default() }
                }
                None => Response::failure(format!("{target} is not indexed")),
            }
        }
        req @ (Request::ArchiveScopeAdd { .. }
        | Request::ArchiveScopeRemove { .. }
        | Request::ArchiveScopePause { .. }
        | Request::ArchiveScopes
        | Request::ArchiveNext { .. }
        | Request::ArchiveBegin { .. }
        | Request::ArchivePut { .. }
        | Request::ArchiveCommit(_)
        | Request::ArchiveState { .. }
        | Request::ArchiveStatus) => done(archives(svc).and_then(|a| archive_op(svc, client, a, req))),
        other => match store(svc) {
            Ok(c) => content_op(svc, client, c, other),
            Err(r) => r,
        },
    }
}

fn store(svc: &Service) -> Result<&ContentStore, Response> {
    svc.content.as_ref().ok_or_else(|| {
        Response::failure(match &svc.content_error {
            Some(e) => format!("the content index is unavailable: {e}"),
            None => "this instance has no content index".into(),
        })
    })
}

fn archives(svc: &Service) -> Result<&ArchiveStore, String> {
    svc.archives.as_ref().ok_or_else(|| match &svc.archives_error {
        Some(e) => format!("the archive index is unavailable: {e}"),
        None => "this instance has no archive index".into(),
    })
}

/// Whether archives on the folder root at `path` may be listed (IDX-22): only
/// a drive that Windows gives the owner as a local disk, as Google Drive is.
/// Network shares and Tresorit, whose drive is a network one, are refused.
pub fn local_root(client: &ClientToken, path: &str) -> bool {
    let b = path.as_bytes();
    if b.len() < 2 || b[1] != b':' {
        return false;
    }
    let Some(_imp) = scan::Impersonation::begin(&client.token) else { return false };
    matches!(unsafe { GetDriveTypeW(wide(&format!("{}\\", &path[..2])).as_ptr()) }, DRIVE_FIXED | DRIVE_REMOVABLE)
}

/// The archive ops (SPEC IDX-22, IDX-23, protocol 3).
fn archive_op(svc: &Arc<Service>, client: &ClientToken, a: &ArchiveStore, req: Request) -> Result<Response, String> {
    let ok = Response { ok: true, ..Default::default() };
    Ok(match req {
        Request::ArchiveScopeAdd { path } => {
            let (slots, refs) = svc.snapshot();
            if query::resolve_paths(&refs, &[path.clone()], true)[0].is_none() {
                return Err(format!("{path} is not an indexed folder"));
            }
            let root = content::covering(&slots, path.trim_end_matches('\\'));
            if root.is_some_and(|s| matches!(s.kind, Kind::Folder(_))) && !local_root(client, &path) {
                return Err(format!("{path}: archives on network shares and network drives are not listed"));
            }
            info!("archive scope: {}", a.scope_add(&path)?);
            a.poke();
            ok
        }
        Request::ArchiveScopeRemove { path } => {
            let n = a.scope_remove(&path)?;
            info!("archive scope removed: {path} ({n} archives purged)");
            ok
        }
        Request::ArchiveScopePause { path, paused } => {
            a.scope_pause(&path, paused)?;
            info!("archive scope {path} {}", if paused { "paused" } else { "resumed" });
            ok
        }
        Request::ArchiveScopes => Response { scopes: Some(a.scopes()?), ..ok },
        Request::ArchiveNext { count, version } => {
            let (list, retry_after) = a.next(count, version)?;
            Response { archives: Some(list.into()), retry_after, ..ok }
        }
        Request::ArchiveBegin { id, lease, version, read } => Response { limits: Some(a.begin(id, &lease, version, read)?), ..ok },
        Request::ArchivePut { id, lease, seq, entries } => Response { entries: Some(a.put(id, &lease, seq, entries)?), ..ok },
        Request::ArchiveCommit(c) => {
            let (_, refs) = svc.snapshot();
            let present = a.path_of(c.id).and_then(|p| content::present(&refs, &p));
            Response { state: Some(a.commit(&c, present)?.into()), ..ok }
        }
        Request::ArchiveState { folder } => {
            if !content::may_list(svc, &client.sid, client.token.raw(), &folder) {
                return Err(format!("{folder}: access denied"));
            }
            Response { archives: Some(a.state(&folder)?), ..ok }
        }
        Request::ArchiveStatus => Response { archives: Some(a.status()?), ..ok },
        _ => return Err("unexpected request".into()),
    })
}

fn done(r: Result<Response, String>) -> Response {
    r.unwrap_or_else(Response::failure)
}

/// The content index ops (SPEC IDX-15..19, protocol 2).
fn content_op(svc: &Arc<Service>, client: &ClientToken, c: &ContentStore, req: Request) -> Response {
    let ok = || Response { ok: true, ..Default::default() };
    match req {
        Request::ContentScopeAdd { path } => done((|| {
            let (_, refs) = svc.snapshot();
            if query::resolve_paths(&refs, &[path.clone()], true)[0].is_none() {
                return Err(format!("{path} is not an indexed folder"));
            }
            let msg = c.scope_add(&path)?;
            info!("content scope: {msg}");
            svc.content_poke();
            Ok(ok())
        })()),
        Request::ContentScopeRemove { path } => done(c.scope_remove(&path).map(|n| {
            info!("content scope removed: {path} ({n} files purged)");
            ok()
        })),
        Request::ContentScopes => done(c.scopes().map(|s| Response { ok: true, scopes: Some(s), ..Default::default() })),
        Request::ContentNext { count, version } => done(c.next(count, version).map(|f| Response { ok: true, files: Some(f), ..Default::default() })),
        Request::ContentPut { id, version, read, after, chunks, last } => {
            let present = if last {
                let (_, refs) = svc.snapshot();
                c.path_of(id).and_then(|p| content::present(&refs, &p))
            } else {
                None
            };
            done(c.put(id, version, read, after, &chunks, last, present).map(|_| ok()))
        }
        Request::ContentFail { id, version, read, error, unsupported } => done(c.fail(id, version, read, &error, unsupported).map(|_| ok())),
        Request::ContentState { folder } => {
            if !content::may_list(svc, &client.sid, client.token.raw(), &folder) {
                return Response::failure(format!("{folder}: access denied"));
            }
            done(c.state(&folder).map(|f| Response { ok: true, files: Some(f), ..Default::default() }))
        }
        Request::ContentStatus => done(c.status().map(|s| Response { ok: true, content: Some(s), ..Default::default() })),
        _ => Response::failure("unexpected request"),
    }
}

fn folder_add(svc: &Arc<Service>, client: &ClientToken, path: String, rescan_minutes: Option<u32>) -> Response {
    if !svc.opts.folders {
        return Response::failure("folder roots are disabled in this instance");
    }
    if let Err(e) = folder_path(&path) {
        return Response::failure(e);
    }
    let name = scan::root_name(&path);
    if svc.find(&name).is_some() {
        return Response::failure(format!("{name} is already indexed"));
    }
    let roots: Vec<(String, bool)> = svc.all().iter().map(|s| (s.name.clone(), s.kind == Kind::Ntfs)).collect();
    if let Err(e) = overlap(&name, &roots, &crate::service::ntfs_letters(svc)) {
        return Response::failure(e);
    }
    let root = FolderRoot { path: path.clone(), owner: client.sid.clone(), rescan_minutes: rescan_minutes.unwrap_or(360) };
    let Some(slot) = svc.add_slot(name.clone(), Kind::Folder(root.clone())) else {
        return Response::failure(format!("{name} is already indexed"));
    };
    svc.config.lock().unwrap_or_else(PoisonError::into_inner).folders.push(root.clone());
    let saved = svc.save_config();
    crate::service::spawn_folder(svc.clone(), slot, root);
    info!("folder added: {name} by {}", client.sid);
    match saved {
        Ok(()) => Response { ok: true, ..Default::default() },
        Err(e) => Response::failure(format!("indexing, but the config was not saved: {e}")),
    }
}

/// `C:` for a `rescan` target naming a drive (`c:` or `C:\`).
fn drive_target(target: &str) -> Option<String> {
    let b = target.as_bytes();
    let drive = (2..=3).contains(&b.len()) && b[0].is_ascii_alphabetic() && b[1] == b':' && (b.len() == 2 || b[2] == b'\\');
    drive.then(|| target[..2].to_ascii_uppercase())
}

const FOLDER_FORM: &str = "the folder must be an absolute path (X:\\... or \\\\server\\share\\...)";

/// B17: checks a folder root's form: a drive letter, colon and backslash, or
/// `\\server\share`, then folder names; no `.` or `..` components (names that
/// merely contain dots are fine), no empty ones, no `/`.
fn folder_path(path: &str) -> Result<(), String> {
    let bad = |why: &str| Err(format!("{path}: {FOLDER_FORM}; {why}"));
    let p = path.trim_end_matches('\\');
    if path != path.trim() || path.contains('/') {
        return bad("use backslashes and no surrounding spaces");
    }
    let b = p.as_bytes();
    let rest = if let Some(unc) = p.strip_prefix(r"\\") {
        let mut parts = unc.splitn(3, '\\');
        let (server, share) = (parts.next().unwrap_or(""), parts.next().unwrap_or(""));
        if server.is_empty() || share.is_empty() || server == "?" || server == "." {
            return bad("a network folder needs a server and a share");
        }
        parts.next().unwrap_or("")
    } else if b.len() >= 2 && b[0].is_ascii_alphabetic() && b[1] == b':' && (b.len() == 2 || b[2] == b'\\') {
        p.get(3..).unwrap_or("")
    } else {
        return bad("it does not start with a drive letter or a server and share");
    };
    if !rest.is_empty() && rest.split('\\').any(|c| c.is_empty() || c == "." || c == "..") {
        return bad("it contains an empty, `.` or `..` folder name");
    }
    Ok(())
}

/// Whether `path` is `root` or below it (ASCII case-insensitive, whole names).
fn within(path: &str, root: &str) -> bool {
    let (p, r) = (path.as_bytes(), root.trim_end_matches('\\').as_bytes());
    p.len() >= r.len() && p[..r.len()].eq_ignore_ascii_case(r) && (p.len() == r.len() || p[r.len()] == b'\\')
}

/// B17: a folder root must not repeat what is indexed already: a folder on
/// an indexed NTFS volume, or one inside, equal to or containing another
/// folder root, would show the same files twice. `roots` are the current
/// slots (name, is NTFS); `volumes` the NTFS letters the service indexes.
fn overlap(name: &str, roots: &[(String, bool)], volumes: &[String]) -> Result<(), String> {
    let name = name.trim_end_matches('\\');
    for v in volumes.iter().chain(roots.iter().filter(|r| r.1).map(|r| &r.0)) {
        if within(name, v) {
            return Err(format!("{name} is on {v}, an NTFS volume the index already covers; search it there"));
        }
    }
    for (root, _) in roots.iter().filter(|r| !r.1) {
        let root = root.trim_end_matches('\\');
        if within(name, root) {
            return Err(format!("{name} is inside the folder root {root}, which is indexed already"));
        }
        if within(root, name) {
            return Err(format!("{name} contains the folder root {root}; remove that one first"));
        }
    }
    Ok(())
}

fn status(svc: &Service, client: &ClientToken, slots: &[Arc<Slot>]) -> Status {
    let mut mem = PROCESS_MEMORY_COUNTERS_EX { cb: std::mem::size_of::<PROCESS_MEMORY_COUNTERS_EX>() as u32, ..Default::default() };
    let cb = mem.cb;
    unsafe {
        K32GetProcessMemoryInfo(GetCurrentProcess(), &mut mem, cb);
    }
    let stores = slots
        .iter()
        .map(|s| {
            let h = s.health.lock().unwrap_or_else(PoisonError::into_inner).clone();
            let store = s.store();
            let st = store.read().unwrap();
            let (kind, owner) = match &s.kind {
                Kind::Ntfs => ("ntfs", None),
                Kind::Folder(f) => ("folder", Some(f.owner.clone())),
            };
            StoreStatus {
                name: s.name.clone(),
                kind: kind.into(),
                state: h.state.into(),
                items: st.live,
                folders: st.dirs,
                journal_id: h.journal_id,
                next_usn: h.next_usn,
                load_ms: h.load_ms,
                reloads: h.reloads,
                applied_changes: h.applied,
                memory_bytes: st.memory_bytes(),
                memory: Some({
                    let (records_bytes, names_bytes, key_map_bytes) = st.memory_parts();
                    StoreMemory {
                        records_bytes,
                        names_bytes,
                        key_map_bytes,
                        dead_slots: st.dead_slots() as u64,
                        free_slots: st.free_slots() as u64,
                        unused_name_bytes: st.garbage() as u64,
                        freed_shared_name_bytes: st.freed_shared_name_bytes() as u64,
                    }
                }),
                error: h.error.clone(),
                owner,
            }
        })
        .collect();
    Status {
        version: env!("CARGO_PKG_VERSION").into(),
        protocol: PROTOCOL_VERSION,
        pid: unsafe { GetCurrentProcessId() },
        uptime_s: svc.started.elapsed().as_secs(),
        working_set: mem.WorkingSetSize as u64,
        private_bytes: mem.PrivateUsage as u64,
        caller: client.sid.clone(),
        stores,
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn rescan_targets_name_drives_only_with_an_ascii_letter() {
        assert_eq!(drive_target("c:").as_deref(), Some("C:"));
        assert_eq!(drive_target(r"d:\").as_deref(), Some("D:"));
        assert_eq!(drive_target("ä:"), None, "a multibyte first character is not sliced");
        assert_eq!(drive_target("1:"), None);
        assert_eq!(drive_target(r"H:\x"), None);
        assert_eq!(drive_target("é"), None);
    }

    #[test]
    fn folder_paths_are_checked_by_component() {
        for ok in [r"H:\", "H:", r"H:\Releases\v1..2", r"h:\a\b\", r"\\server\share", r"\\server\share\dir\", r"\\100.74.127.101\flint-ssd\"] {
            assert!(folder_path(ok).is_ok(), "{ok} is a legal folder root");
        }
        for bad in ["1:", "::", r"\\", r"\\\\", r"\\server", r"\\server\", r"\\server\\share", r"\\?\C:\x", r"\\.\pipe\x", r"H:\a\..\b", r"H:\a\.\b", r"H:\a\\b", "H:/x", "relative", r" H:\x", "H:x", ""] {
            assert!(folder_path(bad).is_err(), "{bad:?} must be refused");
        }
    }

    #[test]
    fn folder_roots_must_not_overlap_what_is_indexed() {
        let roots = vec![("C:".to_string(), true), (r"\\server\share\docs".to_string(), false), ("M:".to_string(), false)];
        let volumes = vec!["C:".to_string(), "D:".to_string()];
        assert!(overlap(r"C:\Users", &roots, &volumes).is_err(), "inside an indexed NTFS volume");
        assert!(overlap(r"D:\Projects", &roots, &volumes).is_err(), "on an NTFS volume the service indexes");
        assert!(overlap(r"\\server\share\docs\2024", &roots, &volumes).is_err(), "inside a folder root");
        assert!(overlap(r"\\SERVER\share", &roots, &volumes).is_err(), "containing a folder root");
        assert!(overlap(r"M:\x", &roots, &volumes).is_err());
        assert!(overlap(r"\\server\share\documents", &roots, &volumes).is_ok(), "a sibling whose name only starts the same");
        assert!(overlap(r"H:\", &roots, &volumes).is_ok());
    }

    #[test]
    fn oversized_responses_become_an_error_the_client_can_read() {
        let big = Response { ok: true, hits: Some(vec![Default::default(); 50]), elapsed_us: 7, ..Default::default() };
        let full = encode(&big, MAX_FRAME);
        assert_eq!(serde_json::from_slice::<Response>(&full).unwrap().hits.unwrap().len(), 50);
        let limited = encode(&big, 64);
        let r: Response = serde_json::from_slice(&limited).unwrap();
        assert!(!r.ok && r.error.unwrap().contains("frame limit"));
        assert_eq!(r.elapsed_us, 7);
    }

    #[test]
    fn idle_connections_are_found_and_working_ones_left_alone() {
        let idle = Idle::default();
        let w = idle.register().expect("thread handle");
        assert_eq!(idle.reap(Duration::ZERO), 0, "a working connection is not cancelled");
        *w.since.lock().unwrap_or_else(PoisonError::into_inner) = Some(Instant::now());
        assert_eq!(idle.reap(Duration::from_secs(60)), 0, "not idle long enough");
        // Nothing is pending on this thread, so the cancellation is a no-op here.
        assert_eq!(idle.reap(Duration::ZERO), 1);
        drop(w);
        assert_eq!(idle.reap(Duration::ZERO), 0, "ended connections are forgotten");
    }
}
