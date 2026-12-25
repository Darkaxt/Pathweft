//! AMB-14, AMB-20, AMB-21: every light has a thread of its own. It opens the light, tries again while it is silent or gone,
//! shows the newest colours, keeps it awake and lets go of it at the end. A light that hangs holds up nobody.
//! AMB-28: for a light that does not follow the screen it shows an effect of the light itself, and nothing else.
use crate::devices::{
    effect::{Choice, Effect},
    plan::Plan,
    Light, Rgb, KEEPALIVE,
};
use std::{
    io,
    sync::{Arc, Condvar, Mutex, MutexGuard, PoisonError},
    thread::JoinHandle,
    time::{Duration, Instant},
};

/// `None`: not there, or silent for now. An error of kind `Unsupported`: there, but no light for this driver.
pub type Opener = Box<dyn FnMut() -> io::Result<Option<Box<dyn Light>>> + Send>;

#[derive(Clone)]
pub struct Times {
    /// A silent light is asked again after these; the last one is repeated.
    pub again: Vec<Duration>,
    pub keepalive: Duration,
    /// How often a light may speak between pictures.
    pub listen: Duration,
}

impl Default for Times {
    fn default() -> Self {
        Self { again: [5, 15, 30, 60, 120, 300].map(Duration::from_secs).to_vec(), keepalive: KEEPALIVE, listen: Duration::from_millis(50) }
    }
}

#[derive(Clone, Debug, Default, PartialEq, Eq)]
pub struct State {
    pub online: bool,
    pub leds: usize,
    /// Why it is not online, when there is more to say than that it is absent.
    pub fault: Option<String>,
}

#[derive(Default)]
struct Wish {
    colours: Option<Arc<[Rgb]>>,
    /// Counts reasons to look again at once: a device came or went, the PC woke up.
    look: u64,
    /// The driven light has to be taken over again: the PC woke up.
    renew: bool,
    stop: bool,
    state: State,
    /// Kept while the light is away.
    plan: Option<Arc<Plan>>,
    own: Own,
}

/// What a light can show by itself and what of it is wanted.
#[derive(Clone, Default)]
pub struct Own {
    /// `None`: the light was not there yet.
    pub effects: Option<Arc<Vec<Effect>>>,
    /// Still to be shown; kept while the light has to be held for it.
    pub play: Option<Choice>,
    pub busy: bool,
    /// Why the last one is not shown.
    pub fault: Option<String>,
}

struct Shared {
    wish: Mutex<Wish>,
    changed: Condvar,
}

impl Shared {
    fn lock(&self) -> MutexGuard<'_, Wish> {
        self.wish.lock().unwrap_or_else(PoisonError::into_inner)
    }

    /// Until something changed or the time is over.
    fn wait(&self, until: Instant, ready: impl Fn(&Wish) -> bool) -> MutexGuard<'_, Wish> {
        let mut wish = self.lock();
        loop {
            let left = until.saturating_duration_since(Instant::now());
            if ready(&wish) || left.is_zero() {
                return wish;
            }
            wish = self.changed.wait_timeout(wish, left).unwrap_or_else(PoisonError::into_inner).0;
        }
    }
}

pub struct Runner {
    shared: Arc<Shared>,
    thread: Option<JoinHandle<()>>,
}

impl Runner {
    pub fn start(name: &str, opener: Opener, times: Times) -> io::Result<Self> {
        let shared = Arc::new(Shared { wish: Mutex::default(), changed: Condvar::new() });
        let theirs = shared.clone();
        let thread = std::thread::Builder::new().name(name.to_owned()).spawn(move || drive(&theirs, opener, &times, serve))?;
        Ok(Self { shared, thread: Some(thread) })
    }

    /// Opens the light without taking it over. It is taken over only for an effect that needs it.
    pub fn own(name: &str, opener: Opener, times: Times, held: Option<Choice>) -> io::Result<Self> {
        let shared = Arc::new(Shared { wish: Mutex::default(), changed: Condvar::new() });
        shared.lock().own = Own { busy: held.is_some(), play: held, ..Own::default() };
        let theirs = shared.clone();
        let thread = std::thread::Builder::new().name(name.to_owned()).spawn(move || drive(&theirs, opener, &times, serve_own))?;
        Ok(Self { shared, thread: Some(thread) })
    }

    pub fn play(&self, choice: Choice) {
        self.tell(|w| (w.own.play, w.own.busy, w.own.fault) = (Some(choice), true, None));
    }

    pub fn own_effects(&self) -> Own {
        self.shared.lock().own.clone()
    }

    fn tell(&self, change: impl FnOnce(&mut Wish)) {
        change(&mut self.shared.lock());
        self.shared.changed.notify_all();
    }

    /// Never waits for the light. Of several pictures it has not shown yet only the newest counts.
    pub fn show(&self, colours: Arc<[Rgb]>) {
        self.tell(|w| w.colours = Some(colours));
    }

    /// A device came or went: an absent light is looked for at once.
    pub fn look(&self) {
        self.tell(|w| w.look += 1);
    }

    /// The PC woke up: the light is taken over again, or looked for.
    pub fn renew(&self) {
        self.tell(|w| {
            w.look += 1;
            w.renew = true;
        });
    }

    pub fn state(&self) -> State {
        self.shared.lock().state.clone()
    }

    /// How the light describes itself; `None` until it was there once.
    pub fn plan(&self) -> Option<Arc<Plan>> {
        self.shared.lock().plan.clone()
    }

    /// Whether the light has been let go of.
    pub fn has_ended(&self) -> bool {
        self.thread.as_ref().is_none_or(JoinHandle::is_finished)
    }

    /// Asks the light to be let go of; `finish` waits for it. So all lights let go at the same time.
    pub fn stop(&self) {
        self.tell(|w| w.stop = true);
    }

