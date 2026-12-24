//! Service core (workers, volume discovery, pipe) and the SCM entry points.

use crate::config::{self, Config, FolderRoot};
use crate::log::{info, warning};
use crate::state::{Kind, Options, Service, Slot};
use crate::{archives, content, kinds, ntfs, pipe, scan, security};
use pathweft_index::ffi::*;
use std::ffi::c_void;
use std::sync::atomic::{AtomicPtr, Ordering};
use std::sync::{Arc, Mutex, PoisonError};
use std::time::{Duration, Instant};

pub const SERVICE_NAME: &str = "PathweftIndex";
const DISCOVERY: Duration = Duration::from_secs(30);
/// B18.1: how long shutdown waits for the workers before saving without the
/// ones still running (within the stop wait hint given to the SCM).
const JOIN_TIMEOUT: Duration = Duration::from_secs(10);
const STOP_WAIT_HINT_MS: u32 = 20_000;
/// How long start-up may take before RUNNING: it opens the content index,
/// which may first migrate an older database. `install` waits as long.
pub const START_WAIT_HINT_MS: u32 = 300_000;
const KINDS: &str = "kinds";

/// Starts a worker thread the service joins at shutdown.
fn spawn(svc: &Service, name: String, slot: Option<usize>, f: impl FnOnce() + Send + 'static) {
    if !svc.start_worker(name.clone(), slot, f) {
        info!("{name} not started: the service is stopping");
    }
}

pub fn spawn_ntfs(svc: Arc<Service>, slot: Arc<Slot>) {
    let (name, id, s) = (format!("ntfs {}", slot.name), slot.id, svc.clone());
    spawn(&s, name, Some(id), move || ntfs::run(svc, slot));
}

pub fn spawn_folder(svc: Arc<Service>, slot: Arc<Slot>, root: FolderRoot) {
    let (name, id, s) = (format!("scan {}", slot.name), slot.id, svc.clone());
    spawn(&s, name, Some(id), move || scan::run(svc, slot, root));
}

/// The NTFS volumes the service indexes (or will, once discovered).
pub fn ntfs_letters(svc: &Service) -> Vec<String> {
    match &svc.opts.volumes {
        Some(v) => v.clone(),
        None => {
            let cfg = svc.config.lock().unwrap_or_else(PoisonError::into_inner).clone();
            ntfs::local_ntfs_letters().into_iter().filter(|l| cfg.wants_ntfs(l)).collect()
        }
    }
}

/// Adds slots for NTFS volumes that appeared since the last pass.
fn discover(svc: &Arc<Service>) {
    for letter in ntfs_letters(svc) {
        if svc.find(&letter).is_some() {
            continue;
        }
        if let Some(slot) = svc.add_slot(letter.clone(), Kind::Ntfs) {
            info!("{letter}: indexing");
            spawn_ntfs(svc.clone(), slot);
        }
    }
}

/// Starts everything and serves the pipe until `stop` is set.
pub fn run(opts: Options) -> Result<Arc<Service>, String> {
    let config = Config::load(&opts.config_path)?;
    if !security::enable_privilege("SeBackupPrivilege") {
        warning!("SeBackupPrivilege is not available; some folders' permissions cannot be read");
    }
    let store = match &opts.content_dir {
        Some(dir) => content::open_dir(dir, opts.protect_content).map(Some),
        None => Ok(None),
    };
    if let Err(e) = &store {
        warning!("content index unavailable: {e}");
    }
    let archives = opts.archive_dir.as_ref().map(|dir| archives::open_dir(dir, opts.protect_content));
    let mut svc = Service::new(opts, config, store);
    match archives {
        Some(Ok(a)) => svc.archives = Some(a),
        Some(Err(e)) => {
            warning!("archive index unavailable: {e}");
            svc.archives_error = Some(e);
        }
        None => {}
    }
    let svc = Arc::new(svc);
    if svc.opts.folders {
        let folders = svc.config.lock().unwrap_or_else(PoisonError::into_inner).folders.clone();
        for root in folders {
            if let Some(slot) = svc.add_slot(scan::root_name(&root.path), Kind::Folder(root.clone())) {
                spawn_folder(svc.clone(), slot, root);
            }
        }
    }
    discover(&svc);
    {
        let s = svc.clone();
        spawn(&svc, "discovery".into(), None, move || {
            let mut next = Instant::now() + DISCOVERY;
            while !s.stopping() {
                if Instant::now() < next {
                    // short steps, so that shutdown does not wait for a pass
                    std::thread::sleep(Duration::from_millis(250));
                    continue;
                }
                discover(&s);
                next = Instant::now() + DISCOVERY;
            }
        });
    }
    if svc.opts.kinds_worker {
        let s = svc.clone();
        spawn(&svc, KINDS.into(), None, move || kinds::run(s));
    }
    if svc.content.is_some() {
        let s = svc.clone();
        spawn(&svc, "content".into(), None, move || content::run(s));
    }
    if svc.archives.is_some() {
        let s = svc.clone();
        spawn(&svc, "archives".into(), None, move || archives::run(s));
    }
    {
        let s = svc.clone();
        spawn(&svc, "pipe".into(), None, move || {
            if let Err(e) = pipe::serve(s) {
                warning!("pipe server stopped: {e}");
            }
        });
    }
    Ok(svc)
}

/// Asks every slot's worker to stop.
fn stop_slots(svc: &Service) {
    for s in svc.all() {
        s.stop.store(true, Ordering::Relaxed);
        s.poke();
    }
}

