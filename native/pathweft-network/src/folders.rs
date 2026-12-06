//! Folder blocks (NET-24, docs/NETWORK-MONITOR.md section 3b): every program
//! under a blocked folder gets a Pathweft block rule (`Pathweft Protect
//! f<folder> <n> <dir>`, recorded in `rules` with origin `folder:<id>`).
//! A sync adds rules for programs that appeared and removes those of programs
//! that are gone; it runs after each change and every ten minutes.

use crate::protect::{self, Runner, NETSH};
use rusqlite::{Connection, OptionalExtension};
use serde_json::{json, Value};
use std::path::Path;
use std::sync::Mutex;

/// Programs looked at per folder.
pub const MAX_EXES: usize = 5_000;
pub const SYNC_EVERY_S: u64 = 600;
const REPARSE_POINT: u32 = 0x400;

/// One sync at a time (pipe requests and the service's timer).
static SYNC: Mutex<()> = Mutex::new(());

fn err(e: rusqlite::Error) -> String {
    e.to_string()
}

fn dirs(dir: &str) -> &'static [&'static str] {
    match dir {
        "in" => &["in"],
        "out" => &["out"],
        _ => &["in", "out"],
    }
}

fn under(path: &str, root: &str) -> bool {
    let root = root.trim_end_matches('\\');
    protect::same_path(path, root) || path.to_lowercase().starts_with(&format!("{}\\", root.to_lowercase()))
}

/// An absolute local folder that exists and is neither Windows nor Pathweft.
pub fn check_folder(path: &str, pathweft_root: Option<&Path>) -> Result<String, String> {
    protect::check_path(path)?;
    let p = path.trim().replace('/', "\\");
    let b = p.as_bytes();
    if b.len() < 3 || !b[0].is_ascii_alphabetic() || b[1] != b':' || b[2] != b'\\' {
        return Err("the folder must be a full path on a drive, like D:\\Apps".into());
    }
    if !Path::new(&p).is_dir() {
        return Err("the folder does not exist".into());
    }
    let windows = std::env::var("SystemRoot").unwrap_or_else(|_| r"C:\Windows".into());
    if under(&p, &windows) {
        return Err("the Windows folder cannot be blocked".into());
    }
    if p.trim_end_matches('\\').len() <= 2 {
        return Err("a whole drive cannot be blocked".into());
    }
    if let Some(root) = pathweft_root {
        let root = root.to_string_lossy();
        if under(&p, &root) || under(&root, &p) {
            return Err("Pathweft's own folder cannot be blocked".into());
        }
    }
    Ok(p.trim_end_matches('\\').to_string())
}

/// `*.exe` under `root`, without following links or junctions.
pub fn exes(root: &Path) -> Vec<String> {
    use std::os::windows::fs::MetadataExt;
    let mut out = Vec::new();
    let mut stack = vec![root.to_path_buf()];
    while let Some(d) = stack.pop() {
        let Ok(rd) = std::fs::read_dir(&d) else { continue };
        for e in rd.flatten() {
            let Ok(m) = std::fs::symlink_metadata(e.path()) else { continue };
            if m.file_attributes() & REPARSE_POINT != 0 {
                continue;
            }
            if m.is_dir() {
                stack.push(e.path());
            } else if e.path().extension().is_some_and(|x| x.eq_ignore_ascii_case("exe")) {
                let s = e.path().to_string_lossy().into_owned();
                if protect::check_path(&s).is_ok() && !protect::never_block(&s) {
                    out.push(s);
                }
                if out.len() >= MAX_EXES {
                    return out;
                }
            }
        }
    }
    out.sort();
    out
}

fn add_args(rule: &str, dir: &str, path: &str, enable: bool) -> String {
    format!(
        r#"advfirewall firewall add rule name="{rule}" dir={dir} action=block program="{path}" enable={} description="Folder blocked in Pathweft Protect""#,
        if enable { "yes" } else { "no" }
    )
}

