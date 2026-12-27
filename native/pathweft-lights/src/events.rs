//! AMB-12, AMB-15: Windows tells when to look again: windows moved, the PC was locked, the display went dark, the PC sleeps.
//! AMB-17: also the program in front, the clock, the shortcuts and the end of the session.
//! A thread with an invisible window listens. It only notes; the lights' own thread acts.
use crate::{log::Log, shortcuts::Shortcut};
use serde_json::json;
use std::{
    cell::RefCell,
    io,
    ptr::null,
    ptr::null_mut,
    sync::{
        atomic::{AtomicBool, AtomicIsize, Ordering::SeqCst},
        mpsc::{channel, Sender},
        Arc, Condvar, Mutex, MutexGuard, PoisonError,
    },
    thread::JoinHandle,
    time::Duration,
};
use windows_sys::{
    core::{w, GUID},
    Win32::{
        Foundation::{HWND, LPARAM, LRESULT, WPARAM},
        System::{
            LibraryLoader::GetModuleHandleW,
            Power::{RegisterPowerSettingNotification, UnregisterPowerSettingNotification, HPOWERNOTIFY, POWERBROADCAST_SETTING},
            RemoteDesktop::{
                WTSFreeMemory, WTSQuerySessionInformationW, WTSRegisterSessionNotification, WTSSessionInfoEx, WTSUnRegisterSessionNotification,
                NOTIFY_FOR_THIS_SESSION, WTSINFOEXW, WTS_CURRENT_SERVER_HANDLE, WTS_CURRENT_SESSION, WTS_SESSIONSTATE_LOCK,
            },
        },
        UI::{
            Accessibility::{SetWinEventHook, UnhookWinEvent, HWINEVENTHOOK},
            Input::KeyboardAndMouse::{RegisterHotKey, UnregisterHotKey, MOD_NOREPEAT},
            WindowsAndMessaging::*,
        },
    },
};

/// GUID_SESSION_DISPLAY_STATUS: the display of this session is off (0), on (1) or dimmed (2).
const DISPLAY: GUID = GUID::from_u128(0x2b84c20e_ad23_4ddf_93db_05ffbd7efca5);

/// Shortcuts are numbered from here.
const KEYS: i32 = 0x4c00;
/// To our own window: other shortcuts are wanted.
const TAKE_KEYS: u32 = WM_APP;
/// Windows ends a program that is not done with the end of the session after 5 s.
const LAST_WORDS: Duration = Duration::from_secs(4);

/// What was noted. Each is set by the listening thread and taken by the lights' thread.
#[derive(Default)]
pub struct Signals {
    pub locked: AtomicBool,
    pub display_off: AtomicBool,
    pub suspended: AtomicBool,
    /// Windows may have changed.
    dirty: AtomicBool,
    /// The present capture may show the wrong place, or nothing any more.
    invalid: AtomicBool,
    /// Another wallpaper was chosen.
    wallpaper: AtomicBool,
    /// The PC has slept.
    resumed: AtomicBool,
    /// Another program may be in front, or its window has changed.
    front: AtomicBool,
    /// Windows may have reset the displays' colours.
    colours: AtomicBool,
    displays: AtomicBool,
    /// The clock, the time zone or another setting of Windows was changed.
    clock: AtomicBool,
    /// A device came or went.
    devices: AtomicBool,
    pressed: Mutex<Vec<usize>>,
    keys: Mutex<Vec<(usize, Shortcut)>>,
    /// The shortcuts another program has, once they were asked for.
    refused: Mutex<Option<Vec<usize>>>,
    window: AtomicIsize,
    ending: AtomicBool,
    ended: (Mutex<bool>, Condvar),
    rung: Mutex<bool>,
    bell: Condvar,
}

