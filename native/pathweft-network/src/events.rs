//! Events (NET-80, docs/NETWORK-PARITY.md): what an alert found, kept for the
//! inbox in Pathweft. A kind that is off writes nothing. The same thing
//! happening again within `REPEAT_S` raises the count of its event instead of
//! adding one, so a program that keeps rewriting a rule stays one line.

use rusqlite::{params, Connection, OptionalExtension};
use serde_json::{json, Value};

pub const MAX_EVENTS: i64 = 20_000;
/// Repeats of one event within this long of its last time are counted on it.
pub const REPEAT_S: i64 = 3600;
const MAX_LIST: i64 = 1_000;
const MAX_DETAIL: usize = 8 * 1024;

pub const SCHEMA: &str = "
CREATE TABLE IF NOT EXISTS events(
  id INTEGER PRIMARY KEY AUTOINCREMENT, t INTEGER NOT NULL, last INTEGER NOT NULL, count INTEGER NOT NULL DEFAULT 1,
  kind TEXT NOT NULL, severity INTEGER NOT NULL, app INTEGER, subject TEXT NOT NULL, detail TEXT NOT NULL,
  read INTEGER NOT NULL DEFAULT 0);
CREATE INDEX IF NOT EXISTS events_t ON events(t);
CREATE INDEX IF NOT EXISTS events_same ON events(kind, subject, last);
";

/// Every kind of alert; the name is what the pipe, the options and the store use.
pub const KINDS: [&str; 11] =
    ["app_new", "app_changed", "remote_desktop", "firewall", "connection", "internet", "wifi", "suspicious_host", "device", "data_plan", "ask_connect"];
/// Kinds Pathweft itself finds, for the signed-in user, and reports.
pub const FROM_APP: [&str; 4] = ["connection", "device", "data_plan", "ask_connect"];

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Severity {
    Notice = 0,
    Warning = 1,
}

impl Severity {
    pub fn parse(s: &str) -> Option<Severity> {
        match s {
            "notice" => Some(Severity::Notice),
            "warning" => Some(Severity::Warning),
            _ => None,
        }
    }
    fn name(v: i64) -> &'static str {
        if v == Severity::Warning as i64 { "warning" } else { "notice" }
    }
}

/// `subject` says what it is about (a program path, a rule, a setting): the
/// key of a repeat. `detail` holds the parts of the text, which Pathweft words.
#[derive(Clone, Debug)]
pub struct Event {
    pub t: i64,
    pub kind: &'static str,
    pub severity: Severity,
    pub app: Option<i64>,
    pub subject: String,
    pub detail: Value,
}

fn sql(e: rusqlite::Error) -> String {
    e.to_string()
}

pub fn kind(name: &str) -> Option<&'static str> {
    KINDS.into_iter().find(|k| *k == name)
}

/// Adds an event, or counts it on the one it repeats. Returns its id and whether it is new.
pub fn add(conn: &Connection, e: &Event) -> Result<(i64, bool), String> {
    let detail = e.detail.to_string();
    if detail.len() > MAX_DETAIL || e.subject.len() > MAX_DETAIL {
        return Err("the event is too long".into());
    }
    let tx = conn.unchecked_transaction().map_err(sql)?;
    let same: Option<i64> = tx
        .query_row(
            "SELECT id FROM events WHERE kind = ?1 AND subject = ?2 AND severity = ?3 AND last BETWEEN ?4 AND ?5 ORDER BY id DESC LIMIT 1",
            params![e.kind, e.subject, e.severity as i64, e.t - REPEAT_S, e.t + REPEAT_S],
            |r| r.get(0),
        )
        .optional()
        .map_err(sql)?;
    let out = match same {
        Some(id) => {
            tx.execute("UPDATE events SET last = MAX(last, ?2), count = count + 1, detail = ?3, app = COALESCE(?4, app) WHERE id = ?1", params![id, e.t, detail, e.app]).map_err(sql)?;
            (id, false)
        }
        None => {
            tx.execute(
                "INSERT INTO events(t, last, kind, severity, app, subject, detail) VALUES(?1, ?1, ?2, ?3, ?4, ?5, ?6)",
                params![e.t, e.kind, e.severity as i64, e.app, e.subject, detail],
            )
            .map_err(sql)?;
            let id = tx.last_insert_rowid();
            tx.execute("DELETE FROM events WHERE id IN (SELECT id FROM events ORDER BY id DESC LIMIT -1 OFFSET ?1)", [MAX_EVENTS]).map_err(sql)?;
            (id, true)
        }
    };
    tx.commit().map_err(sql)?;
    Ok(out)
}

