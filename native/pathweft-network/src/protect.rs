//! Protect (NET-19, docs/NETWORK-MONITOR.md section 3a): per-app In/Out
//! blocks as Windows Firewall rules named `Pathweft Protect <app> <dir>`,
//! created and removed through netsh and confirmed by readback. Pathweft's
//! own record is the `protect` table; the `protect_on` meta key switches
//! every stored rule on or off without forgetting it. Rules kept from a
//! GlassWire migration and folder blocks live in `rules` (migrate.rs,
//! folders.rs); the switch covers their block rules, never an allow rule.
//! NET-76: Allow on a program that Windows Firewall's default blocks adds
//! Pathweft's own allow rule `Pathweft Protect a<app> <dir>`, kept in `rules`
//! with origin `allow:<app>`; Block removes it before adding the block.

use rusqlite::{Connection, OptionalExtension};
use serde_json::{json, Value};
use std::path::{Path, PathBuf};

pub const NETSH: &str = r"C:\Windows\System32\netsh.exe";
pub const POWERSHELL: &str = r"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe";
pub const CALLER_REFUSED: &str = "Protect changes are accepted only from the installed Pathweft";
const CREATE_NO_WINDOW: u32 = 0x0800_0000;
/// Blocking these would cut Windows, Tailscale or Pathweft itself off.
const NEVER_BLOCK: [&str; 7] = ["svchost.exe", "lsass.exe", "services.exe", "tailscaled.exe", "tailscale-ipn.exe", "pathweft-netd.exe", "pathweft.exe"];

/// Runs one program with an exact argument string and returns its exit code.
/// Tests substitute a recorder.
pub trait Runner {
    fn run(&self, exe: &str, args: &str) -> Result<i32, String>;
    /// Long Protect jobs (migration, folder sync) run on a thread of their own.
    fn background(&self) -> bool {
        false
    }
}

/// The real runner: no console window, output discarded.
pub struct SystemRunner;

impl Runner for SystemRunner {
    fn run(&self, exe: &str, args: &str) -> Result<i32, String> {
        use std::os::windows::process::CommandExt;
        let out = std::process::Command::new(exe)
            .raw_arg(args)
            .creation_flags(CREATE_NO_WINDOW)
            .stdin(std::process::Stdio::null())
            .output()
            .map_err(|e| format!("{exe}: {e}"))?;
        Ok(out.status.code().unwrap_or(-1))
    }
    fn background(&self) -> bool {
        true
    }
}

pub fn rule_name(app: i64, dir: &str) -> String {
    format!("Pathweft Protect {app} {dir}")
}

fn yes_no(on: bool) -> &'static str {
    if on {
        "yes"
    } else {
        "no"
    }
}