impl Signals {
    pub fn look_again(&self) {
        self.dirty.store(true, SeqCst);
    }
    pub fn start_again(&self) {
        self.invalid.store(true, SeqCst);
        self.look_again();
    }
    pub(crate) fn take_dirty(&self) -> bool {
        self.dirty.swap(false, SeqCst)
    }
    pub(crate) fn take_invalid(&self) -> bool {
        self.invalid.swap(false, SeqCst)
    }
    pub(crate) fn take_wallpaper(&self) -> bool {
        self.wallpaper.swap(false, SeqCst)
    }
    pub(crate) fn take_resumed(&self) -> bool {
        self.resumed.swap(false, SeqCst)
    }

    pub(crate) fn take_front(&self) -> bool {
        self.front.swap(false, SeqCst)
    }
    pub(crate) fn take_colours(&self) -> bool {
        self.colours.swap(false, SeqCst)
    }
    pub(crate) fn take_displays(&self) -> bool {
        self.displays.swap(false, SeqCst)
    }
    pub(crate) fn take_clock(&self) -> bool {
        self.clock.swap(false, SeqCst)
    }
    pub(crate) fn take_devices(&self) -> bool {
        self.devices.swap(false, SeqCst)
    }
    pub(crate) fn take_pressed(&self) -> Vec<usize> {
        std::mem::take(&mut lock(&self.pressed))
    }
    #[cfg(test)]
    pub(crate) fn note_pressed_for_test(&self, which: usize) {
        lock(&self.pressed).push(which);
    }
    pub(crate) fn take_refused(&self) -> Option<Vec<usize>> {
        lock(&self.refused).take()
    }

    pub fn devices_changed(&self) {
        self.devices.store(true, SeqCst);
        self.ring();
    }

    /// Instead of those before. Which are refused is told later.
    pub(crate) fn want_shortcuts(&self, keys: Vec<(usize, Shortcut)>) {
        *lock(&self.keys) = keys;
        let window = self.window.load(SeqCst);
        if window != 0 {
            // SAFETY: a message without pointers; a window that is gone does not get it
            unsafe { PostMessageW(window as HWND, TAKE_KEYS, 0, 0) };
        }
    }

    pub fn ask_to_end(&self) {
        self.ending.store(true, SeqCst);
        self.ring();
    }
    pub fn is_ending(&self) -> bool {
        self.ending.load(SeqCst)
    }
    /// Everything has been given back.
    pub fn has_ended(&self) {
        *lock(&self.ended.0) = true;
        self.ended.1.notify_all();
    }
    fn wait_for_end(&self, most: Duration) {
        let _ended = self.ended.1.wait_timeout_while(lock(&self.ended.0), most, |ended| !*ended);
    }

    /// Ends a `wait` of the lights' thread.
    pub fn ring(&self) {
        *lock(&self.rung) = true;
        self.bell.notify_all();
    }

    /// True: somebody rang.
    pub fn wait(&self, most: Duration) -> bool {
        let rung = lock(&self.rung);
        let (mut rung, _) = self.bell.wait_timeout_while(rung, most, |rung| !*rung).unwrap_or_else(PoisonError::into_inner);
        std::mem::take(&mut *rung)
    }

