//! AMB-18: keeps the PC awake, and the screen on when that is wanted. After OfficeAwake.h of Darkaxt/OpenRGB-Ambient at 2fb7f47,
//! whose modes come from Awake of https://github.com/microsoft/PowerToys.
use crate::{config::refused, store::Store};
use serde_json::{json, Value};
use std::io;
use windows_sys::Win32::{
    Foundation::{CloseHandle, HANDLE, INVALID_HANDLE_VALUE},
    System::{
        Power::{PowerClearRequest, PowerCreateRequest, PowerRequestDisplayRequired, PowerRequestSystemRequired, PowerSetRequest},
        Threading::{POWER_REQUEST_CONTEXT_SIMPLE_STRING, REASON_CONTEXT, REASON_CONTEXT_0},
    },
};

const PART: &str = "awake";
const MODES: [&str; 5] = ["automatic", "off", "interval", "expiration", "indefinite"];

/// What Windows is asked for.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct Need {
    pub system: bool,
    pub display: bool,
}

pub trait Power {
    /// Replaces what was asked for before.
    fn ask(&mut self, need: Need) -> io::Result<()>;
}

/// The power requests of this program, as `powercfg /requests` shows them.
pub struct Requests(HANDLE);

impl Default for Requests {
    fn default() -> Self {
        Self(INVALID_HANDLE_VALUE)
    }
}

impl Requests {
    fn clear(&mut self) {
        if self.0 != INVALID_HANDLE_VALUE {
            // SAFETY: our own request; clearing one that was not set does nothing
            unsafe {
                PowerClearRequest(self.0, PowerRequestDisplayRequired);
                PowerClearRequest(self.0, PowerRequestSystemRequired);
                CloseHandle(self.0);
            }
            self.0 = INVALID_HANDLE_VALUE;
        }
    }
}

impl Power for Requests {
    fn ask(&mut self, need: Need) -> io::Result<()> {
        self.clear();
        if !need.system {
            return Ok(());
        }
        let mut reason: Vec<u16> = "Pathweft keeps the PC awake\0".encode_utf16().collect();
        // version 0 is the only one
        let context = REASON_CONTEXT { Version: 0, Flags: POWER_REQUEST_CONTEXT_SIMPLE_STRING, Reason: REASON_CONTEXT_0 { SimpleReasonString: reason.as_mut_ptr() } };
        // SAFETY: Windows copies the reason
        let done = unsafe {
            self.0 = PowerCreateRequest(&context);
            self.0 != INVALID_HANDLE_VALUE
                && PowerSetRequest(self.0, PowerRequestSystemRequired) != 0
                && (!need.display || PowerSetRequest(self.0, PowerRequestDisplayRequired) != 0)
        };
        if !done {
            let error = io::Error::last_os_error();
            self.clear();
            return Err(error);
        }
        Ok(())
    }
}

impl Drop for Requests {
    fn drop(&mut self) {
        self.clear();
    }
}

/// What goes on at the PC.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct Context {
    /// A program fills the main display, which is what `automatic` waits for.
    pub app: bool,
    /// Somebody may be there: not locked, asleep or in a screensaver.
    pub allowed: bool,
    pub display_on: bool,
}

pub struct Awake {
    power: Box<dyn Power>,
    state: Value,
    context: Context,
    asked: Need,
    active: bool,
    error: Option<String>,
    unsaved: Option<String>,
}

fn defaults() -> Value {
    json!({
        "mode": "automatic",
        "keep_screen_on": false,
        "until_ms": 0,
        "intervals": [
            {"label": "30 minutes", "seconds": 1800},
            {"label": "1 hour", "seconds": 3600},
            {"label": "2 hours", "seconds": 7200},
        ],
    })
}

/// A length of time as it is stored: whole seconds.
fn length(of: &Value) -> io::Result<i64> {
    of.as_i64().filter(|s| (1..=i64::from(u32::MAX)).contains(s)).ok_or_else(|| refused("that is no length of time to stay awake"))
}

fn check(state: &Value) -> io::Result<()> {
    let fine = state["mode"].as_str().is_some_and(|m| MODES.contains(&m)) && state["keep_screen_on"].is_boolean() && state["until_ms"].is_i64();
    let intervals = state["intervals"].as_array().filter(|all| !all.is_empty());
    let intervals = intervals.is_some_and(|all| all.iter().all(|i| i["label"].as_str().is_some_and(|l| !l.is_empty()) && length(&i["seconds"]).is_ok()));
    if fine && intervals { Ok(()) } else { Err(refused("the settings of keep awake are not readable")) }
}