/// B18.1: signals stop, waits up to `JOIN_TIMEOUT` for the workers, then
/// saves once. A worker still running then keeps its files: its slot's
/// folder index (or the content kinds, for the kinds worker) is not saved
/// over it, so a save never races the worker's own save of the same file.
pub fn shutdown(svc: &Service) {
    svc.begin_shutdown();
    stop_slots(svc);
    svc.content_poke();
    pipe::wake(&svc.opts.pipe);
    let deadline = Instant::now() + JOIN_TIMEOUT;
    let mut woke = Instant::now();
    loop {
        let running = svc.running_workers();
        if running.is_empty() || Instant::now() >= deadline {
            break;
        }
        // slots added while stopping (a folder added over the pipe) stop too
        stop_slots(svc);
        if running.iter().any(|n| n == "pipe") && woke.elapsed() >= Duration::from_secs(1) {
            pipe::wake(&svc.opts.pipe);
            woke = Instant::now();
        }
        std::thread::sleep(Duration::from_millis(50));
    }
    let mut busy_slots = Vec::new();
    let mut kinds_busy = false;
    for w in svc.take_workers() {
        if w.handle.is_finished() {
            let _ = w.handle.join();
        } else {
            warning!("{} did not stop within {} s", w.name, JOIN_TIMEOUT.as_secs());
            busy_slots.extend(w.slot);
            kinds_busy |= w.name == KINDS;
        }
    }
    // IDX-20: the next start answers for folder roots from these at once.
    for s in svc.all() {
        if let Kind::Folder(root) = &s.kind {
            if !busy_slots.contains(&s.id) {
                scan::save(svc, &s, root);
            }
        }
    }
    if !kinds_busy {
        kinds::save_all(svc);
    }
}

pub fn service_options() -> Options {
    Options {
        pipe: pathweft_index::protocol::PIPE_NAME.into(),
        config_path: config::default_path(),
        volumes: None,
        folders: true,
        persist_config: true,
        content_dir: Some(config::data_dir().join("content")),
        archive_dir: Some(config::data_dir().join("archives")),
        protect_content: true,
        folder_cache: Some(config::data_dir().join("folders")),
        kinds_cache: Some(config::data_dir().join("kinds")),
        kinds_worker: true,
    }
}

// ---------------------------------------------------------------- SCM

static STATUS_HANDLE: AtomicPtr<c_void> = AtomicPtr::new(std::ptr::null_mut());
static STOP: Mutex<Option<std::sync::mpsc::Sender<()>>> = Mutex::new(None);

fn report(state: u32, exit: u32, wait_hint: u32) {
    let status = SERVICE_STATUS {
        dwServiceType: SERVICE_WIN32_OWN_PROCESS,
        dwCurrentState: state,
        dwControlsAccepted: if state == SERVICE_RUNNING { SERVICE_ACCEPT_STOP | SERVICE_ACCEPT_SHUTDOWN } else { 0 },
        dwWin32ExitCode: exit,
        dwServiceSpecificExitCode: 0,
        dwCheckPoint: 0,
        dwWaitHint: wait_hint,
    };
    let h = STATUS_HANDLE.load(Ordering::Relaxed);
    if !h.is_null() {
        unsafe {
            SetServiceStatus(h, &status);
        }
    }
}

unsafe extern "system" fn handler(control: u32, _event: u32, _data: *mut c_void, _context: *mut c_void) -> u32 {
    match control {
        SERVICE_CONTROL_STOP | SERVICE_CONTROL_SHUTDOWN => {
            report(SERVICE_STOP_PENDING, 0, STOP_WAIT_HINT_MS);
            if let Some(tx) = STOP.lock().unwrap_or_else(PoisonError::into_inner).as_ref() {
                let _ = tx.send(());
            }
            0
        }
        SERVICE_CONTROL_INTERROGATE => 0,
        _ => 120, // ERROR_CALL_NOT_IMPLEMENTED
    }
}

unsafe extern "system" fn service_main(_argc: u32, _argv: *mut *mut u16) {
    let name = wide(SERVICE_NAME);
    let h = RegisterServiceCtrlHandlerExW(name.as_ptr(), handler, std::ptr::null_mut());
    if h.is_null() {
        return;
    }
    STATUS_HANDLE.store(h, Ordering::Relaxed);
    // Start-up opens the content index, which may migrate an older database
    // first (schema 2 folds every path): allow for a large one. RUNNING is
    // reported as soon as start-up is done.
    report(SERVICE_START_PENDING, 0, START_WAIT_HINT_MS);
    let (tx, rx) = std::sync::mpsc::channel();
    *STOP.lock().unwrap_or_else(PoisonError::into_inner) = Some(tx);
    match run(service_options()) {
        Ok(svc) => {
            report(SERVICE_RUNNING, 0, 0);
            info!("service running");
            let _ = rx.recv();
            info!("service stopping");
            shutdown(&svc);
            report(SERVICE_STOPPED, 0, 0);
        }
        Err(e) => {
            warning!("service failed to start: {e}");
            report(SERVICE_STOPPED, 1064, 0); // ERROR_EXCEPTION_IN_SERVICE
        }
    }
}

/// Runs under the service control manager.
pub fn dispatch() -> Result<(), String> {
    // B18.5: created with its descriptor when missing, as `install` does.
    if let Err(e) = crate::install::ensure_data_dir() {
        eprintln!("data folder: {e}");
    }
    crate::log::init(Some(config::data_dir().join("service.log")), false);
    let mut name = wide(SERVICE_NAME);
    let table = [SERVICE_TABLE_ENTRYW { lpServiceName: name.as_mut_ptr(), lpServiceProc: Some(service_main) }, SERVICE_TABLE_ENTRYW { lpServiceName: std::ptr::null_mut(), lpServiceProc: None }];
    if unsafe { StartServiceCtrlDispatcherW(table.as_ptr()) } == 0 {
        return Err(format!("StartServiceCtrlDispatcher failed: error {} (run `console` to start in a terminal)", last_error()));
    }
    Ok(())
}