    /// A message of the invisible window. `display`: the new state of the display, if that is what it tells.
    fn note(&self, message: u32, what: u32, display: Option<u32>) {
        match message {
            WM_WTSSESSION_CHANGE | WM_POWERBROADCAST => self.colours.store(true, SeqCst),
            WM_DISPLAYCHANGE => self.displays.store(true, SeqCst),
            WM_SETTINGCHANGE | WM_TIMECHANGE => {
                self.clock.store(true, SeqCst);
                self.front.store(true, SeqCst);
            }
            _ => {}
        }
        match (message, what) {
            (WM_WTSSESSION_CHANGE, WTS_SESSION_LOCK) => self.locked.store(true, SeqCst),
            (WM_WTSSESSION_CHANGE, WTS_SESSION_UNLOCK) => {
                self.locked.store(false, SeqCst);
                self.start_again();
            }
            (WM_WTSSESSION_CHANGE, WTS_CONSOLE_CONNECT | WTS_REMOTE_CONNECT) | (WM_DISPLAYCHANGE, _) => self.start_again(),
            (WM_POWERBROADCAST, PBT_APMSUSPEND) => self.suspended.store(true, SeqCst),
            (WM_POWERBROADCAST, PBT_APMRESUMEAUTOMATIC) => {
                self.suspended.store(false, SeqCst);
                self.resumed.store(true, SeqCst);
                self.start_again();
            }
            (WM_POWERBROADCAST, PBT_APMRESUMESUSPEND | PBT_APMPOWERSTATUSCHANGE) => {
                self.suspended.store(false, SeqCst);
                self.look_again();
            }
            (WM_POWERBROADCAST, PBT_POWERSETTINGCHANGE) => match display {
                Some(state) => {
                    self.display_off.store(state == 0, SeqCst);
                    if state != 0 {
                        self.start_again();
                    }
                }
                None => return,
            },
            (WM_SETTINGCHANGE, SPI_SETDESKWALLPAPER) => {
                self.wallpaper.store(true, SeqCst);
                self.look_again();
            }
            _ => return,
        }
        self.ring();
    }

    /// `in_front`: it is about the window in front.
    fn event(&self, event: u32, in_front: bool) {
        let another = matches!(event, EVENT_SYSTEM_FOREGROUND | EVENT_SYSTEM_DESKTOPSWITCH);
        if another || in_front {
            self.front.store(true, SeqCst);
        }
        if another {
            self.colours.store(true, SeqCst);
        }
        if event == EVENT_SYSTEM_DESKTOPSWITCH {
            self.start_again();
            self.ring();
        } else {
            // windows move many times a second; the next look at them is soon enough
            self.look_again();
        }
    }
}

fn lock<T>(of: &Mutex<T>) -> MutexGuard<'_, T> {
    of.lock().unwrap_or_else(PoisonError::into_inner)
}

thread_local! {
    /// Windows calls back without telling for whom, but always on the thread that asked.
    static HERE: RefCell<Option<(Arc<Signals>, Arc<Log>)>> = const { RefCell::new(None) };
}

fn here(then: impl FnOnce(&Signals, &Log)) {
    HERE.with_borrow(|h| {
        if let Some((signals, log)) = h {
            then(signals, log);
        }
    });
}

unsafe extern "system" fn message(window: HWND, message: u32, w: WPARAM, l: LPARAM) -> LRESULT {
    match message {
        WM_CLOSE => {
            // SAFETY: the window belongs to this thread
            unsafe { DestroyWindow(window) };
            return 0;
        }
        WM_DESTROY => {
            // SAFETY: ends the loop of this thread
            unsafe { PostQuitMessage(0) };
            return 0;
        }
        TAKE_KEYS => here(|signals, _| take_keys(window, signals)),
        WM_HOTKEY => here(|signals, _| {
            if let Some(which) = usize::try_from(w).ok().and_then(|id| id.checked_sub(KEYS as usize)) {
                lock(&signals.pressed).push(which);
                signals.ring();
            }
        }),
        WM_ENDSESSION if w != 0 => here(|signals, _| {
            signals.ask_to_end();
            signals.wait_for_end(LAST_WORDS);
        }),
        WM_WTSSESSION_CHANGE | WM_POWERBROADCAST | WM_DISPLAYCHANGE | WM_SETTINGCHANGE | WM_TIMECHANGE => here(|signals, log| {
            let what = w as u32;
            let mut display = None;
            if message == WM_POWERBROADCAST && what == PBT_POWERSETTINGCHANGE && l != 0 {
                // SAFETY: with this message Windows passes such a structure; the display's state is one number behind it
                unsafe {
                    let setting = l as *const POWERBROADCAST_SETTING;
                    if same(&(*setting).PowerSetting, &DISPLAY) && (*setting).DataLength == 4 {
                        display = Some((&raw const (*setting).Data).cast::<u32>().read_unaligned());
                    }
                }
            }
            signals.note(message, what, display);
            if !matches!(message, WM_SETTINGCHANGE | WM_TIMECHANGE) {
                log.write("windows_event", json!({"message": message, "what": what, "display": display}));
            }
        }),
        _ => {}
    }
    // SAFETY: passed on as it came
    unsafe { DefWindowProcW(window, message, w, l) }
}

