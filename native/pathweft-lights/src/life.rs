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
    io,
    path::Path,
    ptr::null,
    sync::Arc,
    time::{Duration, Instant},
};
use windows_sys::Win32::{
    Foundation::{CloseHandle, GetLastError, ERROR_ALREADY_EXISTS, HANDLE, WAIT_TIMEOUT},
    System::Threading::{CreateEventW, CreateMutexW, SetEvent, WaitForSingleObject, INFINITE},
};

/// How often to look whether the other light program still runs.
const LOOK: Duration = Duration::from_secs(1);

/// Names in the user's session that Pathweft's helper knows too (`Ambient/AmbientEngine.cs`).
pub struct Names {
    /// Held by the copy that runs.
    single: String,
    /// Asks it to end.
    end: String,
    /// Set by it when the shortcut for the page was pressed.
    page: String,
}

impl Names {
    /// `tag`: for copies of tests; empty for the real one.
    pub fn of(tag: &str) -> Self {
        let name = |what: &str| format!(r"Local\Pathweft-Lights-{what}{tag}");
        Self { single: name("Single"), end: name("End"), page: name("Page") }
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
    /// What listens to Windows, until the end.
    pub listening: Vec<Box<dyn Any>>,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Ended {
    Orderly,
    /// Another copy runs already.
    Second,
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

/// The thread this is called on becomes the lights' own. `make` is called on it, once this is known to be the only copy.
/// AMB-32: while `rival` says that the other light program runs, nothing is made or touched, and no page is answered.
pub fn run(
    folder: &Path,
    names: &Names,
    mut rival: impl FnMut() -> bool,
    mut make: impl FnMut(&Arc<Signals>, &Arc<Log>) -> io::Result<World>,
) -> io::Result<Ended> {
    let Some(_single) = single(&names.single)? else { return Ok(Ended::Second) };
    let (end, page) = (signal(&names.end)?, Arc::new(signal(&names.page)?));
    let log = Arc::new(Log::new(folder.join("logs").join("lights.jsonl")));
    log.write("engine_start", json!({"version": env!("CARGO_PKG_VERSION")}));
    let done = loop {
        if rival() {
            log.write("engine_waits", json!({"for": RIVAL}));
            if waits(&end, &mut rival) {
                break Ok(());
            }
        }
        match go(folder, (&end, &page), &Arc::new(Signals::default()), &log, &mut make) {
            Ok(true) => log.write("engine_gives_way", json!({})),
            other => break other.map(drop),
        }
    };
    log.write("engine_end", json!({"error": done.as_ref().err().map(|e| e.to_string())}));
    done.map(|()| Ended::Orderly)
}

/// Until the other program has ended. True: this one is to end.
fn waits(end: &Handle, rival: &mut impl FnMut() -> bool) -> bool {
    while rival() {
        if end.is_set_within(LOOK) {
            return true;
        }
    }
    false
}

/// Does `what` as the only copy; `None`: one runs.
pub fn alone<T>(names: &Names, what: impl FnOnce() -> T) -> io::Result<Option<T>> {
    let single = single(&names.single)?;
    Ok(single.map(|_single| what()))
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
    (end, page): (&Handle, &Arc<Handle>),
    signals: &Arc<Signals>,
    log: &Arc<Log>,
    make: &mut impl FnMut(&Arc<Signals>, &Arc<Log>) -> io::Result<World>,
) -> io::Result<bool> {
    let World { eyes, camera, displays, power, zone, outside, mut lights, network, listening: _listening } = make(signals, log)?;
    let _over = Over(signals); // dropped before `_listening`
    let mut gamma = Gamma::new(displays, folder.join("displays.json"));
    let store = Store::open(folder.join("lights.json")).inspect_err(|_| gamma.put_back())?;
    let now = Now { ms: clock::now(), at: Instant::now() };
    let screen = Screen::new(&store, gamma, zone, now)?;
    let awake = Awake::new(&store, power)?;
    let error = network::add_saved(&mut lights, store.get("lights"), folder, network.as_ref());

    let parts = engine::Parts { signals: signals.clone(), eyes, camera, gate: Gate::open(folder.join("rest.json")), log: log.clone() };
    let mut engine = Engine::new(parts, Settings::default(), Vec::new(), now.at);
    let page = page.clone();
    let show = Box::new(move || page.set());
    let parts = control::Parts { signals: signals.clone(), log: log.clone(), store, screen, awake, outside, families: lights, network, folder: folder.to_owned(), error, show };
    let (mut house, desk) = House::new(parts, &mut engine)?;
    let handler: Handler = Arc::new(move |_, request| if request.is_null() { Ok(Value::Null) } else { desk.ask(request) });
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