/// AMB-31: what the present program has stored, in our form.
pub(crate) fn taken_over(of: &Value) -> io::Result<Value> {
    let mut state = defaults();
    for key in ["mode", "keep_screen_on", "until_ms", "intervals", "interval_seconds"] {
        if let Some(value) = of.get(key) {
            state[key] = value.clone();
        }
    }
    // these are what Awake of PowerToys had
    if of["imported_preferences"] == true {
        state["imported"] = json!(true);
    }
    check(&state)?;
    Ok(state)
}

impl Awake {
    pub fn new(store: &Store, power: Box<dyn Power>) -> io::Result<Self> {
        let mut state = defaults();
        if let Some(Value::Object(saved)) = store.get(PART) {
            for (key, value) in saved {
                state[key] = value.clone();
            }
        }
        check(&state)?;
        Ok(Self { power, state, context: Context::default(), asked: Need::default(), active: false, error: None, unsaved: None })
    }

    pub fn tick(&mut self, context: Context, now: i64, store: &mut Store) {
        self.context = context;
        if self.state["until_ms"].as_i64().unwrap_or(0) <= now && matches!(self.mode(), "interval" | "expiration") {
            let mut next = self.state.clone();
            (next["mode"], next["until_ms"]) = (json!("off"), json!(0));
            // it ends on time even when that cannot be stored: a time that is over does not begin again after a restart
            self.unsaved = store.set(PART, next.clone()).err().map(|e| e.to_string());
            self.state = next;
        }
        let mode = self.mode();
        let display = mode == "automatic" || self.state["keep_screen_on"] == true;
        let wanted = if mode == "automatic" { context.app } else { mode != "off" };
        let system = wanted && context.allowed && (!display || context.display_on);
        self.ask(Need { system, display: system && display });
    }

    fn mode(&self) -> &str {
        self.state["mode"].as_str().unwrap_or("off")
    }

    fn ask(&mut self, need: Need) {
        if need == self.asked {
            return;
        }
        self.asked = need;
        let done = self.power.ask(need);
        self.active = need.system && done.is_ok();
        self.error = done.err().map(|e| format!("Windows does not keep the PC awake: {e}"));
    }

    pub fn status(&self) -> Value {
        let mut all = self.state.clone();
        all["required"] = json!(self.asked.system);
        all["active"] = json!(self.active);
        all["system_required"] = json!(self.active);
        all["display_required"] = json!(self.active && self.asked.display);
        all["error"] = json!(self.unsaved.as_ref().or(self.error.as_ref()).map_or("", String::as_str));
        all
    }

    pub fn command(&mut self, request: &Value, now: i64, store: &mut Store) -> io::Result<Value> {
        let mut next = self.state.clone();
        match request["action"].as_str() {
            Some("mode") => {
                let mode = request["mode"].as_str().filter(|m| MODES.contains(m)).ok_or_else(|| refused("keep awake does not know this mode"))?;
                (next["mode"], next["until_ms"]) = (json!(mode), json!(0));
                match mode {
                    "interval" => {
                        let seconds = length(&request["seconds"])?;
                        (next["interval_seconds"], next["until_ms"]) = (json!(seconds), json!(now + seconds * 1000));
                    }
                    "expiration" => {
                        let until = request["until_ms"].as_i64().filter(|at| *at > now).ok_or_else(|| refused("choose a time that is still to come"))?;
                        next["until_ms"] = json!(until);
                    }
                    _ => {}
                }
            }
            Some("display") => next["keep_screen_on"] = json!(request["enabled"].as_bool().ok_or_else(|| refused("the screen is kept on or not"))?),
            // AMB-29
            Some("intervals") => next["intervals"] = request["intervals"].clone(),
            _ => return Err(refused("keep awake does not know this")),
        }
        check(&next)?;
        store.set(PART, next.clone())?;
        (self.state, self.unsaved) = (next, None);
        self.tick(self.context, now, store);
        Ok(self.status())
    }
}

#[cfg(test)]
pub(crate) mod tests {
    use super::*;
    use crate::store::Scratch;
    use std::{cell::RefCell, rc::Rc};

    #[derive(Clone, Default)]
    pub(crate) struct Fake(pub Rc<RefCell<(Vec<Need>, bool)>>);
    impl Power for Fake {
        fn ask(&mut self, need: Need) -> io::Result<()> {
            let mut all = self.0.borrow_mut();
            all.0.push(need);
            if all.1 { Err(io::Error::other("no")) } else { Ok(()) }
        }
    }