/// Gives back the shortcuts there were and takes the wanted ones.
fn take_keys(window: HWND, signals: &Signals) {
    let wanted = lock(&signals.keys).clone();
    // SAFETY: the window belongs to this thread, which is the one that has to ask
    let refused = unsafe {
        for which in 0..crate::shortcuts::NAMES.len() {
            UnregisterHotKey(window, KEYS + which as i32);
        }
        wanted.iter().filter(|(which, s)| RegisterHotKey(window, KEYS + *which as i32, s.held | MOD_NOREPEAT, s.key) == 0).map(|(which, _)| *which).collect()
    };
    *lock(&signals.refused) = Some(refused);
    signals.ring();
}

fn same(a: &GUID, b: &GUID) -> bool {
    (a.data1, a.data2, a.data3, a.data4) == (b.data1, b.data2, b.data3, b.data4)
}

unsafe extern "system" fn event(_: HWINEVENTHOOK, event: u32, window: HWND, object: i32, _: i32, _: u32, _: u32) {
    if event == EVENT_SYSTEM_DESKTOPSWITCH || object == OBJID_WINDOW {
        // SAFETY: plain query
        let in_front = event == EVENT_OBJECT_LOCATIONCHANGE && unsafe { GetForegroundWindow() } == window;
        here(|signals, log| {
            if event == EVENT_SYSTEM_DESKTOPSWITCH {
                log.write("desktop_switch", json!({}));
            }
            signals.event(event, in_front);
        });
    }
}

/// The listening thread. It ends when this is dropped.
pub struct Events {
    window: isize,
    thread: Option<JoinHandle<()>>,
}

impl Events {
    pub fn start(signals: Arc<Signals>, log: Arc<Log>) -> io::Result<Self> {
        let (ready, started) = channel();
        let thread = std::thread::Builder::new().name("windows events".into()).spawn(move || listen(signals, log, &ready))?;
        let window = started.recv().map_err(|_| io::Error::other("the listening thread has ended"))??;
        Ok(Self { window, thread: Some(thread) })
    }
}

impl Drop for Events {
    fn drop(&mut self) {
        // SAFETY: the window's own thread closes it
        unsafe { PostMessageW(self.window as HWND, WM_CLOSE, 0, 0) };
        if let Some(thread) = self.thread.take() {
            let _ = thread.join();
        }
    }
}

/// Everything that has to be given back on the same thread.
#[derive(Default)]
struct Asked {
    hooks: Vec<HWINEVENTHOOK>,
    session: Option<HWND>,
    power: Option<HPOWERNOTIFY>,
}

impl Drop for Asked {
    fn drop(&mut self) {
        // SAFETY: each was given by Windows on this thread and is given back once
        unsafe {
            for hook in &self.hooks {
                UnhookWinEvent(*hook);
            }
            if let Some(window) = self.session {
                WTSUnRegisterSessionNotification(window);
            }
            if let Some(power) = self.power {
                UnregisterPowerSettingNotification(power);
            }
        }
    }
}