    /// False: the light still hangs after `patience`. Its thread is then left behind and ends with the program.
    pub fn finish(mut self, patience: Duration) -> bool {
        self.stop();
        let Some(thread) = self.thread.take() else { return true };
        let end = Instant::now() + patience;
        while !thread.is_finished() {
            if Instant::now() >= end {
                return false;
            }
            std::thread::sleep(Duration::from_millis(5));
        }
        thread.join().is_ok()
    }
}

impl Drop for Runner {
    fn drop(&mut self) {
        self.stop();
    }
}

type Serve = fn(&Shared, &mut dyn Light, &Times, u64) -> io::Result<()>;

fn drive(shared: &Shared, mut opener: Opener, times: &Times, serve: Serve) {
    let mut tries = 0;
    loop {
        let look = {
            let mut wish = shared.lock();
            wish.renew = false;
            wish.look
        };
        let mut fault = None;
        // a light that is not for this driver stays so until a device comes or goes
        let mut wait = times.again.get(tries.min(times.again.len().saturating_sub(1))).copied();
        match opener() {
            Ok(Some(mut light)) => match serve(shared, light.as_mut(), times, look) {
                Ok(()) => return,
                Err(e) => {
                    fault = Some(e.to_string());
                    tries = 0;
                    wait = times.again.first().copied();
                }
            },
            Ok(None) => tries += 1,
            Err(e) => {
                if e.kind() == io::ErrorKind::Unsupported {
                    wait = None;
                }
                fault = Some(e.to_string());
                tries += 1;
            }
        }
        shared.lock().state = State { fault, ..State::default() };
        let until = Instant::now() + wait.unwrap_or(Duration::from_secs(365 * 86400));
        let wish = shared.wait(until, |w| w.stop || w.look != look);
        if wish.stop {
            return;
        }
        if wish.look != look {
            tries = 0;
        }
    }
}

/// `Ok`: asked to stop, and the light has been let go of.
/// `seen`: the count of reasons to look that the opener already knew.
fn serve(shared: &Shared, light: &mut dyn Light, times: &Times, mut seen: u64) -> io::Result<()> {
    light.start()?;
    {
        let (state, plan) = (State { online: true, leds: light.led_count(), fault: None }, Arc::new(light.plan()));
        let mut wish = shared.lock();
        (wish.state, wish.plan) = (state, Some(plan));
    }
    let mut shown: Option<Arc<[Rgb]>> = None;
    let mut last = Instant::now();
    loop {
        let (colours, look, renew, stop) = {
            let until = Instant::now() + times.listen;
            let mut wish = shared.wait(until, |w| w.stop || w.renew || w.look != seen || w.colours.is_some() && w.colours != shown);
            (wish.colours.clone(), wish.look, std::mem::take(&mut wish.renew), wish.stop)
        };
        if stop {
            // the light may be gone already; there is nothing more to do for it then
            let _ = light.release();
            return Ok(());
        }
        if look != seen {
            seen = look;
            light.devices_changed()?;
        }
        if renew {
            light.start()?;
            shown = None;
        }
        // colours made for another number of lights belong to a map that is about to be replaced
        let colours = colours.filter(|c| c.len() == light.led_count());
        let due = last.elapsed() >= times.keepalive;
        match colours {
            Some(c) if shown.as_ref() != Some(&c) => {
                if due && light.keep_alive_always() {
                    light.keep_alive(&c)?;
                    last = Instant::now();
                } else {
                    light.show(&c)?;
                    if !light.keep_alive_always() {
                        last = Instant::now();
                    }
                }
                shown = Some(c);
            }
            Some(c) if due => {
                light.keep_alive(&c)?;
                last = Instant::now();
            }
            _ => light.listen()?,
        }
    }
}

/// As `serve`, for the light's own effects.
fn serve_own(shared: &Shared, light: &mut dyn Light, times: &Times, mut seen: u64) -> io::Result<()> {
    let effects = Arc::new(light.effects()?);
    {
        let mut wish = shared.lock();
        wish.state = State { online: true, leds: light.led_count(), fault: None };
        wish.plan = Some(Arc::new(light.plan()));
        wish.own.effects = Some(effects.clone());
    }
    let mut shown: Option<Choice> = None;
    loop {
        let (play, look, renew, stop) = {
            let until = Instant::now() + times.listen;
            let mut wish = shared.wait(until, |w| w.stop || w.renew || w.look != seen || w.own.busy);
            (wish.own.play.clone().filter(|p| wish.own.busy || shown.as_ref() != Some(p)), wish.look, std::mem::take(&mut wish.renew), wish.stop)
        };
        if stop {
            if light.holds() {
                let _ = light.release();
            }
            return Ok(());
        }
        if look != seen {
            seen = look;
            light.devices_changed()?;
        }
        if renew && light.holds() {
            light.start()?;
            shown = None;
            continue;
        }
        let Some(choice) = play else {
            if light.holds() {
                light.listen()?;
            }
            continue;
        };
        let fitted = choice.clone().fitted(&effects);
        let possible = fitted.is_ok();
        let done = fitted.and_then(|c| light.play(&c));
        let mut wish = shared.lock();
        // another one may have been chosen meanwhile
        if wish.own.play.as_ref() == Some(&choice) {
            wish.own.busy = false;
            wish.own.fault = done.as_ref().err().map(io::Error::to_string);
            // what the light keeps by itself is sent once and never again: some store it in their memory
            if !light.holds() || !possible {
                wish.own.play = None;
            }
        }
        drop(wish);
        shown = Some(choice);
        if possible {
            done?;
        }
    }
}

#[cfg(test)]
#[path = "runner_tests.rs"]
mod tests;
