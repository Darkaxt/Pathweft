//! Runs the detectors of `alerts.rs` for the kinds that are on, and writes
//! what they find as events (NET-80, NET-82). A kind that is off is not looked
//! at, and what was known for it is forgotten: turning it on again starts from
//! how things are then.

use crate::alerts::{self, Batch, Internet, State};
use crate::events::{self, Event, Severity};
use crate::log::warning;
use crate::modes::Modes;
use crate::options::Options;
use crate::protect::SystemRunner;
use crate::service::Service;
use crate::store::{self, Retention};
use crate::suspicious::List;
use crate::system::{self, Link, Log, Wifi};
use crate::timeutil::now_unix;
use rusqlite::Connection;
use serde_json::Value;
use std::collections::{BTreeMap, HashMap};
use std::sync::{Arc, Mutex};
use std::time::{Duration, Instant, SystemTime};

const LOOK_EVERY: Duration = Duration::from_secs(10);
/// A look later than this after the last one follows sleep or a pause: what changed meanwhile is no attack.
const STEADY_S: i64 = 30;
const ENTRIES_PER_LOOK: usize = 500;
const CLEAN_EVERY_S: i64 = 86_400;
const STATE: &str = "alerts_state";

/// What the writer, the watcher and the pipe share of these features.
pub struct Live {
    /// The history the configuration file asks for, under the owner's choices.
    pub base: Retention,
    pub modes: Arc<Modes>,
    pub suspicious: Mutex<Option<Arc<List>>>,
    pub log: Box<dyn Log>,
    /// Kinds that cannot be watched now, and why.
    pub problems: Mutex<BTreeMap<&'static str, String>>,
}

/// Words an event for the Windows event log; Pathweft words its own list.
fn describe(e: &Event) -> String {
    let d = |name: &str| match e.detail.get(name) {
        Some(Value::String(s)) => s.clone(),
        Some(Value::Array(a)) => a.iter().map(|v| v.as_str().map_or_else(|| v.to_string(), str::to_string)).collect::<Vec<_>>().join(", "),
        None | Some(Value::Null) => "unknown".into(),
        Some(v) => v.to_string(),
    };
    match (e.kind, d("what").as_str()) {
        ("app_new", _) => format!("{} used the network for the first time.\n{}", d("name"), d("path")),
        ("app_changed", "unsigned") => format!("{} is no longer signed. It was signed by {}.\n{}", d("name"), d("old_publisher"), d("path")),
        ("app_changed", "publisher") => format!("{} is now signed by {}, before by {}.\n{}", d("name"), d("new_publisher"), d("old_publisher"), d("path")),
        ("app_changed", "version") => format!("{} changed from version {} to {}.\n{}", d("name"), d("old_version"), d("new_version"), d("path")),
        ("app_changed", _) => format!("The program file of {} changed.\n{}", d("name"), d("path")),
        ("remote_desktop", what) => format!("Remote Desktop: {} {} from {}.", d("user"), if what == "left" { "disconnected" } else { "connected" }, d("address")),
        ("firewall", "rules") => format!("{} changed Windows Firewall rules: {} added, {} changed, {} removed.\n{}", d("by"), d("added"), d("changed"), d("removed"), d("rules")),
        ("firewall", "off") => format!("{} switched Windows Firewall off for: {}.", d("by"), d("profiles")),
        ("firewall", "on") => format!("{} switched Windows Firewall on for: {}.", d("by"), d("profiles")),
        ("firewall", "reset") => format!("{} reset Windows Firewall to its defaults.", d("by")),
        ("firewall", _) => format!("{} removed every Windows Firewall rule.", d("by")),
        ("connection", "router") => format!("The router {} on {} now answers with another hardware address: {}, before {}.", d("address"), d("adapter"), d("new"), d("old")),
        ("connection", "network") => format!("{} joined another network, router {}.", d("adapter"), d("address")),
        ("connection", "dns") => format!("The DNS servers of {} changed from {} to {}.", d("adapter"), d("old"), d("new")),
        ("connection", "hosts") => "The hosts file changed.".into(),
        ("connection", "proxy") => format!("The proxy changed from {} to {}.", d("old"), d("new")),
        ("internet", "lost") => "The internet connection was lost.".into(),
        ("internet", _) => format!("The internet connection is back after {} seconds.", d("away_s")),
        ("wifi", "open") => format!("Connected to the Wi-Fi {}, which is not protected.", d("name")),
        ("wifi", _) => format!("The Wi-Fi {} is now protected by {}, before by {}.", d("name"), d("new"), d("old")),
        ("suspicious_host", _) => format!("{} reached {}, which is on the list {}.", d("name"), d("address"), d("list")),
        ("ask_connect", _) => format!("{} is new and blocked until you allow it.\n{}", d("name"), d("path")),
        _ => format!("{}\n{}", e.kind, e.detail),
    }
}

