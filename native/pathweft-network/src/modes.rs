//! Protect's modes and profiles (NET-98). Click to block is the normal state.
//! Ask to connect blocks each program that appears for the first time, until
//! the owner answers. Block all raises the wall of `wall.rs`. A profile is a
//! named set of Pathweft's own app rules with a mode. Only rules Pathweft made
//! are ever changed.

use crate::events::{Event, Severity};
use crate::protect::{self, Runner};
use crate::wall::Wall;
use rusqlite::{params, Connection, OptionalExtension};
use serde::{Deserialize, Serialize};
use serde_json::{json, Value};
use std::collections::BTreeMap;
use std::net::IpAddr;
use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Arc, Mutex};

pub const SCHEMA: &str = "
CREATE TABLE IF NOT EXISTS asks(app INTEGER PRIMARY KEY, t INTEGER NOT NULL);
CREATE TABLE IF NOT EXISTS profiles(name TEXT PRIMARY KEY, mode TEXT NOT NULL, rules TEXT NOT NULL, t INTEGER NOT NULL);
";
const KEY: &str = "protect_mode";
const MAX_PROFILES: i64 = 50;
const DAY_S: i64 = 86_400;

#[derive(Clone, Copy, Debug, Default, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "snake_case")]
pub enum Mode {
    #[default]
    Click,
    Ask,
    BlockAll,
}

impl Mode {
    fn parse(s: &str) -> Option<Mode> {
        serde_json::from_value(json!(s)).ok()
    }
}

#[derive(Clone, Debug, Default, Serialize, Deserialize)]
#[serde(default)]
struct Saved {
    mode: Mode,
    since: i64,
    /// What block all goes back to.
    before: Mode,
    /// The profile applied last.
    profile: Option<String>,
}

/// (app, direction) -> allowed by a Pathweft rule (else blocked by one).
type Rules = BTreeMap<(i64, String), bool>;

#[derive(Clone, Debug, Serialize)]
struct Job {
    name: String,
    total: usize,
    done: usize,
    failures: Vec<String>,
    running: bool,
}

pub struct Modes {
    wall: Box<dyn Wall>,
    /// Programs that stay reachable in every mode.
    kept: Box<dyn Fn() -> Vec<String> + Send + Sync>,
    dns: Box<dyn Fn() -> Vec<IpAddr> + Send + Sync>,
    asking: AtomicBool,
    wall_stopped: AtomicBool,
    waiting: Mutex<Vec<i64>>,
    /// One change at a time.
    change: Mutex<()>,
    wall_dns: Mutex<Vec<IpAddr>>,
    job: Mutex<Option<Job>>,
    problem: Mutex<Option<String>>,
}

fn sql(e: rusqlite::Error) -> String {
    e.to_string()
}

fn read_saved(conn: &Connection) -> Result<Saved, String> {
    conn.query_row("SELECT value FROM meta WHERE key = ?1", [KEY], |r| r.get::<_, String>(0))
        .optional().map_err(sql)?
        .map_or_else(|| Ok(Saved::default()), |text| serde_json::from_str(&text).map_err(|e| e.to_string()))
}

fn load(conn: &Connection) -> Saved {
    read_saved(conn).unwrap_or_default()
}

fn save(conn: &Connection, s: &Saved) -> Result<(), String> {
    let text = serde_json::to_string(s).map_err(|e| e.to_string())?;
    conn.execute("INSERT OR REPLACE INTO meta(key, value) VALUES(?1, ?2)", params![KEY, text]).map_err(sql)?;
    Ok(())
}

fn asked(conn: &Connection) -> Result<Vec<i64>, String> {
    let mut st = conn.prepare("SELECT app FROM asks ORDER BY t, app").map_err(sql)?;
    let v = st.query_map([], |r| r.get(0)).map_err(sql)?.collect::<Result<_, _>>().map_err(sql)?;
    Ok(v)
}

/// Pathweft's app rules, without those that only wait for an answer.
fn current(conn: &Connection) -> Result<Rules, String> {
    let mut out = Rules::new();
    let mut st = conn.prepare("SELECT app, dir FROM protect WHERE app NOT IN (SELECT app FROM asks)").map_err(sql)?;
    for r in st.query_map([], |r| Ok((r.get::<_, i64>(0)?, r.get::<_, String>(1)?))).map_err(sql)? {
        out.insert(r.map_err(sql)?, false);
    }
    let mut st = conn.prepare("SELECT CAST(substr(origin, 7) AS INTEGER), dir FROM rules WHERE origin LIKE 'allow:%'").map_err(sql)?;
    for r in st.query_map([], |r| Ok((r.get::<_, i64>(0)?, r.get::<_, String>(1)?))).map_err(sql)? {
        out.insert(r.map_err(sql)?, true);
    }
    Ok(out)
}

