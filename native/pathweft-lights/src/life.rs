//! AMB-10: start and end of the engine. One copy at a time; it ends when Pathweft or Windows asks for it, and then everything is
//! as it was without it. What a crash has left behind is put right at the next start.
use crate::{
    awake::{Awake, Power},
    capture::Camera,
    clock::{self, Zone},
    config::Settings,
    control::{self, network, House, RIVAL},
    engine::{self, Engine},
    events::Signals,
    eyes::Eyes,
    gamma::{Displays, Gamma},
    import,
    inherit::{self, Others},
    lights::Family,
    log::Log,
    outside::Outside,
    pipe::{Handler, Pipe},
    rest::Gate,
    screen::{Now, Screen},
    store::Store,
};
use serde_json::{json, Value};
use std::{
    any::Any,
    fs::{self, File},
    io,
    os::windows::fs::OpenOptionsExt,
    path::Path,
    ptr::null,
    sync::{
        atomic::{AtomicUsize, Ordering::SeqCst},
        Arc,
    },
    time::{Duration, Instant},
};
use windows_sys::Win32::{
    Foundation::{CloseHandle, GetLastError, ERROR_ALREADY_EXISTS, ERROR_SHARING_VIOLATION, HANDLE, WAIT_TIMEOUT},
    System::Threading::{CreateEventW, CreateMutexW, SetEvent, WaitForSingleObject, INFINITE},
};

/// How often to look whether the one that has the lights still runs.
const LOOK: Duration = Duration::from_secs(1);

/// Names in the user's session that Pathweft's helper knows too (`Ambient/AmbientEngine.cs`).
pub struct Names {
    /// Held by the copy that runs.
    single: String,
    /// Asks it to end.
    end: String,
    /// Set by it when the shortcut for the page was pressed.
    page: String,
    /// Set by it while it needs the laptop's keyboard and Pathweft's helper has not said that it is free.
    keyboard: String,
    /// There from before it touches anything until everything is let go of.
    active: String,
}

impl Names {
    /// `tag`: for copies of tests; empty for the real one.
    pub fn of(tag: &str) -> Self {
        let name = |what: &str| format!(r"Local\Pathweft-Lights-{what}{tag}");
        Self { single: name("Single"), end: name("End"), page: name("Page"), keyboard: name("Keyboard"), active: name("Active") }
    }
}

/// The parts that touch the PC.
pub struct World {
    pub eyes: Box<dyn Eyes>,
    pub camera: Box<dyn Camera>,
    pub displays: Box<dyn Displays>,
    pub power: Box<dyn Power>,
    pub zone: Box<dyn Zone>,
    pub outside: Box<dyn Outside>,
    pub lights: Vec<Family>,
    /// For the lights on it.
    pub network: Arc<dyn network::Network>,
    /// Programs whose settings count at the first start.
    pub others: Others,
    /// What listens to Windows, until the end.
    pub listening: Vec<Box<dyn Any>>,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Ended {
    Orderly,
    /// Another copy runs already.
    Second,
    /// It was started with the rights of an administrator, which it never uses.
    Elevated,
}

struct Handle(HANDLE);

// SAFETY: a handle is a number that every thread may use
unsafe impl Send for Handle {}
// SAFETY: as above
unsafe impl Sync for Handle {}

impl Handle {
    /// Lets one thread that waits for this event go on.
    fn set(&self) {
        // SAFETY: the event is open as long as this
        unsafe { SetEvent(self.0) };
    }