fn add_args(rule: &str, dir: &str, path: &str, enable: bool) -> String {
    format!(r#"advfirewall firewall add rule name="{rule}" dir={dir} action=block program="{path}" enable={} description="Blocked in Pathweft Protect""#, yes_no(enable))
}

fn allow_args(rule: &str, dir: &str, path: &str) -> String {
    format!(r#"advfirewall firewall add rule name="{rule}" dir={dir} action=allow program="{path}" enable=yes description="Allowed in Pathweft Protect""#)
}

pub fn allow_name(app: i64, dir: &str) -> String {
    format!("Pathweft Protect a{app} {dir}")
}

fn delete_args(rule: &str) -> String {
    format!(r#"advfirewall firewall delete rule name="{rule}""#)
}

fn set_args(rule: &str, on: bool) -> String {
    format!(r#"advfirewall firewall set rule name="{rule}" new enable={}"#, yes_no(on))
}

fn show_args(rule: &str) -> String {
    format!(r#"advfirewall firewall show rule name="{rule}""#)
}

fn present(runner: &dyn Runner, rule: &str) -> bool {
    matches!(runner.run(NETSH, &show_args(rule)), Ok(0))
}

/// A program path that can go between netsh's quotes unchanged.
pub fn check_path(path: &str) -> Result<(), String> {
    if path.trim().is_empty() {
        return Err("the app has no program path".into());
    }
    if path.contains('"') || path.chars().any(char::is_control) {
        return Err("the app's path contains a quote or control character and cannot be used in a firewall rule".into());
    }
    Ok(())
}

fn file_name(path: &str) -> &str {
    path.rsplit(['\\', '/']).next().unwrap_or(path)
}

pub fn never_block(path: &str) -> bool {
    let name = file_name(path).to_lowercase();
    NEVER_BLOCK.contains(&name.as_str())
}

fn plain(p: &str) -> &str {
    match p.strip_prefix(r"\\?\") {
        Some(rest) if !rest.starts_with(r"UNC\") => rest,
        _ => p,
    }
}

/// Case-insensitive path equality, ignoring a local `\\?\` prefix and `/`.
pub fn same_path(a: &str, b: &str) -> bool {
    let f = |p: &str| plain(p).replace('/', "\\").trim_end_matches('\\').to_lowercase();
    f(a) == f(b)
}

/// `<install>\Pathweft.exe` for a service exe at `<install>\services\network\pathweft-netd.exe`.
pub fn installed_pathweft(service_exe: &Path) -> Option<PathBuf> {
    Some(service_exe.parent()?.parent()?.parent()?.join("Pathweft.exe"))
}

fn err(e: rusqlite::Error) -> String {
    e.to_string()
}

pub fn protect_on(conn: &Connection) -> bool {
    conn.query_row("SELECT value FROM meta WHERE key='protect_on'", [], |r| r.get::<_, String>(0)).optional().ok().flatten().map(|v| v != "0").unwrap_or(true)
}

fn stored(conn: &Connection) -> Result<Vec<(i64, String, String, String)>, String> {
    let mut st = conn.prepare("SELECT app, dir, path, rule FROM protect ORDER BY app, dir").map_err(err)?;
    let v: Vec<(i64, String, String, String)> = st.query_map([], |r| Ok((r.get(0)?, r.get(1)?, r.get(2)?, r.get(3)?))).map_err(err)?.collect::<Result<_, _>>().map_err(err)?;
    Ok(v)
}

/// `protect_list`: stored rules with a firewall readback each.
pub fn list(conn: &Connection, runner: &dyn Runner) -> Result<Value, String> {
    let rules: Vec<Value> = stored(conn)?
        .into_iter()
        .map(|(app, dir, path, rule)| {
            let present = present(runner, &rule);
            json!({"app": app, "dir": dir, "path": path, "rule": rule, "present": present})
        })
        .collect();
    let (folders, extra) = crate::folders::list(conn)?;
    Ok(json!({"on": protect_on(conn), "rules": rules, "extra": extra, "folders": folders}))
}

/// `protect_set(app, dir, block)` on a writable connection.
pub fn set(conn: &Connection, runner: &dyn Runner, app: i64, dir: &str, block: bool, now: i64) -> Result<Value, String> {
    change(conn, runner, app, dir, block, false, now)
}

/// The program path of an ordinary app, for a firewall rule.
fn program(conn: &Connection, app: i64, verb: &str) -> Result<String, String> {
    let found: Option<(String, Option<String>)> = conn.query_row("SELECT kind, path FROM apps WHERE id=?1", [app], |r| Ok((r.get(0)?, r.get(1)?))).optional().map_err(err)?;
    let Some((kind, path)) = found else {
        return Err(format!("unknown app {app}"));
    };
    if kind != "app" {
        return Err(format!("only ordinary apps can be {verb}; app {app} is of kind {kind}"));
    }
    let path = path.ok_or_else(|| format!("app {app} has no program path to {}", if verb == "blocked" { "block" } else { "allow" }))?;
    check_path(&path)?;
    Ok(path)
}

/// Removes Pathweft's allow rule for the app and direction, when it has one.
pub(crate) fn remove_allow(conn: &Connection, runner: &dyn Runner, app: i64, dir: &str) -> Result<(), String> {
    let rule = allow_name(app, dir);
    let known: Option<i64> = conn.query_row("SELECT id FROM rules WHERE rule=?1", [&rule], |r| r.get(0)).optional().map_err(err)?;
    if known.is_none() {
        return Ok(());
    }
    let _ = runner.run(NETSH, &delete_args(&rule))?;
    if present(runner, &rule) {
        return Err(format!("the firewall rule {rule} is still present after deleting it"));
    }
    conn.execute("DELETE FROM rules WHERE rule=?1", [&rule]).map_err(err)?;
    Ok(())
}

/// NET-76: Pathweft's allow rule, added after its block is gone; read back like a block.
fn add_allow(conn: &Connection, runner: &dyn Runner, app: i64, dir: &str, now: i64) -> Result<Value, String> {
    let path = program(conn, app, "allowed")?;
    let rule = allow_name(app, dir);
    let _ = runner.run(NETSH, &delete_args(&rule))?;
    let code = runner.run(NETSH, &allow_args(&rule, dir, &path))?;
    if code != 0 {
        return Err(format!("netsh could not add the firewall rule {rule} (exit {code})"));
    }
    if !present(runner, &rule) {
        let _ = runner.run(NETSH, &delete_args(&rule));
        return Err(format!("the firewall rule {rule} was not found after adding it; removed it again"));
    }
    conn.execute(
        "INSERT OR REPLACE INTO rules(rule, path, dir, action, profiles, origin, created) VALUES(?1, ?2, ?3, 'allow', 7, ?4, ?5)",
        rusqlite::params![rule, path, dir, format!("allow:{app}"), now],
    )
    .map_err(err)?;
    Ok(json!({"app": app, "dir": dir, "rule": rule, "path": path, "blocked": false, "allowed": true}))
}

/// `protect_set(app, dir, block, allow)`: block adds Pathweft's block (removing its allow first);
/// unblock removes the block and, with `allow`, adds Pathweft's allow rule (NET-76).
pub fn change(conn: &Connection, runner: &dyn Runner, app: i64, dir: &str, block: bool, allow: bool, now: i64) -> Result<Value, String> {
    if dir != "in" && dir != "out" {
        return Err("dir must be \"in\" or \"out\"".into());
    }
    let rule = rule_name(app, dir);
    if !block {
        let _ = runner.run(NETSH, &delete_args(&rule))?;
        match runner.run(NETSH, &show_args(&rule))? {
            0 => return Err(format!("the firewall rule {rule} is still present after deleting it")),
            1 => (), // netsh reports no match with exit 1
            code => return Err(format!("could not confirm deletion of {rule} (netsh exit {code})")),
        }
        conn.execute("DELETE FROM protect WHERE app=?1 AND dir=?2", rusqlite::params![app, dir]).map_err(err)?;
        if allow {
            return add_allow(conn, runner, app, dir, now);
        }
        return Ok(json!({"app": app, "dir": dir, "rule": rule, "blocked": false}));
    }
    let path = program(conn, app, "blocked")?;
    if never_block(&path) {
        return Err(format!("{} is never blocked: Windows, Tailscale or Pathweft depend on it", file_name(&path)));
    }
    remove_allow(conn, runner, app, dir)?;
    let on = protect_on(conn);
    // netsh allows several rules with one name; start from none.
    let _ = runner.run(NETSH, &delete_args(&rule))?;
    let code = runner.run(NETSH, &add_args(&rule, dir, &path, on))?;
    if code != 0 {
        return Err(format!("netsh could not add the firewall rule {rule} (exit {code})"));
    }
    if !present(runner, &rule) {
        let _ = runner.run(NETSH, &delete_args(&rule));
        return Err(format!("the firewall rule {rule} was not found after adding it; removed it again"));
    }
    conn.execute(
        "INSERT OR REPLACE INTO protect(app, dir, path, rule, created) VALUES(?1, ?2, ?3, ?4, ?5)",
        rusqlite::params![app, dir, path, rule, now],
    )
    .map_err(err)?;
    Ok(json!({"app": app, "dir": dir, "rule": rule, "path": path, "blocked": true, "enabled": on}))
}

/// `protect_enable(on)`: the switch, applied to every stored rule.
pub fn enable(conn: &Connection, runner: &dyn Runner, on: bool) -> Result<Value, String> {
    conn.execute("INSERT OR REPLACE INTO meta(key, value) VALUES('protect_on', ?1)", [if on { "1" } else { "0" }]).map_err(err)?;
    let rules = stored(conn)?;
    let extra = crate::folders::block_rules(conn)?;
    let mut failures = Vec::new();
    let mut apply = |rule: &str, app: Value, dir: Value| {
        let r = runner.run(NETSH, &set_args(rule, on));
        if !matches!(r, Ok(0)) {
            let why = match r {
                Ok(code) => format!("netsh exit {code}"),
                Err(e) => e,
            };
            failures.push(json!({"app": app, "dir": dir, "rule": rule, "error": why}));
        }
    };
    for (app, dir, _, rule) in &rules {
        apply(rule.as_str(), json!(app), json!(dir));
    }
    for rule in &extra {
        apply(rule.as_str(), Value::Null, Value::Null);
    }
    Ok(json!({"on": on, "rules": rules.len() + extra.len(), "failures": failures}))
}

pub const ORPHAN_SWEEP: &str = "-NoProfile -NonInteractive -Command \"Get-NetFirewallRule -DisplayName 'Pathweft Protect *' -ErrorAction SilentlyContinue | Remove-NetFirewallRule\"";

/// Deletes every stored rule, sweeps orphans by display name and clears the
/// table. `conn` is None when there is no store.
pub fn reset(conn: Option<&Connection>, runner: &dyn Runner) -> Value {
    let mut deleted = 0;
    let mut failed = Vec::new();
    let mut table_error = None;
    if let Some(conn) = conn {
        let extra = crate::folders::all_rules(conn).unwrap_or_default();
        match stored(conn) {
            Ok(rules) => {
                for rule in rules.into_iter().map(|r| r.3).chain(extra) {
                    match runner.run(NETSH, &delete_args(&rule)) {
                        Ok(0) => deleted += 1,
                        Ok(code) => failed.push(json!({"rule": rule, "error": format!("netsh exit {code}")})),
                        Err(e) => failed.push(json!({"rule": rule, "error": e})),
                    }
                }
                if let Err(e) = conn.execute("DELETE FROM protect", []) {
                    table_error = Some(e.to_string());
                }
                // A store from before 1.1.150 has no such tables.
                let _ = conn.execute_batch("DELETE FROM rules; DELETE FROM folders;");
                // One from before NET-98 has no modes.
                let _ = conn.execute_batch("DELETE FROM asks; DELETE FROM meta WHERE key = 'protect_mode';");
            }
            Err(e) => table_error = Some(e),
        }
    }
    let sweep = match runner.run(POWERSHELL, ORPHAN_SWEEP) {
        Ok(code) => json!({"exit": code}),
        Err(e) => json!({"error": e}),
    };
    json!({"deleted": deleted, "failed": failed, "orphan_sweep": sweep, "table_error": table_error})
}

/// `protect-reset` and uninstall: resets against the service's own store.
pub fn reset_installed() -> Value {
    let path = crate::config::store_path(&crate::config::data_dir());
    let conn = if path.exists() {
        crate::store::open_write(&path).ok()
    } else {
        None
    };
    let mut v = reset(conn.as_ref(), &SystemRunner);
    v["store"] = json!(path.display().to_string());
    v
}

#[cfg(test)]
pub mod tests {
    use super::*;
    use crate::store::{AppRecord, Store};
    use std::cell::RefCell;
    use std::collections::VecDeque;

    /// Records `exe args` lines; answers queued exit codes, then 0.
    #[derive(Default)]
    pub struct Fake {
        pub calls: RefCell<Vec<String>>,
        pub codes: RefCell<VecDeque<i32>>,
    }

    impl Runner for Fake {
        fn run(&self, exe: &str, args: &str) -> Result<i32, String> {
            self.calls.borrow_mut().push(format!("{exe} {args}"));
            Ok(self.codes.borrow_mut().pop_front().unwrap_or(0))
        }
    }

    fn setup(name: &str) -> (Store, i64, i64, i64) {
        let dir = std::env::temp_dir().join(format!("pathweft-network-protect-{}-{name}", std::process::id()));
        let _ = std::fs::remove_dir_all(&dir);
        std::fs::create_dir_all(&dir).unwrap();
        let mut s = Store::open(&dir.join("network.db")).unwrap();
        let rec = |key: &str, kind: &str, path: Option<&str>| AppRecord { key: key.into(), kind: kind.into(), name: key.into(), path: path.map(Into::into), ..Default::default() };
        let (a, _) = s.app(&rec("path:c:\\tools\\curl.exe", "app", Some(r"C:\Tools\curl.exe")), 0).unwrap();
        let (sv, _) = s.app(&rec("path:c:\\windows\\system32\\svchost.exe", "app", Some(r"C:\Windows\System32\svchost.exe")), 0).unwrap();
        let (svc, _) = s.app(&rec("service:dnscache", "service", Some(r"C:\Windows\System32\svchost.exe")), 0).unwrap();
        (s, a, sv, svc)
    }

    fn netsh(args: String) -> String {
        format!("{NETSH} {args}")
    }

    fn add_curl_out(a: i64) -> String {
        netsh(add_args(&rule_name(a, "out"), "out", r"C:\Tools\curl.exe", true))
    }

    #[test]
    fn set_adds_reads_back_and_records() {
        let (s, a, _, _) = setup("set");
        let f = Fake::default();
        let r = set(&s.conn, &f, a, "out", true, 100).unwrap();
        assert_eq!(r["blocked"], true);
        assert_eq!(
            *f.calls.borrow(),
            vec![
                netsh(delete_args(&rule_name(a, "out"))),
                add_curl_out(a),
                netsh(show_args(&rule_name(a, "out"))),
            ]
        );
        let l = list(&s.conn, &f).unwrap();
        assert_eq!(l["on"], true);
        assert_eq!(l["rules"][0]["rule"], rule_name(a, "out"));
        assert_eq!(l["rules"][0]["present"], true);
        f.calls.borrow_mut().clear();
        // delete ok, readback finds nothing.
        f.codes.borrow_mut().extend([0, 1]);
        set(&s.conn, &f, a, "out", false, 101).unwrap();
        assert_eq!(f.calls.borrow()[0], netsh(delete_args(&rule_name(a, "out"))));
        assert_eq!(list(&s.conn, &f).unwrap()["rules"].as_array().unwrap().len(), 0);
    }

    #[test]
    fn allow_adds_pathweft_allow_rule_and_block_replaces_it() {
        let (s, a, _, svc) = setup("allow");
        let f = Fake::default();
        // delete ok, the block reads back gone, then the allow: delete, add, read back.
        f.codes.borrow_mut().extend([0, 1]);
        let r = change(&s.conn, &f, a, "in", false, true, 100).unwrap();
        assert_eq!(r["allowed"], true, "{r}");
        let allow = allow_name(a, "in");
        assert_eq!(
            *f.calls.borrow(),
            vec![
                netsh(delete_args(&rule_name(a, "in"))),
                // The block is gone (show fails), then the allow is added and read back.
                netsh(show_args(&rule_name(a, "in"))),
                netsh(delete_args(&allow)),
                netsh(allow_args(&allow, "in", r"C:\Tools\curl.exe")),
                netsh(show_args(&allow)),
            ]
        );
        assert!(f.calls.borrow()[3].contains("action=allow") && f.calls.borrow()[3].contains("Allowed in Pathweft Protect"));
        let l = list(&s.conn, &f).unwrap();
        assert_eq!(l["extra"][0]["rule"], allow);
        assert_eq!(l["extra"][0]["action"], "allow");
        assert_eq!(l["extra"][0]["origin"], format!("allow:{a}"));
        // Protect's switch never touches an allow rule.
        f.calls.borrow_mut().clear();
        enable(&s.conn, &f, false).unwrap();
        assert!(f.calls.borrow().iter().all(|c| !c.contains(&allow)));
        // Block removes Pathweft's allow first, then adds the block.
        f.calls.borrow_mut().clear();
        f.codes.borrow_mut().extend([0, 1]);
        change(&s.conn, &f, a, "in", true, false, 101).unwrap();
        assert_eq!(f.calls.borrow()[0], netsh(delete_args(&allow)));
        assert_eq!(f.calls.borrow()[1], netsh(show_args(&allow)));
        let n: i64 = s.conn.query_row("SELECT COUNT(*) FROM rules WHERE origin LIKE 'allow:%'", [], |r| r.get(0)).unwrap();
        assert_eq!(n, 0);
        // A service has no program of its own to allow; reset sweeps the allow rules with the rest.
        f.codes.borrow_mut().extend([0, 1]);
        assert!(change(&s.conn, &f, svc, "in", false, true, 0).unwrap_err().contains("kind service"));
        f.codes.borrow_mut().clear();
        f.codes.borrow_mut().extend([0, 1]);
        change(&s.conn, &f, a, "out", false, true, 102).unwrap();
        f.calls.borrow_mut().clear();
        reset(Some(&s.conn), &f);
        assert!(f.calls.borrow().iter().any(|c| *c == netsh(delete_args(&allow_name(a, "out")))));
    }

    #[test]
    fn readback_failure_deletes_the_rule_and_records_nothing() {
        let (s, a, _, _) = setup("readback");
        let f = Fake::default();
        // pre-delete, add ok, show fails, delete.
        f.codes.borrow_mut().extend([1, 0, 1, 0]);
        assert!(set(&s.conn, &f, a, "out", true, 100).is_err());
        let calls = f.calls.borrow();
        assert_eq!(calls.len(), 4);
        assert_eq!(calls[1], add_curl_out(a));
        assert_eq!(calls[3], netsh(delete_args(&rule_name(a, "out"))));
        let n: i64 = s.conn.query_row("SELECT COUNT(*) FROM protect", [], |r| r.get(0)).unwrap();
        assert_eq!(n, 0);
    }

    #[test]
    fn never_block_and_non_apps_are_refused_without_netsh() {
        let (s, _, sv, svc) = setup("never");
        let f = Fake::default();
        assert!(set(&s.conn, &f, sv, "in", true, 0).unwrap_err().contains("never blocked"));
        assert!(set(&s.conn, &f, svc, "in", true, 0).unwrap_err().contains("kind service"));
        assert!(set(&s.conn, &f, 999, "in", true, 0).is_err());
        assert!(set(&s.conn, &f, sv, "both", true, 0).is_err());
        assert!(f.calls.borrow().is_empty());
        assert!(never_block(r"C:\Program Files\Tailscale\TAILSCALED.EXE"));
        assert!(never_block(r"C:\Program Files\Pathweft\Pathweft.exe"));
        assert!(!never_block(r"C:\Tools\curl.exe"));
    }

    #[test]
    fn rule_arguments_keep_netsh_syntax() {
        assert_eq!(rule_name(7, "out"), "Pathweft Protect 7 out");
        assert_eq!(
            add_args("Pathweft Protect 7 out", "out", r"C:\Tools\curl.exe", true),
            r#"advfirewall firewall add rule name="Pathweft Protect 7 out" dir=out action=block program="C:\Tools\curl.exe" enable=yes description="Blocked in Pathweft Protect""#
        );
        assert_eq!(set_args("Pathweft Protect 7 in", false), r#"advfirewall firewall set rule name="Pathweft Protect 7 in" new enable=no"#);
    }

    #[test]
    fn paths_with_quotes_or_control_characters_are_rejected() {
        assert!(check_path(r"C:\Tools\curl.exe").is_ok());
        assert!(check_path(r#"C:\x" dir=in action=allow ".exe"#).is_err());
        assert!(check_path("C:\\a\nb.exe").is_err());
        assert!(check_path("  ").is_err());
    }

    #[test]
    fn enable_sets_meta_and_every_rule_and_reports_failures() {
        let (s, a, _, _) = setup("enable");
        let f = Fake::default();
        set(&s.conn, &f, a, "in", true, 0).unwrap();
        set(&s.conn, &f, a, "out", true, 0).unwrap();
        f.calls.borrow_mut().clear();
        f.codes.borrow_mut().extend([0, 1]);
        let r = enable(&s.conn, &f, false).unwrap();
        assert_eq!(r["rules"], 2);
        assert_eq!(r["failures"].as_array().unwrap().len(), 1);
        assert_eq!(r["failures"][0]["rule"], rule_name(a, "out"));
        assert_eq!(f.calls.borrow()[0], netsh(set_args(&rule_name(a, "in"), false)));
        assert!(!protect_on(&s.conn));
        // New rules follow the switch.
        f.calls.borrow_mut().clear();
        set(&s.conn, &f, a, "out", true, 0).unwrap();
        assert!(f.calls.borrow()[1].contains("enable=no description="));
    }

    #[test]
    fn reset_deletes_stored_rules_sweeps_orphans_and_clears() {
        let (s, a, _, _) = setup("reset");
        let f = Fake::default();
        set(&s.conn, &f, a, "in", true, 0).unwrap();
        f.calls.borrow_mut().clear();
        let r = reset(Some(&s.conn), &f);
        assert_eq!(r["deleted"], 1);
        let calls = f.calls.borrow();
        assert_eq!(calls[1], format!("{POWERSHELL} {ORPHAN_SWEEP}"));
        let n: i64 = s.conn.query_row("SELECT COUNT(*) FROM protect", [], |r| r.get(0)).unwrap();
        assert_eq!(n, 0);
    }

    #[test]
    fn caller_path_compares_the_install_root_without_case() {
        let exe = Path::new(r"C:\Program Files\Pathweft\services\network\pathweft-netd.exe");
        let want = installed_pathweft(exe).unwrap();
        assert_eq!(want, PathBuf::from(r"C:\Program Files\Pathweft\Pathweft.exe"));
        let want = want.to_string_lossy();
        assert!(same_path(r"c:\program files\pathweft\PATHWEFT.EXE", &want));
        assert!(same_path(r"\\?\C:\Program Files\Pathweft\Pathweft.exe", &want));
        assert!(!same_path(r"C:\Users\x\Pathweft.exe", &want));
        assert!(!same_path(r"C:\Program Files\Pathweft\services\Pathweft.exe", &want));
    }
}