fn profile_rules(conn: &Connection, name: &str) -> Result<Option<(Mode, Rules)>, String> {
    let row: Option<(String, String)> = conn.query_row("SELECT mode, rules FROM profiles WHERE name = ?1", [name], |r| Ok((r.get(0)?, r.get(1)?))).optional().map_err(sql)?;
    let Some((mode, rules)) = row else { return Ok(None) };
    let rules: Vec<(i64, String, bool)> = serde_json::from_str(&rules).map_err(|e| e.to_string())?;
    Ok(Some((Mode::parse(&mode).unwrap_or_default(), rules.into_iter().map(|(a, d, allow)| ((a, d), allow)).collect())))
}

/// Windows' own signed programs keep working while programs are asked about:
/// blocking a new one could stop updates or sign-in.
fn part_of_windows(path: &str, publisher: Option<&str>) -> bool {
    let windows = std::env::var("SystemRoot").unwrap_or_else(|_| r"C:\Windows".into()).to_lowercase();
    path.to_lowercase().starts_with(&format!("{windows}\\")) && publisher.is_some_and(|p| p.to_lowercase().starts_with("microsoft"))
}

/// Pathweft with its services, and Tailscale.
pub fn kept_programs() -> Vec<String> {
    let mut out = Vec::new();
    let root = std::env::current_exe().ok().and_then(|e| protect::installed_pathweft(&e)).filter(|p| p.is_file()).and_then(|p| p.parent().map(Path::to_path_buf));
    if let Some(root) = root {
        out.extend(std::fs::read_dir(&root).into_iter().flatten().flatten().map(|e| e.path()).filter(|p| p.extension().is_some_and(|x| x.eq_ignore_ascii_case("exe"))).map(|p| p.to_string_lossy().into_owned()));
        out.extend(crate::folders::exes(&root.join("services")));
    }
    let programs = std::env::var_os("ProgramFiles").map_or_else(|| PathBuf::from(r"C:\Program Files"), PathBuf::from);
    out.extend(crate::folders::exes(&programs.join("Tailscale")));
    out
}

impl Modes {
    pub fn new(wall: Box<dyn Wall>, kept: impl Fn() -> Vec<String> + Send + Sync + 'static, dns: impl Fn() -> Vec<IpAddr> + Send + Sync + 'static) -> Modes {
        Modes { wall, kept: Box::new(kept), dns: Box::new(dns), asking: AtomicBool::new(false), wall_stopped: AtomicBool::new(false), waiting: Mutex::default(), change: Mutex::default(), wall_dns: Mutex::default(), job: Mutex::default(), problem: Mutex::default() }
    }

    /// Takes the mode up again after a restart of the service. After a restart of the PC block all is over.
    pub fn start(&self, conn: &Connection, runner: &dyn Runner, now: i64) -> Result<(), String> {
        self.reconcile(conn, runner, now)
    }

    fn reconcile(&self, conn: &Connection, runner: &dyn Runner, now: i64) -> Result<(), String> {
        let mut s = read_saved(conn)?;
        if self.wall_stopped.load(Ordering::Relaxed) && self.wall.marked() {
            self.wall.mark(false)?;
        }
        if s.mode == Mode::BlockAll && !self.wall.marked() {
            self.wall.lower();
            s = Saved { mode: s.before, since: now, ..s };
            save(conn, &s)?;
        }
        self.asking.store(s.mode == Mode::Ask, Ordering::Relaxed);
        if s.mode == Mode::BlockAll {
            if !self.wall.up() || *self.wall_dns.lock().unwrap() != (self.dns)() {
                self.raise();
            }
        } else {
            self.wall.lower();
            if self.wall.marked() { self.wall.mark(false)?; }
            if s.mode == Mode::Click {
                self.release_pending(conn, runner, now)?;
            }
        }
        Ok(())
    }

    fn raise(&self) {
        let dns = (self.dns)();
        let r = self.wall.raise(&(self.kept)(), &dns);
        *self.wall_dns.lock().unwrap() = dns;
        if let Err(e) = &r {
            crate::log::warning!("{e}");
        }
        *self.problem.lock().unwrap() = r.err();
    }

    /// The writer saw a program for the first time.
    pub fn appeared(&self, app: i64) {
        if self.asking.load(Ordering::Relaxed) {
            self.waiting.lock().unwrap().push(app);
        }
    }