fn listen(signals: Arc<Signals>, log: Arc<Log>, ready: &Sender<io::Result<isize>>) {
    signals.start_again();
    signals.front.store(true, SeqCst);
    HERE.set(Some((signals.clone(), log)));
    let asked = match ask() {
        Ok((window, asked)) => {
            // a change after this comes as a message; the state before has to be asked for
            signals.locked.store(is_locked(), SeqCst);
            signals.window.store(window as isize, SeqCst);
            take_keys(window, &signals);
            if ready.send(Ok(window as isize)).is_err() {
                return;
            }
            asked
        }
        Err(e) => {
            let _ = ready.send(Err(e));
            return;
        }
    };
    // SAFETY: the usual loop
    unsafe {
        let mut next = MSG::default();
        while GetMessageW(&mut next, null_mut(), 0, 0) > 0 {
            DispatchMessageW(&next);
        }
    }
    signals.window.store(0, SeqCst);
    drop(asked);
}

fn ask() -> io::Result<(HWND, Asked)> {
    let mut asked = Asked::default();
    // SAFETY: the names are texts of the program; all calls are for this thread's own window
    unsafe {
        let class = w!("PathweftLightsEvents");
        let program = GetModuleHandleW(null());
        // a second registration fails and does no harm
        RegisterClassW(&WNDCLASSW { lpfnWndProc: Some(message), hInstance: program, lpszClassName: class, ..WNDCLASSW::default() });
        let window = CreateWindowExW(0, class, w!(""), 0, 0, 0, 0, 0, null_mut(), null_mut(), program, null());
        if window.is_null() {
            return Err(io::Error::last_os_error());
        }
        for (from, to) in [
            (EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_MINIMIZEEND),
            (EVENT_OBJECT_CREATE, EVENT_OBJECT_LOCATIONCHANGE),
            (EVENT_SYSTEM_DESKTOPSWITCH, EVENT_SYSTEM_DESKTOPSWITCH),
        ] {
            let hook = SetWinEventHook(from, to, null_mut(), Some(event), 0, 0, WINEVENT_OUTOFCONTEXT);
            if hook.is_null() {
                return Err(io::Error::other("window events are not to be had"));
            }
            asked.hooks.push(hook);
        }
        if WTSRegisterSessionNotification(window, NOTIFY_FOR_THIS_SESSION) == 0 {
            return Err(io::Error::last_os_error());
        }
        asked.session = Some(window);
        let power = RegisterPowerSettingNotification(window, &DISPLAY, DEVICE_NOTIFY_WINDOW_HANDLE);
        if power == 0 {
            return Err(io::Error::last_os_error());
        }
        asked.power = Some(power);
        Ok((window, asked))
    }
}