/// Removes events older than the hourly history.
pub fn retain(conn: &Connection, before: i64) -> Result<usize, String> {
    conn.execute("DELETE FROM events WHERE last < ?1", [before]).map_err(sql)
}

/// `events(kinds, severity, unread, app, before, after, limit)`: newest first.
/// `after` gives only events added after that id, for a client that looks again.
pub fn list(conn: &Connection, req: &Value) -> Result<Value, String> {
    let mut w: Vec<String> = Vec::new();
    let mut args: Vec<rusqlite::types::Value> = Vec::new();
    if let Some(kinds) = req.get("kinds").and_then(Value::as_array).filter(|k| !k.is_empty()) {
        for k in kinds {
            let k = k.as_str().and_then(kind).ok_or("kinds: unknown kind")?;
            args.push(k.to_string().into());
        }
        w.push(format!("e.kind IN ({})", vec!["?"; args.len()].join(",")));
    }
    if let Some(s) = req.get("severity").and_then(Value::as_str) {
        w.push("e.severity = ?".into());
        args.push((Severity::parse(s).ok_or("severity: notice or warning")? as i64).into());
    }
    if req.get("unread").and_then(Value::as_bool) == Some(true) {
        w.push("e.read = 0".into());
    }
    for (name, test) in [("app", "e.app = ?"), ("before", "e.id < ?"), ("after", "e.id > ?")] {
        if let Some(v) = req.get(name).and_then(Value::as_i64) {
            w.push(test.into());
            args.push(v.into());
        }
    }
    let limit = req.get("limit").and_then(Value::as_i64).unwrap_or(200).clamp(1, MAX_LIST);
    let filter = if w.is_empty() { String::new() } else { format!(" WHERE {}", w.join(" AND ")) };
    let mut st = conn
        .prepare(&format!(
            "SELECT e.id, e.t, e.last, e.count, e.kind, e.severity, e.app, a.name, e.subject, e.detail, e.read
             FROM events e LEFT JOIN apps a ON a.id = e.app{filter} ORDER BY e.id DESC LIMIT {}",
            limit + 1
        ))
        .map_err(sql)?;
    let mut rows: Vec<Value> = st
        .query_map(rusqlite::params_from_iter(args), |r| {
            let detail: String = r.get(9)?;
            Ok(json!({
                "id": r.get::<_, i64>(0)?, "t": r.get::<_, i64>(1)?, "last": r.get::<_, i64>(2)?, "count": r.get::<_, i64>(3)?,
                "kind": r.get::<_, String>(4)?, "severity": Severity::name(r.get(5)?), "app": r.get::<_, Option<i64>>(6)?,
                "app_name": r.get::<_, Option<String>>(7)?, "subject": r.get::<_, String>(8)?,
                "detail": serde_json::from_str::<Value>(&detail).unwrap_or(Value::Null), "read": r.get::<_, bool>(10)?,
            }))
        })
        .map_err(sql)?
        .collect::<Result<_, _>>()
        .map_err(sql)?;
    let truncated = rows.len() as i64 > limit;
    rows.truncate(limit as usize);
    let (unread, warnings, total): (i64, i64, i64) = conn
        .query_row("SELECT COALESCE(SUM(read = 0), 0), COALESCE(SUM(read = 0 AND severity = 1), 0), COUNT(*) FROM events", [], |r| Ok((r.get(0)?, r.get(1)?, r.get(2)?)))
        .map_err(sql)?;
    Ok(json!({"events": rows, "truncated": truncated, "unread": unread, "unread_warnings": warnings, "total": total}))
}

/// `events_read(ids | through)` and `events_remove(ids | through)`. `through`
/// takes the newest id the owner has seen: a later event stays as it is.
pub fn change(conn: &Connection, req: &Value, remove: bool) -> Result<Value, String> {
    let act = if remove { "DELETE FROM events" } else { "UPDATE events SET read = 1" };
    let n = if let Some(through) = req.get("through").and_then(Value::as_i64) {
        conn.execute(&format!("{act} WHERE id <= ?1"), [through]).map_err(sql)?
    } else {
        let ids = req.get("ids").and_then(Value::as_array).ok_or("ids or through is required")?;
        let ids: Vec<i64> = ids.iter().map(|v| v.as_i64().ok_or("ids: not a number")).collect::<Result<_, _>>()?;
        if ids.len() as i64 > MAX_LIST {
            return Err(format!("ids: at most {MAX_LIST}"));
        }
        let tx = conn.unchecked_transaction().map_err(sql)?;
        let mut n = 0;
        for id in ids {
            n += tx.execute(&format!("{act} WHERE id = ?1"), [id]).map_err(sql)?;
        }
        tx.commit().map_err(sql)?;
        n
    };
    Ok(json!({ "changed": n }))
}