    /// Every second: blocks new programs while asking.
    pub fn ask_about_new(&self, conn: &Connection, runner: &dyn Runner, now: i64) -> Vec<Event> {
        let new = std::mem::take(&mut *self.waiting.lock().unwrap());
        if new.is_empty() {
            return Vec::new();
        }
        let _one = self.change.lock().unwrap();
        if !self.asking.load(Ordering::Relaxed) || !protect::protect_on(conn) {
            return Vec::new();
        }
        let mut out = Vec::new();
        for app in new {
            match self.ask(conn, runner, app, now) {
                Ok(Some(e)) => out.push(e),
                Ok(None) => {}
                Err(e) => crate::log::warning!("ask to connect: {e}"),
            }
        }
        out
    }

    fn ask(&self, conn: &Connection, runner: &dyn Runner, app: i64, now: i64) -> Result<Option<Event>, String> {
        type Row = (String, String, Option<String>, Option<String>);
        let row: Option<Row> = conn.query_row("SELECT kind, name, path, publisher FROM apps WHERE id = ?1", [app], |r| Ok((r.get(0)?, r.get(1)?, r.get(2)?, r.get(3)?))).optional().map_err(sql)?;
        let Some((kind, name, Some(path), publisher)) = row else { return Ok(None) };
        let decided: bool = conn
            .query_row("SELECT EXISTS(SELECT 1 FROM protect WHERE app = ?1) OR EXISTS(SELECT 1 FROM rules WHERE origin = 'allow:' || ?1)", [app], |r| r.get(0))
            .map_err(sql)?;
        let kept = (self.kept)().iter().any(|k| protect::same_path(k, &path));
        if kind != "app" || decided || kept || protect::never_block(&path) || part_of_windows(&path, publisher.as_deref()) {
            return Ok(None);
        }
        conn.execute("INSERT OR REPLACE INTO asks(app, t) VALUES(?1, ?2)", [app, now]).map_err(sql)?;
        for dir in ["out", "in"] {
            if let Err(e) = protect::change(conn, runner, app, dir, true, false, now) {
                let _ = self.release(conn, runner, app, now);
                return Err(e);
            }
        }
        Ok(Some(Event {
            t: now,
            kind: "ask_connect",
            severity: Severity::Warning,
            app: Some(app),
            subject: format!("ask|{app}"),
            detail: json!({"name": name, "path": path, "publisher": publisher}),
        }))
    }

    /// Gives a program back what it had before it was asked about.
    fn release(&self, conn: &Connection, runner: &dyn Runner, app: i64, now: i64) -> Result<(), String> {
        for dir in ["out", "in"] {
            protect::change(conn, runner, app, dir, false, false, now)?;
        }
        conn.execute("DELETE FROM asks WHERE app = ?1", [app]).map_err(sql)?;
        Ok(())
    }

    fn release_pending(&self, conn: &Connection, runner: &dyn Runner, now: i64) -> Result<(), String> {
        let mut failure = None;
        for app in asked(conn)? {
            if let Err(e) = self.release(conn, runner, app, now) {
                failure.get_or_insert(e);
            }
        }
        failure.map_or(Ok(()), Err)
    }

    /// Every ten seconds: reconcile the wall and retry unanswered releases in Click.
    pub fn check_wall(&self, conn: &Connection, runner: &dyn Runner, now: i64) {
        let Ok(_one) = self.change.try_lock() else { return };
        if let Err(e) = self.reconcile(conn, runner, now) {
            crate::log::warning!("Protect's mode: {e}");
        }
    }

    /// `protect_mode(mode)`.
    pub fn set(&self, conn: &Connection, runner: &dyn Runner, req: &Value, now: i64) -> Result<Value, String> {
        let mode = req.get("mode").and_then(Value::as_str).and_then(Mode::parse).ok_or("mode: click, ask or block_all")?;
        {
            let _one = self.change.lock().unwrap();
            self.go(conn, runner, mode, now)?;
        }
        self.status(conn)
    }

