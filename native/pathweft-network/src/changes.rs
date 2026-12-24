//! Programs that changed (NET-83) or appeared: a known program's file has
//! another version, publisher or contents, or lost its signature. Asked before
//! the store takes the new facts, so its record still holds the old ones.

use crate::events::{Event, Severity};
use crate::store::AppRecord;
use rusqlite::{Connection, OptionalExtension};
use serde_json::json;

/// On a store younger than this every program is new, which says nothing.
const LEARNING_S: i64 = 24 * 3600;

/// Folders a compiler writes to: what runs there is expected to change.
fn build_output(path: &str) -> bool {
    let p = path.to_lowercase().replace('/', "\\");
    [r"\obj\", r"\target\debug\", r"\target\release\", r"\bin\debug\", r"\bin\release\", r"\node_modules\"].iter().any(|f| p.contains(f))
}

pub fn changed(conn: &Connection, new: &AppRecord, t: i64) -> Result<Option<Event>, String> {
    let (Some(path), Some(sha), None) = (&new.path, &new.sha256, &new.service) else { return Ok(None) };
    type Old = (Option<String>, Option<String>, bool, Option<String>);
    let row = |r: &rusqlite::Row| -> rusqlite::Result<Old> { Ok((r.get(0)?, r.get(1)?, r.get(2)?, r.get(3)?)) };
    let same_file: Option<Old> = conn
        .query_row("SELECT version, publisher, signed, sha256 FROM apps WHERE path = ?1 AND service IS NULL ORDER BY last_seen DESC, id DESC LIMIT 1", [path], row)
        .optional()
        .map_err(|e| e.to_string())?;
    // A signed program that keeps each version in a folder of its own is known by its key.
    let moved = same_file.is_none();
    let old = match same_file {
        Some(o) => Some(o),
        None if new.signed => conn.query_row("SELECT version, publisher, signed, sha256 FROM apps WHERE key = ?1", [&new.key], row).optional().map_err(|e| e.to_string())?,
        None => None,
    };
    let Some((version, publisher, signed, Some(old_sha))) = old else { return Ok(None) };
    if old_sha == *sha || (moved && version == new.version) {
        return Ok(None);
    }
    let (what, severity) = if signed && !new.signed {
        ("unsigned", Severity::Warning)
    } else if signed && publisher != new.publisher {
        ("publisher", Severity::Warning)
    } else if !signed && build_output(path) {
        return Ok(None);
    } else if version != new.version {
        ("version", Severity::Notice)
    } else {
        ("contents", Severity::Notice)
    };
    Ok(Some(Event {
        t,
        kind: "app_changed",
        severity,
        app: None,
        subject: format!("{what}|{path}|{sha}"),
        detail: json!({"what": what, "name": new.name, "path": path, "old_version": version, "new_version": new.version, "old_publisher": if signed { publisher } else { None }, "new_publisher": new.publisher}),
    }))
}

/// The first traffic of a program, once the store knows the usual ones.
pub fn appeared(conn: &Connection, new: &AppRecord, t: i64) -> Result<Option<Event>, String> {
    if new.kind != "app" || new.path.is_none() {
        return Ok(None);
    }
    let since: Option<i64> = conn.query_row("SELECT MIN(first_seen) FROM apps", [], |r| r.get(0)).map_err(|e| e.to_string())?;
    if since.is_none_or(|s| t - s < LEARNING_S) {
        return Ok(None);
    }
    Ok(Some(Event {
        t,
        kind: "app_new",
        severity: Severity::Notice,
        app: None,
        subject: format!("new|{}", new.key),
        detail: json!({"name": new.name, "path": new.path, "publisher": new.publisher, "signed": new.signed}),
    }))
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::store::Store;
    use std::path::Path;

    fn rec(path: &str, sha: &str, version: &str, publisher: Option<&str>) -> AppRecord {
        let key = publisher.map_or_else(|| format!("path:{path}"), |p| format!("signed:{p}|tool|tool.exe"));
        AppRecord { key, kind: "app".into(), name: "Tool".into(), path: Some(path.into()), publisher: publisher.map(Into::into), version: Some(version.into()), sha256: Some(sha.into()), signed: publisher.is_some(), ..Default::default() }
    }

    /// What the change from `a` to `b` is, then what a second look at `b` says.
    fn change(a: AppRecord, b: AppRecord) -> Option<(String, Severity)> {
        let mut s = Store::open(Path::new(":memory:")).unwrap();
        assert!(changed(&s.conn, &a, 100).unwrap().is_none());
        s.app(&a, 100).unwrap();
        let e = changed(&s.conn, &b, 800).unwrap();
        s.forget_app(&b.key);
        s.app(&b, 800).unwrap();
        assert!(changed(&s.conn, &b, 1500).unwrap().is_none());
        e.map(|e| (e.detail["what"].as_str().unwrap().to_string(), e.severity))
    }

    #[test]
    fn the_four_changes() {
        let p = r"C:\Tools\tool.exe";
        assert_eq!(change(rec(p, "1", "1.0", Some("Maker")), rec(p, "2", "1.1", Some("Maker"))), Some(("version".into(), Severity::Notice)));
        assert_eq!(change(rec(p, "1", "1.0", Some("Maker")), rec(p, "2", "1.1", Some("Other"))), Some(("publisher".into(), Severity::Warning)));
        assert_eq!(change(rec(p, "1", "1.0", Some("Maker")), rec(p, "2", "1.0", None)), Some(("unsigned".into(), Severity::Warning)));
        assert_eq!(change(rec(p, "1", "1.0", None), rec(p, "2", "1.0", None)), Some(("contents".into(), Severity::Notice)));
        assert_eq!(change(rec(p, "1", "1.0", Some("Maker")), rec(p, "1", "1.0", Some("Maker"))), None);
    }

    #[test]
    fn a_build_folder_is_quiet_and_a_version_folder_is_followed() {
        let b = r"D:\src\app\target\release\tool.exe";
        assert_eq!(change(rec(b, "1", "1.0", None), rec(b, "2", "1.0", None)), None);
        assert_eq!(change(rec(r"C:\App\1.0\tool.exe", "1", "1.0", Some("Maker")), rec(r"C:\App\1.1\tool.exe", "2", "1.1", Some("Maker"))), Some(("version".into(), Severity::Notice)));
    }

    #[test]
    fn a_new_program_counts_only_after_the_first_day() {
        let mut s = Store::open(Path::new(":memory:")).unwrap();
        let p = rec(r"C:\Tools\tool.exe", "1", "1.0", None);
        assert!(appeared(&s.conn, &p, 100).unwrap().is_none());
        s.app(&rec(r"C:\a.exe", "9", "1", None), 100).unwrap();
        assert!(appeared(&s.conn, &p, 200).unwrap().is_none());
        assert!(appeared(&s.conn, &p, 100 + LEARNING_S).unwrap().is_some());
    }
}