    /// Whether it was set before the time was over.
    fn is_set_within(&self, time: Duration) -> bool {
        // SAFETY: the event is open as long as this
        unsafe { WaitForSingleObject(self.0, time.as_millis() as u32) != WAIT_TIMEOUT }
    }
}

impl Drop for Handle {
    fn drop(&mut self) {
        // SAFETY: closed once
        unsafe { CloseHandle(self.0) };
    }
}

fn wide(text: &str) -> Vec<u16> {
    text.encode_utf16().chain([0]).collect()
}

fn made(handle: HANDLE) -> io::Result<Handle> {
    if handle.is_null() { Err(io::Error::last_os_error()) } else { Ok(Handle(handle)) }
}

/// `None`: another copy has it.
fn single(name: &str) -> io::Result<Option<Handle>> {
    // SAFETY: the name ends with a zero; the last error is asked for at once
    let (handle, known) = unsafe { (CreateMutexW(null(), 0, wide(name).as_ptr()), GetLastError() == ERROR_ALREADY_EXISTS) };
    let handle = made(handle)?;
    Ok((!known).then_some(handle))
}

fn signal(name: &str) -> io::Result<Handle> {
    // SAFETY: the name ends with a zero
    made(unsafe { CreateEventW(null(), 0, 0, wide(name).as_ptr()) })
}

/// The lights and the screen belong to one engine of the user, also when he is signed in twice. `None`: another session has them.
fn take(folder: &Path) -> io::Result<Option<File>> {
    fs::create_dir_all(folder)?;
    // Pathweft opens it for a moment to see whether it is taken; that is no other engine
    for _ in 0..3 {
        match File::options().write(true).create(true).truncate(false).share_mode(0).open(folder.join("lights.lock")) {
            Err(e) if e.raw_os_error() == Some(ERROR_SHARING_VIOLATION as i32) => std::thread::sleep(Duration::from_millis(20)),
            other => return other.map(Some),
        }
    }
    Ok(None)
}

/// The thread this is called on becomes the lights' own. `make` is called on it, once this is known to be the only copy.
/// AMB-32: while `rival` says that the other light program runs, nothing is made or touched, and no page is answered; so also while
/// another session of the user has the lights.
pub fn run(
    folder: &Path,
    names: &Names,
    elevated: bool,
    mut rival: impl FnMut() -> bool,
    mut make: impl FnMut(&Arc<Signals>, &Arc<Log>) -> io::Result<World>,
) -> io::Result<Ended> {
    if elevated {
        return Ok(Ended::Elevated);
    }
    let Some(_single) = single(&names.single)? else { return Ok(Ended::Second) };
    let (end, page, keyboard) = (signal(&names.end)?, Arc::new(signal(&names.page)?), Arc::new(signal(&names.keyboard)?));
    let log = Arc::new(Log::new(folder.join("logs").join("lights.jsonl")));
    log.write("engine_start", json!({"version": env!("CARGO_PKG_VERSION")}));
    let done = loop {
        let _lock = match wait(folder, &end, &mut rival, &log) {
            Ok(Some(lock)) => lock,
            other => break other.map(drop),
        };
        let _active = match signal(&names.active) {
            Ok(active) => active,
            Err(e) => break Err(e),
        };
        match go(folder, (&end, &page, &keyboard), &Arc::new(Signals::default()), &log, &mut make) {
            Ok(true) => log.write("engine_gives_way", json!({})),
            other => break other.map(drop),
        }
    };
    log.write("engine_end", json!({"error": done.as_ref().err().map(|e| e.to_string())}));
    done.map(|()| Ended::Orderly)
}

/// Until the lights are free; they are ours as long as the file is open. `None`: this one is to end.
fn wait(folder: &Path, end: &Handle, rival: &mut impl FnMut() -> bool, log: &Log) -> io::Result<Option<File>> {
    let mut told = "";
    loop {
        let by = if rival() {
            RIVAL
        } else if let Some(lock) = take(folder)? {
            return Ok(Some(lock));
        } else {
            "another session"
        };
        if by != told {
            log.write("engine_waits", json!({"for": by}));
            told = by;
        }
        if end.is_set_within(LOOK) {
            return Ok(None);
        }
    }
}

/// Does `what` as the only copy; `None`: one runs, here or in another session of the user.
pub fn alone<T>(folder: &Path, names: &Names, what: impl FnOnce() -> T) -> io::Result<Option<T>> {
    let Some(_single) = single(&names.single)? else { return Ok(None) };
    Ok(take(folder)?.map(|_lock| what()))
}

/// Tells the listening thread that everything is over, also after an error: Windows may be waiting for it.
struct Over<'a>(&'a Signals);

impl Drop for Over<'_> {
    fn drop(&mut self) {
        self.0.has_ended();
    }
}

/// True: it has given way to the other light program.
fn go(
    folder: &Path,
    (end, page, keyboard): (&Handle, &Arc<Handle>, &Arc<Handle>),
    signals: &Arc<Signals>,
    log: &Arc<Log>,
    make: &mut impl FnMut(&Arc<Signals>, &Arc<Log>) -> io::Result<World>,
) -> io::Result<bool> {
    let World { eyes, camera, displays, power, zone, outside, mut lights, network, others, listening: _listening } = make(signals, log)?;
    let _over = Over(signals); // dropped before `_listening`
    let mut gamma = Gamma::new(displays, folder.join("displays.json"));
    let mut store = import::settle(folder).and_then(|()| Store::open(folder.join("lights.json"))).inspect_err(|_| gamma.put_back())?;
    inherit::take(&others, &mut store, log);
    let now = Now { ms: clock::now(), at: Instant::now() };
    let screen = Screen::new(&store, gamma, zone, now)?;
    let awake = Awake::new(&store, power)?;
    let error = network::add_saved(&mut lights, store.get("lights"), folder, network.as_ref());

    let parts = engine::Parts { signals: signals.clone(), eyes, camera, gate: Gate::open(folder.join("rest.json")), log: log.clone() };
    let mut engine = Engine::new(parts, Settings::default(), Vec::new(), now.at);
    let (page, keyboard) = (page.clone(), keyboard.clone());
    let (show, claim) = (Box::new(move || page.set()), Box::new(move || keyboard.set()));
    let parts = control::Parts { signals: signals.clone(), log: log.clone(), store, screen, awake, outside, families: lights, network, folder: folder.to_owned(), error, show, claim };
    let (mut house, desk) = House::new(parts, &mut engine)?;
    let tester = AtomicUsize::new(0); // who began the last test
    let handler: Handler = Arc::new(move |client, mut request| {
        if request.is_null() {
            // this client has gone
            if tester.load(SeqCst) != client {
                return Ok(Value::Null);
            }
            request = json!({"command": "client_gone"});
        }
        if matches!(request["command"].as_str(), Some("identify" | "identify_all" | "calibrate" | "preview_standby")) {
            tester.store(client, SeqCst);
        }
        if request.is_object() {
            request["client"] = json!(client);
        }
        desk.ask(request)
    });
    let pipe = Pipe::open(folder, handler)?;

    let (told, asked) = (end.0 as usize, signals.clone());
    let waiting = std::thread::Builder::new().name("end".into()).spawn(move || {
        // SAFETY: the event is closed after this thread has ended
        unsafe { WaitForSingleObject(told as HANDLE, INFINITE) };
        asked.ask_to_end();
    })?;
    engine.run(|engine| house.step(engine));
    drop(pipe);
    house.end(&mut engine);
    end.set();
    let _ = waiting.join();
    Ok(house.gives_way())
}

#[cfg(test)]
#[path = "life_tests.rs"]
mod tests;