    fn go(&self, conn: &Connection, runner: &dyn Runner, mode: Mode, now: i64) -> Result<(), String> {
        let old = read_saved(conn)?;
        if mode == Mode::Ask && !protect::protect_on(conn) {
            return Err("Protect is switched off, so a new program could not be blocked; switch it on first".into());
        }
        if mode == Mode::BlockAll {
            if old.mode != Mode::BlockAll || !self.wall.marked() || self.wall_stopped.load(Ordering::Relaxed) {
                self.wall.mark(true)?;
                self.raise();
                let raised = self.problem.lock().unwrap().take().map_or(Ok(()), Err);
                if let Err(e) = raised.and_then(|()| save(conn, &Saved { mode, since: now, before: if old.mode == Mode::BlockAll { old.before } else { old.mode }, profile: old.profile })) {
                    self.wall.lower();
                    return match self.wall.mark(false) {
                        Ok(()) => Err(e),
                        Err(mark) => Err(format!("{e}; {mark}")),
                    };
                }
                self.wall_stopped.store(false, Ordering::Relaxed);
                self.asking.store(false, Ordering::Relaxed);
            }
            return Ok(());
        }
        // Clear the restart marker as well as the live wall. A failed mode save
        // must not let reconciliation raise a wall that was just stopped.
        self.wall_stopped.store(true, Ordering::Relaxed);
        self.wall.lower();
        let unmarked = self.wall.mark(false);
        *self.problem.lock().unwrap() = None;
        if old.mode != mode {
            if let Err(e) = save(conn, &Saved { mode, since: now, before: Mode::Click, profile: old.profile }) {
                return match unmarked {
                    Ok(()) => Err(e),
                    Err(mark) => Err(format!("{e}; {mark}")),
                };
            }
        }
        self.asking.store(mode == Mode::Ask, Ordering::Relaxed);
        if mode == Mode::Click {
            self.waiting.lock().unwrap().clear();
            self.release_pending(conn, runner, now)?;
        }
        unmarked
    }

    /// `protect_ask(app, allow)`: the answer. Not allowed keeps the block as the owner's own.
    pub fn answer(&self, conn: &Connection, runner: &dyn Runner, req: &Value, now: i64) -> Result<Value, String> {
        let app = req.get("app").and_then(Value::as_i64).ok_or("app is required")?;
        let allow = req.get("allow").and_then(Value::as_bool).ok_or("allow: true or false is required")?;
        {
            let _one = self.change.lock().unwrap();
            if !asked(conn)?.contains(&app) {
                return Err("this program is not waiting for an answer".into());
            }
            if allow {
                self.release(conn, runner, app, now)?;
            } else {
                conn.execute("DELETE FROM asks WHERE app = ?1", [app]).map_err(sql)?;
            }
        }
        self.status(conn)
    }

    /// `protect_modes`.
    pub fn status(&self, conn: &Connection) -> Result<Value, String> {
        let s = load(conn);
        let mut st = conn.prepare("SELECT k.app, a.name, a.path, a.publisher, k.t FROM asks k JOIN apps a ON a.id = k.app ORDER BY k.t DESC, k.app").map_err(sql)?;
        let asks: Vec<Value> = st
            .query_map([], |r| Ok(json!({"app": r.get::<_, i64>(0)?, "name": r.get::<_, String>(1)?, "path": r.get::<_, Option<String>>(2)?, "publisher": r.get::<_, Option<String>>(3)?, "t": r.get::<_, i64>(4)?})))
            .map_err(sql)?
            .collect::<Result<_, _>>()
            .map_err(sql)?;
        let now = current(conn)?;
        let mut st = conn.prepare("SELECT name FROM profiles ORDER BY name COLLATE NOCASE").map_err(sql)?;
        let names: Vec<String> = st.query_map([], |r| r.get(0)).map_err(sql)?.collect::<Result<_, _>>().map_err(sql)?;
        let mut profiles = Vec::new();
        for name in names {
            let Some((mode, rules)) = profile_rules(conn, &name)? else { continue };
            let blocked = rules.values().filter(|allow| !**allow).count();
            profiles.push(json!({"name": name, "mode": mode, "blocks": blocked, "allows": rules.len() - blocked, "in_force": rules == now && s.profile.as_deref() == Some(&name)}));
        }
        Ok(json!({"mode": s.mode, "since": s.since, "before": s.before, "walled": self.wall.up(), "asks": asks, "profiles": profiles, "profile": s.profile, "job": *self.job.lock().unwrap(), "problem": *self.problem.lock().unwrap()}))
    }