fn delete_args(rule: &str) -> String {
    format!(r#"advfirewall firewall delete rule name="{rule}""#)
}

/// Brings one folder's rules in line with the programs in it.
fn sync_folder(conn: &Connection, runner: &dyn Runner, id: i64, path: &str, dir: &str, on: bool, now: i64) -> Result<Value, String> {
    let origin = format!("folder:{id}");
    let mut have: Vec<(i64, String, String, String)> = {
        let mut q = conn.prepare("SELECT id, rule, path, dir FROM rules WHERE origin=?1").map_err(err)?;
        let v = q.query_map([&origin], |r| Ok((r.get(0)?, r.get(1)?, r.get(2)?, r.get(3)?))).map_err(err)?.collect::<Result<Vec<_>, _>>().map_err(err)?;
        v
    };
    let found = exes(Path::new(path));
    let (mut added, mut removed, mut failures) = (0, 0, Vec::new());
    // Programs that are gone, or a direction no longer blocked.
    for (rid, rule, p, d) in have.clone() {
        if !found.iter().any(|f| protect::same_path(f, &p)) || !dirs(dir).contains(&d.as_str()) {
            match runner.run(NETSH, &delete_args(&rule)) {
                Ok(_) => {
                    conn.execute("DELETE FROM rules WHERE id=?1", [rid]).map_err(err)?;
                    have.retain(|h| h.0 != rid);
                    removed += 1;
                }
                Err(e) => failures.push(json!({"rule": rule, "error": e})),
            }
        }
    }
    for exe in &found {
        for d in dirs(dir) {
            if have.iter().any(|h| protect::same_path(&h.2, exe) && h.3 == *d) {
                continue;
            }
            conn.execute(
                "INSERT INTO rules(rule, path, dir, action, profiles, origin, created) VALUES(?1, ?2, ?3, 'block', 7, ?4, ?5)",
                rusqlite::params![format!("pending {origin} {exe} {d}"), exe, d, origin, now],
            )
            .map_err(err)?;
            let rid = conn.last_insert_rowid();
            let rule = format!("Pathweft Protect f{id} {rid} {d}");
            let _ = runner.run(NETSH, &delete_args(&rule));
            match runner.run(NETSH, &add_args(&rule, d, exe, on)) {
                Ok(0) => {
                    conn.execute("UPDATE rules SET rule=?1 WHERE id=?2", rusqlite::params![rule, rid]).map_err(err)?;
                    added += 1;
                }
                r => {
                    conn.execute("DELETE FROM rules WHERE id=?1", [rid]).map_err(err)?;
                    let why = match r {
                        Ok(c) => format!("netsh exit {c}"),
                        Err(e) => e,
                    };
                    failures.push(json!({"path": exe, "dir": d, "error": why}));
                }
            }
        }
    }
    Ok(json!({"folder": id, "programs": found.len(), "added": added, "removed": removed, "failures": failures}))
}

/// Syncs every blocked folder.
pub fn sync(conn: &Connection, runner: &dyn Runner, now: i64) -> Result<Value, String> {
    let _g = SYNC.lock().unwrap_or_else(|e| e.into_inner());
    let on = protect::protect_on(conn);
    let list: Vec<(i64, String, String)> = {
        let mut q = conn.prepare("SELECT id, path, dir FROM folders ORDER BY id").map_err(err)?;
        let v = q.query_map([], |r| Ok((r.get(0)?, r.get(1)?, r.get(2)?))).map_err(err)?.collect::<Result<Vec<_>, _>>().map_err(err)?;
        v
    };
    let mut out = Vec::new();
    for (id, path, dir) in list {
        out.push(sync_folder(conn, runner, id, &path, &dir, on, now)?);
    }
    Ok(json!({"folders": out}))
}

fn remove_rules(conn: &Connection, runner: &dyn Runner, origin: &str) -> Result<usize, String> {
    let rules: Vec<(i64, String)> = {
        let mut q = conn.prepare("SELECT id, rule FROM rules WHERE origin=?1").map_err(err)?;
        let v = q.query_map([origin], |r| Ok((r.get(0)?, r.get(1)?))).map_err(err)?.collect::<Result<Vec<_>, _>>().map_err(err)?;
        v
    };
    for (rid, rule) in &rules {
        runner.run(NETSH, &delete_args(rule))?;
        conn.execute("DELETE FROM rules WHERE id=?1", [rid]).map_err(err)?;
    }
    Ok(rules.len())
}

/// `protect_folder {path, dir, block}`: records or forgets the folder, then
/// syncs (in the background in the service).
pub fn change(conn: &Connection, store: &Path, runner: &dyn Runner, req: &Value, pathweft_root: Option<&Path>, now: i64) -> Result<Value, String> {
    let path = req.get("path").and_then(Value::as_str).ok_or("path is required")?;
    let block = req.get("block").and_then(Value::as_bool).ok_or("block: true or false is required")?;
    if !block {
        let _g = SYNC.lock().unwrap_or_else(|e| e.into_inner());
        let id: Option<i64> = conn
            .query_row("SELECT id FROM folders WHERE lower(path)=lower(?1)", [path.trim().trim_end_matches('\\')], |r| r.get(0))
            .optional()
            .map_err(err)?;
        let Some(id) = id else {
            return Err("that folder is not blocked".into());
        };
        let n = remove_rules(conn, runner, &format!("folder:{id}"))?;
        conn.execute("DELETE FROM folders WHERE id=?1", [id]).map_err(err)?;
        return Ok(json!({"folder": id, "blocked": false, "removed": n}));
    }
    let dir = req.get("dir").and_then(Value::as_str).filter(|d| ["in", "out", "both"].contains(d)).ok_or("dir must be \"in\", \"out\" or \"both\"")?;
    let path = check_folder(path, pathweft_root)?;
    conn.execute(
        "INSERT INTO folders(path, dir, created) VALUES(?1, ?2, ?3) ON CONFLICT(path) DO UPDATE SET dir=excluded.dir",
        rusqlite::params![path, dir, now],
    )
    .map_err(err)?;
    let id: i64 = conn.query_row("SELECT id FROM folders WHERE path=?1", [&path], |r| r.get(0)).map_err(err)?;
    if runner.background() {
        let store = store.to_path_buf();
        std::thread::Builder::new()
            .name("folder-sync".into())
            .spawn(move || match crate::store::open_write(&store).and_then(|c| sync(&c, &protect::SystemRunner, crate::timeutil::now_unix())) {
                Ok(_) => {}
                Err(e) => crate::log::warning!("folder sync: {e}"),
            })
            .map_err(|e| e.to_string())?;
        return Ok(json!({"folder": id, "path": path, "dir": dir, "blocked": true, "syncing": true}));
    }
    let r = sync(conn, runner, now)?;
    Ok(json!({"folder": id, "path": path, "dir": dir, "blocked": true, "syncing": false, "sync": r}))
}

/// Folders and the extra rules (migration and folder origins) for `protect_list`.
pub fn list(conn: &Connection) -> Result<(Value, Value), String> {
    let mut q = conn.prepare("SELECT f.id, f.path, f.dir, (SELECT COUNT(*) FROM rules r WHERE r.origin = 'folder:' || f.id) FROM folders f ORDER BY f.path").map_err(err)?;
    let folders: Vec<Value> = q
        .query_map([], |r| Ok(json!({"id": r.get::<_, i64>(0)?, "path": r.get::<_, String>(1)?, "dir": r.get::<_, String>(2)?, "rules": r.get::<_, i64>(3)?})))
        .map_err(err)?
        .collect::<Result<_, _>>()
        .map_err(err)?;
    let mut q = conn.prepare("SELECT id, rule, path, dir, action, profiles, origin FROM rules WHERE rule LIKE 'Pathweft Protect %' ORDER BY id").map_err(err)?;
    let extra: Vec<Value> = q
        .query_map([], |r| {
            Ok(json!({"id": r.get::<_, i64>(0)?, "rule": r.get::<_, String>(1)?, "path": r.get::<_, String>(2)?, "dir": r.get::<_, String>(3)?,
                "action": r.get::<_, String>(4)?, "profiles": r.get::<_, i64>(5)?, "origin": r.get::<_, String>(6)?}))
        })
        .map_err(err)?
        .collect::<Result<_, _>>()
        .map_err(err)?;
    Ok((json!(folders), json!(extra)))
}

/// `protect_rule_remove {rule}`: one migration rule, by its name.
pub fn remove_rule(conn: &Connection, runner: &dyn Runner, req: &Value) -> Result<Value, String> {
    let rule = req.get("rule").and_then(Value::as_str).ok_or("rule is required")?;
    let id: Option<i64> = conn.query_row("SELECT id FROM rules WHERE rule=?1 AND origin LIKE 'migration:%'", [rule], |r| r.get(0)).optional().map_err(err)?;
    let Some(id) = id else {
        return Err("only rules kept from GlassWire can be removed one by one".into());
    };
    runner.run(NETSH, &delete_args(rule))?;
    if matches!(runner.run(NETSH, &format!(r#"advfirewall firewall show rule name="{rule}""#)), Ok(0)) {
        return Err(format!("the firewall rule {rule} is still present after deleting it"));
    }
    conn.execute("DELETE FROM rules WHERE id=?1", [id]).map_err(err)?;
    Ok(json!({"rule": rule, "removed": true}))
}

/// Block rules of `rules` (`protect_enable`): their names. NET-56: the rules kept from GlassWire's
/// (origin `migration:<stamp>`) are not Protect's switch: they keep GlassWire's behaviour.
pub fn block_rules(conn: &Connection) -> Result<Vec<String>, String> {
    let mut q = conn.prepare("SELECT rule FROM rules WHERE action='block' AND rule LIKE 'Pathweft Protect %' AND origin NOT LIKE 'migration:%' ORDER BY id").map_err(err)?;
    let v = q.query_map([], |r| r.get(0)).map_err(err)?.collect::<Result<Vec<String>, _>>().map_err(err)?;
    Ok(v)
}

/// Every rule of `rules` (`reset`): their names.
pub fn all_rules(conn: &Connection) -> Result<Vec<String>, String> {
    let mut q = conn.prepare("SELECT rule FROM rules WHERE rule LIKE 'Pathweft Protect %' ORDER BY id").map_err(err)?;
    let v = q.query_map([], |r| r.get(0)).map_err(err)?.collect::<Result<Vec<String>, _>>().map_err(err)?;
    Ok(v)
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::protect::tests::Fake;
    use crate::store::Store;

    fn setup(name: &str) -> (Store, std::path::PathBuf) {
        let dir = std::env::temp_dir().join(format!("pathweft-network-folders-{}-{name}", std::process::id()));
        let _ = std::fs::remove_dir_all(&dir);
        std::fs::create_dir_all(dir.join("apps").join("sub")).unwrap();
        std::fs::write(dir.join("apps").join("a.exe"), b"").unwrap();
        std::fs::write(dir.join("apps").join("sub").join("B.EXE"), b"").unwrap();
        std::fs::write(dir.join("apps").join("readme.txt"), b"").unwrap();
        std::fs::write(dir.join("apps").join("svchost.exe"), b"").unwrap();
        (Store::open(&dir.join("network.db")).unwrap(), dir)
    }

    fn count(s: &Store, origin: &str) -> i64 {
        s.conn.query_row("SELECT COUNT(*) FROM rules WHERE origin=?1", [origin], |r| r.get(0)).unwrap()
    }

    #[test]
    fn the_protect_switch_leaves_the_kept_glasswire_rules_alone() {
        let (s, _) = setup("switch");
        s.conn.execute("INSERT INTO rules(rule, path, dir, action, profiles, origin, created) VALUES('Pathweft Protect f1 1 out', 'C:\\a.exe', 'out', 'block', 7, 'folder:1', 1)", []).unwrap();
        s.conn.execute("INSERT INTO rules(rule, path, dir, action, profiles, origin, created) VALUES('Pathweft Protect m5-1 out', 'C:\\b.exe', 'out', 'block', 7, 'migration:5', 5)", []).unwrap();
        assert_eq!(block_rules(&s.conn).unwrap(), vec!["Pathweft Protect f1 1 out".to_string()]);
        assert_eq!(all_rules(&s.conn).unwrap().len(), 2);
    }

    #[test]
    fn folder_checks_refuse_windows_pathweft_drives_and_relative_paths() {
        let (_, dir) = setup("check");
        let apps = dir.join("apps").to_string_lossy().into_owned();
        assert_eq!(check_folder(&format!("{apps}\\"), None).unwrap(), apps);
        assert!(check_folder(r"apps\sub", None).is_err());
        assert!(check_folder(r"C:\Windows\System32", None).unwrap_err().contains("Windows"));
        assert!(check_folder(r"C:\", None).is_err());
        assert!(check_folder(&format!("{apps}\\missing"), None).unwrap_err().contains("does not exist"));
        assert!(check_folder(&apps, Some(&dir.join("apps").join("sub"))).unwrap_err().contains("Pathweft"));
        assert!(check_folder(&format!("{apps}\\sub"), Some(&dir.join("apps"))).unwrap_err().contains("Pathweft"));
    }

    #[test]
    fn block_folder_adds_a_rule_per_program_and_sync_follows_changes() {
        let (s, dir) = setup("sync");
        let f = Fake::default();
        let apps = dir.join("apps").to_string_lossy().into_owned();
        let r = change(&s.conn, &dir.join("network.db"), &f, &json!({"path": apps, "dir": "both", "block": true}), None, 10).unwrap();
        assert_eq!(r["blocked"], true);
        assert_eq!(r["sync"]["folders"][0]["programs"], 2, "svchost.exe is never blocked: {r}");
        assert_eq!(r["sync"]["folders"][0]["added"], 4);
        let id = r["folder"].as_i64().unwrap();
        let origin = format!("folder:{id}");
        assert_eq!(count(&s, &origin), 4);
        assert!(f.calls.borrow().iter().any(|c| c.contains("dir=out action=block program=") && c.contains("a.exe") && c.contains(&format!("name=\"Pathweft Protect f{id} "))));
        // A new program is picked up; a removed one loses its rules.
        std::fs::write(dir.join("apps").join("c.exe"), b"").unwrap();
        std::fs::remove_file(dir.join("apps").join("a.exe")).unwrap();
        let r = sync(&s.conn, &f, 11).unwrap();
        assert_eq!(r["folders"][0]["added"], 2);
        assert_eq!(r["folders"][0]["removed"], 2);
        assert_eq!(count(&s, &origin), 4);
        // Only outgoing now: the incoming rules go.
        change(&s.conn, &dir.join("network.db"), &f, &json!({"path": apps, "dir": "out", "block": true}), None, 12).unwrap();
        assert_eq!(count(&s, &origin), 2);
        let (folders, extra) = list(&s.conn).unwrap();
        assert_eq!(folders[0]["rules"], 2);
        assert_eq!(extra.as_array().unwrap().len(), 2);
        assert_eq!(block_rules(&s.conn).unwrap().len(), 2);
        // Unblocking deletes the rules and forgets the folder.
        let r = change(&s.conn, &dir.join("network.db"), &f, &json!({"path": apps, "block": false}), None, 13).unwrap();
        assert_eq!(r["removed"], 2);
        assert_eq!(count(&s, &origin), 0);
        assert!(change(&s.conn, &dir.join("network.db"), &f, &json!({"path": apps, "block": false}), None, 13).is_err());
    }

    #[test]
    fn a_failed_add_records_nothing() {
        let (s, dir) = setup("fail");
        let f = Fake::default();
        // a.exe: pre-delete 0, add fails 1; B.EXE: pre-delete, add ok.
        f.codes.borrow_mut().extend([0, 1, 0, 0]);
        let apps = dir.join("apps").to_string_lossy().into_owned();
        let r = change(&s.conn, &dir.join("network.db"), &f, &json!({"path": apps, "dir": "out", "block": true}), None, 10).unwrap();
        assert_eq!(r["sync"]["folders"][0]["added"], 1);
        assert_eq!(r["sync"]["folders"][0]["failures"].as_array().unwrap().len(), 1);
        let pending: i64 = s.conn.query_row("SELECT COUNT(*) FROM rules WHERE rule LIKE 'pending %'", [], |r| r.get(0)).unwrap();
        assert_eq!(pending, 0);
    }

    #[test]
    fn only_migration_rules_can_be_removed_one_by_one() {
        let (s, _) = setup("remove");
        let f = Fake::default();
        s.conn.execute("INSERT INTO rules(rule, path, dir, action, profiles, origin, created) VALUES('Pathweft Protect m5-1 in', 'C:\\a.exe', 'in', 'block', 7, 'migration:5', 5)", []).unwrap();
        s.conn.execute("INSERT INTO rules(rule, path, dir, action, profiles, origin, created) VALUES('Pathweft Protect f1 2 in', 'C:\\b.exe', 'in', 'block', 7, 'folder:1', 5)", []).unwrap();
        assert!(remove_rule(&s.conn, &f, &json!({"rule": "Pathweft Protect f1 2 in"})).is_err());
        assert!(remove_rule(&s.conn, &f, &json!({"rule": "GlassWire.in.app_1"})).is_err());
        assert!(f.calls.borrow().is_empty());
        // delete ok, show finds nothing.
        f.codes.borrow_mut().extend([0, 1]);
        remove_rule(&s.conn, &f, &json!({"rule": "Pathweft Protect m5-1 in"})).unwrap();
        assert_eq!(count(&s, "migration:5"), 0);
    }
}