/// `event_add`: one Pathweft found itself.
pub fn from_app(req: &Value, now: i64) -> Result<Event, String> {
    let text = |name: &str| req.get(name).and_then(Value::as_str);
    let kind = text("kind").and_then(|k| FROM_APP.into_iter().find(|f| *f == k)).ok_or("kind: not one Pathweft reports")?;
    Ok(Event {
        t: now,
        kind,
        severity: text("severity").and_then(Severity::parse).ok_or("severity: notice or warning")?,
        app: req.get("app").and_then(Value::as_i64),
        subject: text("subject").filter(|s| !s.is_empty()).ok_or("subject is required")?.to_string(),
        detail: req.get("detail").cloned().unwrap_or(Value::Null),
    })
}

#[cfg(test)]
mod tests {
    use super::*;

    fn db() -> Connection {
        let c = Connection::open_in_memory().unwrap();
        c.execute_batch(SCHEMA).unwrap();
        c.execute_batch("CREATE TABLE apps(id INTEGER PRIMARY KEY, name TEXT); INSERT INTO apps VALUES(7, 'Tool');").unwrap();
        c
    }
    fn event(t: i64, subject: &str) -> Event {
        Event { t, kind: "firewall", severity: Severity::Notice, app: Some(7), subject: subject.into(), detail: json!({"rule": subject}) }
    }

    #[test]
    fn a_repeat_is_counted_and_a_later_one_is_new() {
        let c = db();
        let (first, new) = add(&c, &event(1_000, "r")).unwrap();
        assert!(new);
        assert_eq!(add(&c, &event(1_030, "r")).unwrap(), (first, false));
        assert!(add(&c, &event(1_030, "other")).unwrap().1);
        assert!(add(&c, &event(1_030 + REPEAT_S + 1, "r")).unwrap().1);
        let all = list(&c, &json!({})).unwrap();
        assert_eq!(all["total"], 3);
        let old = all["events"].as_array().unwrap().last().unwrap().clone();
        assert_eq!((&old["count"], &old["last"], &old["app_name"]), (&json!(2), &json!(1_030), &json!("Tool")));
    }

    #[test]
    fn filters_reading_and_removing() {
        let c = db();
        for i in 0..5 {
            add(&c, &event(1_000 + i, &format!("r{i}"))).unwrap();
        }
        add(&c, &Event { kind: "app_changed", severity: Severity::Warning, app: None, ..event(2_000, "p") }).unwrap();
        assert_eq!(list(&c, &json!({"kinds": ["app_changed"]})).unwrap()["events"].as_array().unwrap().len(), 1);
        assert_eq!(list(&c, &json!({"severity": "notice", "app": 7, "limit": 2})).unwrap()["truncated"], true);
        assert!(list(&c, &json!({"kinds": ["nonsense"]})).is_err());
        assert_eq!(change(&c, &json!({"through": 3}), false).unwrap()["changed"], 3);
        let left = list(&c, &json!({"unread": true})).unwrap();
        assert_eq!((&left["unread"], &left["unread_warnings"]), (&json!(3), &json!(1)));
        assert_eq!(change(&c, &json!({"ids": [6, 99]}), true).unwrap()["changed"], 1);
        assert!(change(&c, &json!({}), true).is_err());
    }

    #[test]
    fn a_full_table_drops_the_oldest() {
        let c = db();
        c.execute(
            "WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < ?1) INSERT INTO events(t, last, kind, severity, subject, detail) SELECT i, i, 'internet', 0, 's' || i, 'null' FROM n",
            [MAX_EVENTS],
        )
        .unwrap();
        add(&c, &event(9_000_000, "new")).unwrap();
        let (n, first): (i64, i64) = c.query_row("SELECT COUNT(*), MIN(id) FROM events", [], |r| Ok((r.get(0)?, r.get(1)?))).unwrap();
        assert_eq!((n, first), (MAX_EVENTS, 2));
    }

    #[test]
    fn pathweft_reports_only_its_own_kinds() {
        let ok = json!({"kind": "device", "severity": "notice", "subject": "02-00-00-00-00-01", "detail": {"name": "Printer"}});
        assert_eq!(from_app(&ok, 10).unwrap().kind, "device");
        assert!(from_app(&json!({"kind": "firewall", "severity": "notice", "subject": "x"}), 10).is_err());
    }
}