    /// `protect_profile(action, name)`: save, apply or remove.
    pub fn profile(self: &Arc<Self>, conn: Connection, runner: &dyn Runner, req: &Value, now: i64) -> Result<Value, String> {
        let name = req.get("name").and_then(Value::as_str).map(str::trim).filter(|n| !n.is_empty() && n.chars().count() <= 60).ok_or("name: 1 to 60 characters")?.to_string();
        match req.get("action").and_then(Value::as_str) {
            Some("save") => {
                let _one = self.change.lock().unwrap();
                let mut s = load(&conn);
                let known: i64 = conn.query_row("SELECT COUNT(*) FROM profiles WHERE name != ?1", [&name], |r| r.get(0)).map_err(sql)?;
                if known >= MAX_PROFILES {
                    return Err(format!("at most {MAX_PROFILES} profiles"));
                }
                let rules: Vec<(i64, String, bool)> = current(&conn)?.into_iter().map(|((a, d), allow)| (a, d, allow)).collect();
                // Block all is for a moment, never part of a profile.
                let mode = if s.mode == Mode::BlockAll { s.before } else { s.mode };
                conn.execute(
                    "INSERT OR REPLACE INTO profiles(name, mode, rules, t) VALUES(?1, ?2, ?3, ?4)",
                    params![name, json!(mode).as_str(), serde_json::to_string(&rules).map_err(|e| e.to_string())?, now],
                )
                .map_err(sql)?;
                s.profile = Some(name);
                save(&conn, &s)?;
            }
            Some("remove") => {
                let _one = self.change.lock().unwrap();
                conn.execute("DELETE FROM profiles WHERE name = ?1", [&name]).map_err(sql)?;
                let mut s = load(&conn);
                if s.profile.as_deref() == Some(&name) {
                    s.profile = None;
                    save(&conn, &s)?;
                }
            }
            Some("apply") => {
                let (mode, want) = profile_rules(&conn, &name)?.ok_or("there is no such profile")?;
                {
                    let mut job = self.job.lock().unwrap();
                    if job.as_ref().is_some_and(|j| j.running) {
                        return Err("a profile is still being applied".into());
                    }
                    *job = Some(Job { name: name.clone(), total: 0, done: 0, failures: Vec::new(), running: true });
                }
                if !runner.background() {
                    self.apply(&conn, runner, &name, mode, &want, now);
                    return self.status(&conn);
                }
                let (me, answer) = (self.clone(), self.status(&conn)?);
                std::thread::Builder::new().name("profile".into()).spawn(move || me.apply(&conn, &protect::SystemRunner, &name, mode, &want, now)).map_err(|e| e.to_string())?;
                return Ok(answer);
            }
            _ => return Err("action: save, apply or remove".into()),
        }
        self.status(&conn)
    }

    fn apply(&self, conn: &Connection, runner: &dyn Runner, name: &str, mode: Mode, want: &Rules, now: i64) {
        let _one = self.change.lock().unwrap();
        let report = |f: &mut dyn FnMut(&mut Job)| {
            if let Some(j) = self.job.lock().unwrap().as_mut() {
                f(j);
            }
        };
        let run = || -> Result<(), String> {
            // The mode first: leaving Ask to connect gives back what only waited for an answer.
            if load(conn).mode != Mode::BlockAll {
                self.go(conn, runner, mode, now)?;
            }
            let have = current(conn)?;
            let mut steps: Vec<(i64, String, Option<bool>)> = have.keys().filter(|k| !want.contains_key(*k)).map(|(a, d)| (*a, d.clone(), None)).collect();
            steps.extend(want.iter().filter(|(k, allow)| have.get(*k) != Some(*allow)).map(|((a, d), allow)| (*a, d.clone(), Some(*allow))));
            report(&mut |j| j.total = steps.len());
            for (app, dir, rule) in steps {
                let r = match rule {
                    Some(allow) => {
                        // An answer from the profile is an answer.
                        conn.execute("DELETE FROM asks WHERE app = ?1", [app]).map_err(sql)?;
                        protect::change(conn, runner, app, &dir, !allow, allow, now).map(|_| ())
                    }
                    None => protect::remove_allow(conn, runner, app, &dir).and_then(|()| protect::change(conn, runner, app, &dir, false, false, now).map(|_| ())),
                };
                report(&mut |j| {
                    j.done += 1;
                    if let Err(e) = &r {
                        j.failures.push(e.clone());
                    }
                });
            }
            save(conn, &Saved { profile: Some(name.into()), ..load(conn) })
        };
        let r = run();
        report(&mut |j| {
            j.running = false;
            if let Err(e) = &r {
                j.failures.push(e.clone());
            }
        });
    }
}