/// Keeps an event if its kind is on, and copies a new one to the Windows event log when that is on.
pub fn publish(conn: &Connection, opts: &Options, log: &dyn Log, e: &Event) -> Result<Option<(i64, bool)>, String> {
    if !opts.on(e.kind) {
        return Ok(None);
    }
    let (id, new) = events::add(conn, e)?;
    if new && opts.event_log {
        log.write(e.severity == Severity::Warning, &describe(e));
    }
    Ok(Some((id, new)))
}

/// As `publish`, where a failure must not stop the caller's work.
pub fn note(conn: &Connection, opts: &Options, log: &dyn Log, e: &Event) {
    if let Err(x) = publish(conn, opts, log, e) {
        warning!("event {}: {x}", e.kind);
    }
}

struct Watcher {
    live: Arc<Live>,
    conn: Connection,
    state: State,
    saved: String,
    links: Vec<Link>,
    wifi: Vec<Wifi>,
    batches: HashMap<String, Batch>,
    internet: Internet,
    hosts_stamp: Option<(SystemTime, u64)>,
    last: Option<i64>,
}

impl Watcher {
    fn log_entries(&mut self, kind: &'static str, on: bool, log: &str, ids: &[u32], problems: &mut BTreeMap<&'static str, String>) -> Vec<system::Entry> {
        if !on {
            self.state.records.remove(kind);
            return Vec::new();
        }
        match system::entries_after(log, ids, self.state.records.get(kind).copied(), ENTRIES_PER_LOOK) {
            Ok((entries, next)) => {
                self.state.records.insert(kind.into(), next);
                entries
            }
            Err(e) => {
                problems.insert(kind, e);
                Vec::new()
            }
        }
    }

    fn look(&mut self, opts: &Options, now: i64) {
        let steady = self.last.is_some_and(|l| (0..=STEADY_S).contains(&(now - l)));
        self.last = Some(now);
        let mut problems = BTreeMap::new();
        let mut found = Vec::new();

        let entries = self.log_entries("remote_desktop", opts.on("remote_desktop"), alerts::RDP_LOG, &alerts::RDP_IDS, &mut problems);
        found.extend(alerts::remote_desktop(&entries));

        let on = opts.on("firewall");
        let entries = self.log_entries("firewall", on, alerts::FIREWALL_LOG, &alerts::FIREWALL_IDS, &mut problems);
        if on {
            found.extend(alerts::firewall(&entries, &mut self.batches, now));
        } else {
            self.batches.clear();
        }

        let wifi = if opts.on("wifi") || opts.on("connection") {
            system::wifi().unwrap_or_else(|e| {
                problems.insert("wifi", e);
                Vec::new()
            })
        } else {
            Vec::new()
        };
        if opts.on("connection") {
            match system::links(&wifi) {
                Ok(links) => {
                    found.extend(alerts::connection(&mut self.state.links, &self.links, &links, steady, now));
                    self.links = links;
                }
                Err(e) => {
                    problems.insert("connection", e);
                }
            }
            // A long list of blocked names is read again only when the file changed.
            let stamp = system::hosts_stamp();
            if stamp.is_none() || stamp != self.hosts_stamp {
                let read = system::hosts_file();
                self.hosts_stamp = if read.is_some() { stamp } else { None };
                found.extend(alerts::hosts_file(&mut self.state.hosts, read, now));
            }
        } else {
            self.state.links.clear();
            self.state.hosts = None;
            self.hosts_stamp = None;
            self.links.clear();
        }

        if !opts.on("internet") || !steady {
            self.internet.reset();
        }
        if opts.on("internet") {
            found.extend(self.internet.look(system::online(), now));
        }

        if opts.on("wifi") {
            let names: Vec<Wifi> = wifi.into_iter().map(|w| w.1).collect();
            if !problems.contains_key("wifi") {
                found.extend(alerts::wifi(&mut self.state.wifi, &self.wifi, &names, now));
                self.wifi = names;
            }
        } else {
            problems.remove("wifi");
            self.state.wifi.clear();
            self.wifi.clear();
        }

        for e in &found {
            note(&self.conn, opts, &*self.live.log, e);
        }
        *self.live.problems.lock().unwrap() = problems;
        // Written after the events: a stop in between finds them again and counts them on the same line.
        let text = serde_json::to_string(&self.state).unwrap_or_default();
        if text != self.saved && self.conn.execute("INSERT OR REPLACE INTO meta(key, value) VALUES(?1, ?2)", [STATE, &text]).is_ok() {
            self.saved = text;
        }
    }