/// Whether the session is locked already, so that a start behind the lock screen shows no colours.
fn is_locked() -> bool {
    let (mut data, mut size) = (null_mut(), 0);
    // SAFETY: the answer is read only when it is long enough, and given back
    unsafe {
        if WTSQuerySessionInformationW(WTS_CURRENT_SERVER_HANDLE, WTS_CURRENT_SESSION, WTSSessionInfoEx, &mut data, &mut size) == 0 {
            return false;
        }
        let mut locked = false;
        if size as usize >= size_of::<WTSINFOEXW>() {
            let info = data.cast::<WTSINFOEXW>().read_unaligned();
            locked = info.Level == 1 && info.Data.WTSInfoExLevel1.SessionFlags as u32 == WTS_SESSIONSTATE_LOCK;
        }
        WTSFreeMemory(data.cast());
        locked
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::time::Instant;

    fn state(s: &Signals) -> [bool; 3] {
        [&s.locked, &s.suspended, &s.display_off].map(|b| b.load(SeqCst))
    }

    #[test]
    fn locking_sleeping_and_a_dark_display_are_noted() {
        let s = Signals::default();
        s.note(WM_WTSSESSION_CHANGE, WTS_SESSION_LOCK, None);
        assert_eq!((state(&s), s.take_dirty()), ([true, false, false], false));
        s.note(WM_WTSSESSION_CHANGE, WTS_SESSION_UNLOCK, None);
        assert_eq!((state(&s), s.take_dirty(), s.take_invalid()), ([false; 3], true, true));
        s.note(WM_POWERBROADCAST, PBT_APMSUSPEND, None);
        assert_eq!((state(&s), s.take_resumed()), ([false, true, false], false));
        s.note(WM_POWERBROADCAST, PBT_APMRESUMEAUTOMATIC, None);
        assert_eq!((state(&s), s.take_resumed(), s.take_invalid()), ([false; 3], true, true));
        s.note(WM_POWERBROADCAST, PBT_POWERSETTINGCHANGE, Some(0));
        assert_eq!(state(&s), [false, false, true]);
        // dimmed is not dark
        s.note(WM_POWERBROADCAST, PBT_POWERSETTINGCHANGE, Some(2));
        assert_eq!((state(&s), s.take_invalid()), ([false; 3], true));
    }

    #[test]
    fn other_displays_wallpapers_and_windows_are_noted() {
        let s = Signals::default();
        s.note(WM_DISPLAYCHANGE, 32, None);
        assert!(s.take_dirty() && s.take_invalid());
        s.note(WM_SETTINGCHANGE, SPI_SETDESKWALLPAPER, None);
        assert!(s.take_dirty() && s.take_wallpaper() && !s.take_invalid());
        s.note(WM_SETTINGCHANGE, 0, None);
        s.note(WM_POWERBROADCAST, PBT_POWERSETTINGCHANGE, None);
        assert!(!s.take_dirty());
        s.event(EVENT_OBJECT_LOCATIONCHANGE, false);
        assert!(s.take_dirty() && !s.take_invalid());
        s.event(EVENT_SYSTEM_DESKTOPSWITCH, false);
        assert!(s.take_dirty() && s.take_invalid());
    }

    #[test]
    fn the_warm_screen_is_told_what_matters_to_it() {
        let s = Signals::default();
        let told = |s: &Signals| [s.take_front(), s.take_colours(), s.take_displays(), s.take_clock()];
        s.event(EVENT_OBJECT_LOCATIONCHANGE, false);
        assert_eq!(told(&s), [false; 4]);
        s.event(EVENT_OBJECT_LOCATIONCHANGE, true);
        assert_eq!(told(&s), [true, false, false, false]);
        s.event(EVENT_SYSTEM_FOREGROUND, false);
        assert_eq!(told(&s), [true, true, false, false]);
        s.note(WM_POWERBROADCAST, PBT_APMRESUMEAUTOMATIC, None);
        assert_eq!(told(&s), [false, true, false, false]);
        s.note(WM_DISPLAYCHANGE, 32, None);
        assert_eq!(told(&s), [false, false, true, false]);
        s.note(WM_TIMECHANGE, 0, None);
        assert_eq!(told(&s), [true, false, false, true]);
    }

    /// The end of the session waits until everything is given back, but not for ever.
    #[test]
    fn the_end_waits_for_the_lights() {
        let s = Arc::new(Signals::default());
        s.ask_to_end();
        assert!(s.is_ending() && s.wait(Duration::ZERO));
        let began = Instant::now();
        s.wait_for_end(Duration::from_millis(30));
        assert!(began.elapsed() >= Duration::from_millis(25));
        let theirs = s.clone();
        let other = std::thread::spawn(move || theirs.has_ended());
        s.wait_for_end(Duration::from_secs(20));
        other.join().unwrap();
        assert!(began.elapsed() < Duration::from_secs(10));
    }

    #[test]
    fn only_what_matters_at_once_ends_the_waiting() {
        let s = Signals::default();
        let waited = |s: &Signals, ms| {
            let began = Instant::now();
            s.wait(Duration::from_millis(ms));
            began.elapsed()
        };
        s.event(EVENT_OBJECT_LOCATIONCHANGE, false);
        assert!(waited(&s, 30) >= Duration::from_millis(25));
        s.note(WM_WTSSESSION_CHANGE, WTS_SESSION_LOCK, None);
        assert!(waited(&s, 5000) < Duration::from_secs(2));
        assert!(waited(&s, 30) >= Duration::from_millis(25), "rung once");
    }
}