/// NET-99: removes Pathweft's allow rules of programs that had no traffic for
/// `days`. Blocks stay: taking one away would open something.
pub fn clean_allow_rules(conn: &Connection, runner: &dyn Runner, days: i64, excluded: &std::collections::BTreeSet<i64>, now: i64) -> Result<usize, String> {
    let before = now - days * DAY_S;
    // While nothing was recorded nobody can say whether a program was used.
    let recorded: Option<i64> = conn.query_row("SELECT MIN(first_seen) FROM apps", [], |r| r.get(0)).map_err(sql)?;
    let away: i64 = conn.query_row("SELECT COALESCE(SUM(MIN(end, ?2) - MAX(start, ?1)), 0) FROM gaps WHERE end > ?1 AND start < ?2 AND reason != 'cleared'", [before, now], |r| r.get(0)).map_err(sql)?;
    if recorded.is_none_or(|r| r > before) {
        return Ok(0);
    }
    let mut st = conn
        .prepare("SELECT a.id, r.dir FROM rules r JOIN apps a ON r.origin = 'allow:' || a.id WHERE a.last_seen < ?1 AND r.created < ?1")
        .map_err(sql)?;
    let found: Vec<(i64, String)> = st.query_map([before - away], |r| Ok((r.get(0)?, r.get(1)?))).map_err(sql)?.collect::<Result<_, _>>().map_err(sql)?;
    let mut n = 0;
    for (app, dir) in found.into_iter().filter(|(a, _)| !excluded.contains(a)) {
        protect::remove_allow(conn, runner, app, &dir)?;
        n += 1;
    }
    Ok(n)
}

#[cfg(test)]
pub mod tests {
    use super::*;
    use crate::protect::tests::Fake;
    use crate::store::{AppRecord, Store};
    use std::cell::RefCell;

    /// A wall that only remembers; clones share it, so a test can look while `Modes` holds one.
    #[derive(Clone, Default)]
    pub struct FakeWall(pub Arc<Mutex<(bool, bool, usize)>>);
    impl Wall for FakeWall {
        fn raise(&self, _: &[String], _: &[IpAddr]) -> Result<(), String> {
            let mut w = self.0.lock().unwrap();
            w.0 = true;
            w.2 += 1;
            Ok(())
        }
        fn lower(&self) {
            self.0.lock().unwrap().0 = false;
        }
        fn up(&self) -> bool {
            self.0.lock().unwrap().0
        }
        fn mark(&self, on: bool) -> Result<(), String> {
            self.0.lock().unwrap().1 = on;
            Ok(())
        }
        fn marked(&self) -> bool {
            self.0.lock().unwrap().1
        }
    }

    /// Windows Firewall as a set of rule names.
    #[derive(Default)]
    struct Firewall(RefCell<std::collections::BTreeSet<String>>);
    impl Runner for Firewall {
        fn run(&self, _: &str, args: &str) -> Result<i32, String> {
            let name = args.split("name=\"").nth(1).and_then(|r| r.split('"').next()).unwrap_or("").to_string();
            let mut rules = self.0.borrow_mut();
            let ok = if args.contains(" add rule ") {
                rules.insert(name)
            } else if args.contains(" delete rule ") {
                rules.remove(&name)
            } else {
                rules.contains(&name)
            };
            Ok(i32::from(!ok))
        }
    }

    fn fixture() -> (Store, Arc<Modes>, FakeWall) {
        let wall = FakeWall::default();
        let modes = Arc::new(Modes::new(Box::new(wall.clone()), || vec![r"C:\Program Files\Pathweft\Pathweft.exe".into()], Vec::new));
        (Store::open(Path::new(":memory:")).unwrap(), modes, wall)
    }

    fn app(s: &mut Store, path: &str, publisher: Option<&str>) -> i64 {
        s.app(&AppRecord { key: path.to_lowercase(), kind: "app".into(), name: path.rsplit('\\').next().unwrap().into(), path: Some(path.into()), publisher: publisher.map(Into::into), ..Default::default() }, 0).unwrap().0
    }

