//! AMB-15: when the lights are dark, and when they may come back.
//! That the automatic screensaver is gone does not say that somebody is there. Only new input does, and that has to hold across
//! a restart. Only the time of the last input is kept, never what it was.
use serde_json::{json, Value};
use std::{fs, io, path::PathBuf};

/// What keeps the lights dark, in the order it is told.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Reason {
    Locked,
    Suspended,
    DisplayOff,
    Screensaver,
    SecureDesktop,
    NoDisplay,
    AwaitingInput,
}

impl Reason {
    pub fn name(self) -> &'static str {
        match self {
            Self::Locked => "session-locked",
            Self::Suspended => "power-suspended",
            Self::DisplayOff => "display-asleep",
            Self::Screensaver => "automatic-screensaver",
            Self::SecureDesktop => "secure-desktop",
            Self::NoDisplay => "monitor-disconnected",
            Self::AwaitingInput => "awaiting-user-input",
        }
    }
}

/// Holds the lights dark from the automatic screensaver until there was input.
#[derive(Debug, Default)]
pub struct Gate {
    path: Option<PathBuf>,
    held: bool,
    saver: bool,
    /// The time of the last input when the screensaver came. Times only ever are the same or not: they start again from zero.
    entry: Option<u32>,
    last: Option<u32>,
    error: Option<String>,
}

impl Gate {
    /// A state that cannot be read counts as held.
    pub fn open(path: PathBuf) -> Self {
        let mut gate = Self::default();
        match read(&path) {
            Ok((held, entry)) => (gate.held, gate.entry) = (held, entry),
            Err(e) => (gate.held, gate.error) = (true, Some(e.to_string())),
        }
        gate.path = Some(path);
        gate
    }

    pub fn held(&self) -> bool {
        self.held
    }

    pub fn error(&self) -> Option<&str> {
        self.error.as_deref()
    }

    pub fn status(&self) -> Value {
        json!({
            "held": self.held,
            "awaiting_input": self.held && !self.saver,
            "input_query_ok": self.last.is_some(),
            "entry_input_tick": self.entry,
            "last_input_tick": self.last,
            "error": self.error.as_deref().unwrap_or(""),
        })
    }

    pub fn is_new(&self, input: Option<u32>) -> bool {
        input != self.last
    }

    /// `usable`: the ordinary desktop is there, unlocked and on a lit display. True: the lights have just been let back.
    pub fn see(&mut self, saver: bool, usable: bool, input: Option<u32>) -> bool {
        self.saver = saver;
        self.last = input;
        let next = match (self.held, self.entry, input) {
            (false, ..) if saver => (true, input),
            // the first time that can be read is where new input is counted from
            (true, None, Some(_)) => (true, input),
            (true, Some(entry), Some(now)) if !saver && usable && now != entry => (false, None),
            _ => return false,
        };
        match self.save(next) {
            Ok(()) => self.error = None,
            Err(e) => {
                self.error = Some(e.to_string());
                if !next.0 {
                    return false; // it would be dark again after a restart; tried again at the next look
                }
            }
        }
        (self.held, self.entry) = next;
        !next.0
    }

    fn save(&self, (held, entry): (bool, Option<u32>)) -> io::Result<()> {
        match &self.path {
            Some(path) => crate::replace(path, json!({"held": held, "entry_input_tick": entry}).to_string().as_bytes()),
            None => Ok(()),
        }
    }
}

fn read(path: &std::path::Path) -> io::Result<(bool, Option<u32>)> {
    let data = match fs::read(path) {
        Err(e) if e.kind() == io::ErrorKind::NotFound => return Ok((false, None)),
        other => other?,
    };
    let broken = || crate::config::refused("the state of the screensaver cannot be read");
    let state: Value = serde_json::from_slice(&data).map_err(|_| broken())?;
    let held = state["held"].as_bool().ok_or_else(broken)?;
    let entry = match state.get("entry_input_tick") {
        Some(Value::Null) => None,
        Some(v) => Some(v.as_u64().and_then(|n| u32::try_from(n).ok()).ok_or_else(broken)?),
        None => return Err(broken()),
    };
    Ok((held, entry))
}

#[cfg(test)]
mod tests {
    use super::*;

    struct Folder(PathBuf);
    impl Folder {
        fn new(name: &str) -> Self {
            let path = std::env::temp_dir().join(format!("pathweft-lights-{name}-{}", std::process::id()));
            fs::create_dir_all(&path).unwrap();
            Self(path)
        }
    }
    impl Drop for Folder {
        fn drop(&mut self) {
            let _ = fs::remove_dir_all(&self.0);
        }
    }

    #[test]
    fn only_new_input_on_the_usable_desktop_ends_it() {
        let folder = Folder::new("rest");
        let path = folder.0.join("rest.json");
        let mut gate = Gate::open(path.clone());
        assert!(!gate.held());
        assert!(!gate.see(false, true, Some(5)) && !gate.held() && !path.exists());
        gate.see(true, true, Some(10));
        assert!(gate.held());
        assert!(!gate.see(false, true, Some(10)) && gate.held());
        // restarted in between
        let mut gate = Gate::open(path.clone());
        assert!(gate.held() && gate.error().is_none());
        assert!(!gate.see(false, false, Some(11)) && gate.held());
        assert!(!gate.see(true, true, Some(12)) && gate.held());
        assert!(gate.see(false, true, Some(12)) && !gate.held());
        assert!(!Gate::open(path).held());
    }

    #[test]
    fn a_time_that_cannot_be_asked_is_not_input() {
        let mut gate = Gate::default();
        gate.see(true, true, None);
        assert!(!gate.see(false, true, None) && gate.held());
        assert!(!gate.see(false, true, Some(7)) && gate.held());
        assert!(!gate.see(false, true, Some(7)) && gate.held());
        // the count starts again from zero after 49 days
        assert!(gate.see(false, true, Some(1)) && !gate.held());
    }

    #[test]
    fn an_unreadable_state_stays_dark_until_input() {
        let folder = Folder::new("rest-broken");
        let path = folder.0.join("rest.json");
        for broken in ["", "{}", r#"{"held":true}"#, r#"{"held":true,"entry_input_tick":-1}"#] {
            fs::write(&path, broken).unwrap();
            let mut gate = Gate::open(path.clone());
            assert!(gate.held() && gate.error().is_some(), "{broken}");
            assert!(!gate.see(false, true, Some(3)));
            assert!(gate.see(false, true, Some(4)) && gate.error().is_none());
        }
    }

    #[test]
    fn a_state_that_cannot_be_stored_never_lights_up() {
        let folder = Folder::new("rest-refused");
        // a folder is in the file's place
        let path = folder.0.join("rest.json");
        fs::create_dir_all(path.join("x")).unwrap();
        let mut gate = Gate { path: Some(path.clone()), ..Gate::default() };
        gate.see(true, true, Some(1));
        assert!(gate.held() && gate.error().is_some());
        assert!(!gate.see(false, true, Some(2)) && gate.held());
        fs::remove_dir_all(&path).unwrap();
        assert!(gate.see(false, true, Some(2)) && !gate.held() && gate.error().is_none());
    }
}