    const BOTH: Need = Need { system: true, display: true };
    const SYSTEM: Need = Need { system: true, display: false };
    const NOTHING: Need = Need { system: false, display: false };
    const THERE: Context = Context { app: false, allowed: true, display_on: true };
    const APP: Context = Context { app: true, ..THERE };

    fn bench(name: &str) -> (Scratch, Store, Fake, Awake) {
        let scratch = Scratch::new(name);
        let (store, fake) = (scratch.store(), Fake::default());
        let awake = Awake::new(&store, Box::new(fake.clone())).unwrap();
        (scratch, store, fake, awake)
    }

    #[test]
    fn automatic_follows_the_program_on_the_display() {
        let (_scratch, mut store, fake, mut awake) = bench("awake-automatic");
        for context in [THERE, APP, APP, Context { allowed: false, ..APP }, APP, Context { display_on: false, ..APP }, THERE] {
            awake.tick(context, 0, &mut store);
        }
        assert_eq!(fake.0.borrow().0, [BOTH, NOTHING, BOTH, NOTHING], "asked only when it changes");
    }

    #[test]
    fn a_time_ends_and_does_not_come_back() {
        let (scratch, mut store, fake, mut awake) = bench("awake-time");
        awake.tick(THERE, 1000, &mut store);
        let status = awake.command(&json!({"action": "mode", "mode": "interval", "seconds": 60}), 1000, &mut store).unwrap();
        assert_eq!(
            (&status["until_ms"], &status["active"], &status["system_required"], &status["display_required"]),
            (&json!(61000), &json!(true), &json!(true), &json!(false))
        );
        // without the screen, a dark display does not matter
        awake.tick(Context { display_on: false, ..THERE }, 60_999, &mut store);
        assert_eq!(fake.0.borrow().0, [SYSTEM]);
        awake.tick(THERE, 61_000, &mut store);
        assert_eq!(fake.0.borrow().0, [SYSTEM, NOTHING]);
        let again = Awake::new(&scratch.store(), Box::new(Fake::default())).unwrap();
        assert_eq!(again.status()["mode"], "off");
        assert!(awake.command(&json!({"action": "mode", "mode": "expiration", "until_ms": 61_000}), 61_000, &mut store).is_err());
        awake.command(&json!({"action": "mode", "mode": "expiration", "until_ms": 70_000}), 61_000, &mut store).unwrap();
        awake.command(&json!({"action": "display", "enabled": true}), 61_000, &mut store).unwrap();
        assert_eq!(fake.0.borrow().0.last(), Some(&BOTH));
    }

    #[test]
    fn a_time_ends_even_when_it_cannot_be_stored() {
        let (scratch, mut store, fake, mut awake) = bench("awake-unsaved");
        awake.tick(THERE, 0, &mut store);
        awake.command(&json!({"action": "mode", "mode": "interval", "seconds": 1}), 0, &mut store).unwrap();
        std::fs::write(scratch.0.join("lights.json"), b"{}").unwrap();
        awake.tick(THERE, 1000, &mut store);
        assert_eq!(fake.0.borrow().0, [SYSTEM, NOTHING]);
        assert_ne!(awake.status()["error"], "");
    }

    #[test]
    fn a_refusal_of_windows_is_told_and_nonsense_changes_nothing() {
        let (_scratch, mut store, fake, mut awake) = bench("awake-refused");
        fake.0.borrow_mut().1 = true;
        awake.tick(APP, 0, &mut store);
        assert!(awake.status()["active"] == false && awake.status()["required"] == true && awake.status()["error"] != "");
        let before = awake.status();
        for bad in [
            json!({"action": "mode", "mode": "never"}),
            json!({"action": "mode", "mode": "interval", "seconds": 0}),
            json!({"action": "mode", "mode": "interval"}),
            json!({"action": "display"}),
            json!({"action": "intervals", "intervals": []}),
            json!({"action": "intervals", "intervals": [{"label": "", "seconds": 5}]}),
            json!({}),
        ] {
            assert!(awake.command(&bad, 0, &mut store).is_err(), "{bad}");
        }
        assert_eq!(awake.status(), before);
        awake.command(&json!({"action": "intervals", "intervals": [{"label": "a film", "seconds": 9000}]}), 0, &mut store).unwrap();
        assert_eq!(awake.status()["intervals"][0]["label"], "a film");
    }
}