    #[test]
    fn asking_blocks_only_new_programs_and_gives_back_the_unanswered() {
        let (mut s, m, _) = fixture();
        let f = Firewall::default();
        let a = app(&mut s, r"C:\Tools\a.exe", None);
        m.appeared(a);
        assert!(m.ask_about_new(&s.conn, &f, 1).is_empty(), "off: nothing is asked");
        m.set(&s.conn, &f, &json!({"mode": "ask"}), 2).unwrap();
        assert!(f.0.borrow().is_empty(), "known programs are not touched");
        let ids: Vec<i64> = [r"C:\Tools\b.exe", r"C:\Tools\c.exe", r"C:\Tools\d.exe", r"C:\Windows\System32\svchost.exe", r"C:\Program Files\Pathweft\Pathweft.exe"].iter().map(|p| app(&mut s, p, None)).collect();
        let windows = app(&mut s, r"C:\Windows\System32\new.exe", Some("Microsoft Windows"));
        ids.iter().chain([&windows]).for_each(|i| m.appeared(*i));
        let e = m.ask_about_new(&s.conn, &f, 3);
        assert_eq!(e.iter().map(|e| e.app.unwrap()).collect::<Vec<_>>(), ids[..3]);
        assert_eq!(f.0.borrow().len(), 6);
        m.answer(&s.conn, &f, &json!({"app": ids[0], "allow": true}), 4).unwrap();
        m.answer(&s.conn, &f, &json!({"app": ids[1], "allow": false}), 4).unwrap();
        assert!(m.answer(&s.conn, &f, &json!({"app": ids[1], "allow": true}), 4).is_err());
        let v = m.set(&s.conn, &f, &json!({"mode": "click"}), 5).unwrap();
        assert_eq!(v["asks"], json!([]));
        assert_eq!(f.0.borrow().iter().cloned().collect::<Vec<_>>(), [format!("Pathweft Protect {} in", ids[1]), format!("Pathweft Protect {} out", ids[1])], "only the refused one stays blocked");
        protect::enable(&s.conn, &f, false).unwrap();
        assert!(m.set(&s.conn, &f, &json!({"mode": "ask"}), 6).unwrap_err().contains("switched off"));
    }

    #[test]
    fn block_all_survives_the_service_and_ends_with_the_pc() {
        let (s, m, w) = fixture();
        let f = Firewall::default();
        m.set(&s.conn, &f, &json!({"mode": "ask"}), 1).unwrap();
        let v = m.set(&s.conn, &f, &json!({"mode": "block_all"}), 2).unwrap();
        assert_eq!((v["mode"].as_str(), v["walled"].as_bool()), (Some("block_all"), Some(true)));
        assert!(f.0.borrow().is_empty(), "no firewall rule changes");
        // The service stops: Windows drops the wall. It starts again.
        w.lower();
        m.start(&s.conn, &f, 3).unwrap();
        assert!(w.up());
        // The PC restarts: the mark is gone too.
        w.lower();
        w.mark(false).unwrap();
        m.start(&s.conn, &f, 4).unwrap();
        assert!(!w.up());
        assert_eq!(m.status(&s.conn).unwrap()["mode"], "ask");
        m.set(&s.conn, &f, &json!({"mode": "block_all"}), 5).unwrap();
        m.set(&s.conn, &f, &json!({"mode": "click"}), 6).unwrap();
        assert!(!w.up() && !w.marked());
    }

    #[test]
    fn failed_mode_saves_do_not_leave_or_raise_the_wall() {
        let (s, m, w) = fixture();
        let f = Firewall::default();
        let refuse = "CREATE TRIGGER refuse_mode BEFORE INSERT ON meta WHEN NEW.key = 'protect_mode' BEGIN SELECT RAISE(ABORT, 'save failed'); END;";
        s.conn.execute_batch(refuse).unwrap();
        assert!(m.set(&s.conn, &f, &json!({"mode": "block_all"}), 1).is_err());
        m.check_wall(&s.conn, &f, 2);
        assert!(!w.up() && !w.marked());
        s.conn.execute_batch("DROP TRIGGER refuse_mode").unwrap();
        m.set(&s.conn, &f, &json!({"mode": "block_all"}), 3).unwrap();
        s.conn.execute_batch(refuse).unwrap();
        assert!(m.set(&s.conn, &f, &json!({"mode": "click"}), 4).is_err());
        m.check_wall(&s.conn, &f, 5);
        assert!(!w.up() && !w.marked());
        s.conn.execute_batch("DROP TRIGGER refuse_mode").unwrap();
        m.check_wall(&s.conn, &f, 6);
        assert_eq!(load(&s.conn).mode, Mode::Click);
    }