    fn clean(&self, opts: &Options, now: i64) {
        let Some(days) = opts.unused_allow_days else { return };
        let last = self.conn.query_row("SELECT CAST(value AS INTEGER) FROM meta WHERE key = 'allow_cleaned'", [], |r| r.get::<_, i64>(0)).unwrap_or(0);
        if (0..CLEAN_EVERY_S).contains(&(now - last)) {
            return;
        }
        match crate::modes::clean_allow_rules(&self.conn, &SystemRunner, days, &opts.excluded_apps, now) {
            Ok(n) if n > 0 => crate::log::info!("removed {n} allow rules of programs without traffic for {days} days"),
            Ok(_) => {}
            Err(e) => warning!("cleaning allow rules: {e}"),
        }
        let _ = self.conn.execute("INSERT OR REPLACE INTO meta(key, value) VALUES('allow_cleaned', ?1)", [now.to_string()]);
    }
}

/// The watcher's thread. The modes were taken up before it (`service::run`).
pub fn run(svc: &Service) -> Result<(), String> {
    let conn = store::open_write(&svc.store_path)?;
    let live = svc.live.clone();
    let saved: String = conn.query_row("SELECT value FROM meta WHERE key = ?1", [STATE], |r| r.get(0)).unwrap_or_default();
    let state = serde_json::from_str(&saved).unwrap_or_default();
    let mut w = Watcher { live, conn, state, saved, links: Vec::new(), wifi: Vec::new(), batches: HashMap::new(), internet: Internet::default(), hosts_stamp: None, last: None };
    let mut next = Instant::now();
    while !svc.stopping() {
        let now = now_unix();
        let asked = w.live.modes.ask_about_new(&w.conn, &SystemRunner, now);
        if !asked.is_empty() || Instant::now() >= next {
            let opts = Options::load(&w.conn);
            for e in &asked {
                note(&w.conn, &opts, &*w.live.log, e);
            }
            if Instant::now() >= next {
                next = Instant::now() + LOOK_EVERY;
                w.live.modes.check_wall(&w.conn, &SystemRunner, now);
                w.look(&opts, now);
                w.clean(&opts, now);
            }
        }
        std::thread::sleep(Duration::from_millis(500));
    }
    Ok(())
}

#[cfg(test)]
pub mod tests {
    use super::*;
    use crate::modes::tests::FakeWall;
    use serde_json::json;

    #[derive(Clone, Default)]
    pub struct FakeLog(pub Arc<Mutex<Vec<(bool, String)>>>);
    impl Log for FakeLog {
        fn write(&self, warning: bool, text: &str) {
            self.0.lock().unwrap().push((warning, text.into()));
        }
    }

    pub fn live() -> (Arc<Live>, FakeLog) {
        let log = FakeLog::default();
        let modes = Arc::new(Modes::new(Box::new(FakeWall::default()), Vec::new, Vec::new));
        (Arc::new(Live { base: Retention::default(), modes, suspicious: Mutex::default(), log: Box::new(log.clone()), problems: Mutex::default() }), log)
    }

    #[test]
    fn only_kinds_that_are_on_are_kept_and_the_event_log_gets_each_once() {
        let s = store::Store::open(std::path::Path::new(":memory:")).unwrap();
        let (_, log) = live();
        let e = |t| Event { t, kind: "internet", severity: Severity::Warning, app: None, subject: "lost".into(), detail: json!({"what": "lost"}) };
        let mut o = Options::default();
        assert!(publish(&s.conn, &o, &log, &e(100)).unwrap().is_none());
        o.alerts.insert("internet".into());
        assert!(publish(&s.conn, &o, &log, &e(100)).unwrap().unwrap().1);
        assert!(log.0.lock().unwrap().is_empty());
        o.event_log = true;
        assert!(!publish(&s.conn, &o, &log, &e(200)).unwrap().unwrap().1);
        assert!(publish(&s.conn, &o, &log, &e(9_000)).unwrap().unwrap().1);
        assert_eq!(*log.0.lock().unwrap(), [(true, "The internet connection was lost.".to_string())]);
        assert_eq!(s.conn.query_row("SELECT COUNT(*) FROM events", [], |r| r.get::<_, i64>(0)).unwrap(), 2);
    }

    #[test]
    fn with_everything_off_nothing_is_looked_at_or_kept() {
        let dir = std::env::temp_dir().join(format!("pathweft-network-watch-{}", std::process::id()));
        std::fs::create_dir_all(&dir).unwrap();
        let path = dir.join("network.db");
        drop(store::Store::open(&path).unwrap());
        let state = State { hosts: Some(system::HostsFile::of(b"127.0.0.1 a")), records: [("firewall".to_string(), 5)].into(), ..Default::default() };
        let mut w = Watcher { live: live().0, conn: store::open_write(&path).unwrap(), state, saved: String::new(), links: Vec::new(), wifi: Vec::new(), batches: HashMap::new(), internet: Internet::default(), hosts_stamp: None, last: None };
        w.look(&Options::default(), 100);
        assert_eq!(w.state, State::default());
        assert_eq!(w.conn.query_row("SELECT COUNT(*) FROM events", [], |r| r.get::<_, i64>(0)).unwrap(), 0);
        drop(w);
        let _ = std::fs::remove_dir_all(&dir);
    }
}