    #[test]
    fn switching_to_click_releases_other_apps_and_retries_after_restart() {
        struct RefuseFirst<'a>(&'a Firewall, i64);
        impl Runner for RefuseFirst<'_> {
            fn run(&self, command: &str, args: &str) -> Result<i32, String> {
                if args.contains(" delete rule ") && args.contains(&format!("Pathweft Protect {} ", self.1)) {
                    return Err("temporary failure".into());
                }
                self.0.run(command, args)
            }
        }
        let (mut s, m, w) = fixture();
        let f = Firewall::default();
        let a = app(&mut s, r"C:\a.exe", None);
        let b = app(&mut s, r"C:\b.exe", None);
        m.set(&s.conn, &f, &json!({"mode": "ask"}), 1).unwrap();
        m.appeared(a);
        m.appeared(b);
        assert_eq!(m.ask_about_new(&s.conn, &f, 2).len(), 2);
        assert!(m.set(&s.conn, &RefuseFirst(&f, a), &json!({"mode": "click"}), 3).is_err());
        assert_eq!(load(&s.conn).mode, Mode::Click);
        assert_eq!(asked(&s.conn).unwrap(), [a]);
        assert_eq!(f.0.borrow().len(), 2);
        Modes::new(Box::new(w), Vec::new, Vec::new).start(&s.conn, &f, 4).unwrap();
        assert!(asked(&s.conn).unwrap().is_empty());
        assert!(f.0.borrow().is_empty());
    }

    #[test]
    fn a_profile_changes_only_pathweft_rules() {
        let (mut s, m, _) = fixture();
        let f = Firewall::default();
        f.0.borrow_mut().insert("Somebody else's rule".into());
        let (a, b, c) = (app(&mut s, r"C:\a.exe", None), app(&mut s, r"C:\b.exe", None), app(&mut s, r"C:\c.exe", None));
        let path = std::env::temp_dir().join(format!("pathweft-network-modes-{}.db", std::process::id()));
        let _ = std::fs::remove_file(&path);
        s.conn.execute("VACUUM INTO ?1", [path.to_string_lossy()]).unwrap();
        let open = || crate::store::open_write(&path).unwrap();
        let conn = open();
        protect::change(&conn, &f, a, "out", true, false, 1).unwrap();
        protect::change(&conn, &f, b, "in", false, true, 1).unwrap();
        let home = f.0.borrow().clone();
        m.profile(open(), &f, &json!({"action": "save", "name": "Home"}), 1).unwrap();
        protect::change(&conn, &f, a, "out", false, false, 2).unwrap();
        protect::change(&conn, &f, b, "in", true, false, 2).unwrap();
        protect::change(&conn, &f, c, "out", true, false, 2).unwrap();
        let away = f.0.borrow().clone();
        m.profile(open(), &f, &json!({"action": "save", "name": "Away"}), 2).unwrap();
        let v = m.profile(open(), &f, &json!({"action": "apply", "name": "Home"}), 3).unwrap();
        assert_eq!(*f.0.borrow(), home, "{v}");
        assert_eq!(v["job"]["failures"], json!([]));
        assert_eq!(v["profiles"][1]["in_force"], true);
        m.profile(open(), &f, &json!({"action": "apply", "name": "Away"}), 4).unwrap();
        assert_eq!(*f.0.borrow(), away);
        let v = m.profile(open(), &f, &json!({"action": "remove", "name": "Away"}), 5).unwrap();
        assert_eq!((v["profiles"].as_array().unwrap().len(), v["profile"].is_null()), (1, true));
        assert_eq!(*f.0.borrow(), away, "removing a profile changes no rule");
        assert!(m.profile(open(), &f, &json!({"action": "apply", "name": "Away"}), 6).is_err());
        drop(conn);
        let _ = std::fs::remove_file(&path);
    }

    #[test]
    fn only_unused_allow_rules_are_cleaned() {
        let (mut s, _, _) = fixture();
        let f = Fake::default();
        let ids: Vec<i64> = (0..4).map(|i| app(&mut s, &format!(r"C:\{i}.exe"), None)).collect();
        for (i, seen) in ids.iter().zip([0, 100 * DAY_S, 0, 0]) {
            s.conn.execute("UPDATE apps SET last_seen = ?2 WHERE id = ?1", [*i, seen]).unwrap();
            s.conn.execute("INSERT INTO rules(rule, path, dir, action, profiles, origin, created) VALUES('Pathweft Protect a' || ?1 || ' in', 'x', 'in', 'allow', 7, 'allow:' || ?1, 0)", [i]).unwrap();
        }
        s.conn.execute("INSERT INTO protect VALUES(?1, 'out', 'x', 'r', 0)", [ids[3]]).unwrap();
        // delete, then the readback finds nothing
        f.codes.borrow_mut().extend([0, 1, 0, 1]);
        let n = clean_allow_rules(&s.conn, &f, 30, &[ids[2]].into(), 101 * DAY_S).unwrap();
        assert_eq!(n, 2);
        let left: Vec<String> = { let mut st = s.conn.prepare("SELECT origin FROM rules ORDER BY id").unwrap(); let v = st.query_map([], |r| r.get(0)).unwrap().map(Result::unwrap).collect(); v };
        assert_eq!(left, [format!("allow:{}", ids[1]), format!("allow:{}", ids[2])]);
        assert_eq!(s.conn.query_row("SELECT COUNT(*) FROM protect", [], |r| r.get::<_, i64>(0)).unwrap(), 1);
    }
}
