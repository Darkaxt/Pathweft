//! What the owner turned on (NET-82, NET-91, NET-93): alerts, what is not
//! recorded and how long history is kept. One JSON value in the store's
//! `meta`, so the writer and every pipe connection read the same one. With
//! none saved, everything here is off and the history is as `config.json` says.

use crate::events;
use crate::store::Retention;
use rusqlite::{Connection, OptionalExtension};
use serde::{Deserialize, Serialize};
use serde_json::{json, Value};
use std::collections::BTreeSet;

const KEY: &str = "options";
const MAX_EXCLUDED: usize = 1_000;

#[derive(Clone, Debug, Default, PartialEq, Serialize, Deserialize)]
#[serde(default)]
pub struct Options {
    /// Kinds of alert that are on (`events::KINDS`).
    pub alerts: BTreeSet<String>,
    /// Alerts also go to the Windows event log.
    pub event_log: bool,
    /// App ids that are not recorded (incognito).
    pub excluded_apps: BTreeSet<i64>,
    /// Traffic inside the local network is not recorded.
    pub exclude_local: bool,
    /// Since when something is left out; the sums say so.
    pub left_out_since: Option<i64>,
    /// NET-99: Pathweft's allow rules of programs without traffic for this many days are removed.
    pub unused_allow_days: Option<i64>,
    /// History the owner chose; what is missing is the configuration's.
    pub history: History,
}

#[derive(Clone, Debug, Default, PartialEq, Serialize, Deserialize)]
#[serde(default)]
pub struct History {
    pub fine_days: Option<i64>,
    pub minute_hours: Option<i64>,
    pub hour_days: Option<i64>,
    pub day_days: Option<i64>,
    pub size_cap_mb: Option<i64>,
}

/// Name, least and most of each value of the history.
const LIMITS: [(&str, i64, i64); 5] = [("fine_days", 1, 365), ("minute_hours", 24, 744), ("hour_days", 7, 730), ("day_days", 30, 3_650), ("size_cap_mb", 64, 20_480)];

impl Options {
    pub fn load(conn: &Connection) -> Options {
        conn.query_row("SELECT value FROM meta WHERE key = ?1", [KEY], |r| r.get::<_, String>(0))
            .optional()
            .ok()
            .flatten()
            .and_then(|s| serde_json::from_str(&s).ok())
            .unwrap_or_default()
    }

    fn save(&self, conn: &Connection) -> Result<(), String> {
        let text = serde_json::to_string(self).map_err(|e| e.to_string())?;
        conn.execute("INSERT OR REPLACE INTO meta(key, value) VALUES(?1, ?2)", [KEY, &text]).map_err(|e| e.to_string())?;
        Ok(())
    }

    /// A data plan and Ask to connect are switches of their own; their events come with them.
    pub fn on(&self, kind: &str) -> bool {
        matches!(kind, "data_plan" | "ask_connect") || self.alerts.contains(kind)
    }

    /// What the sums do not hold, or null.
    pub fn left_out(&self) -> Value {
        if self.left_out_since.is_none() {
            return Value::Null;
        }
        json!({"apps": self.excluded_apps, "local": self.exclude_local, "since": self.left_out_since})
    }

    /// The configuration's history with the owner's choices over it.
    pub fn retention(&self, base: &Retention) -> Retention {
        let h = &self.history;
        Retention {
            fine_days: h.fine_days.unwrap_or(base.fine_days),
            minute_hours: h.minute_hours.unwrap_or(base.minute_hours),
            hour_days: h.hour_days.unwrap_or(base.hour_days),
            day_days: h.day_days.unwrap_or(base.day_days),
            size_cap_mb: h.size_cap_mb.unwrap_or(base.size_cap_mb),
            ..base.clone()
        }
    }
}

/// `options`: what is on, the history in force and the values it may take.
pub fn get(conn: &Connection, base: &Retention) -> Value {
    let o = Options::load(conn);
    let limits: serde_json::Map<String, Value> = LIMITS.iter().map(|(n, lo, hi)| (n.to_string(), json!([lo, hi]))).collect();
    json!({"options": o, "history": o.retention(base), "limits": limits, "kinds": events::KINDS})
}

/// `options_set`: changes only what the request names. A wrong value refuses the whole request.
pub fn set(conn: &Connection, req: &Value, base: &Retention, now: i64) -> Result<Value, String> {
    let tx = conn.unchecked_transaction().map_err(|e| e.to_string())?;
    let mut o = Options::load(&tx);
    let flag = |v: &Value, name: &str| v.as_bool().ok_or(format!("{name}: true or false"));
    if let Some(alerts) = req.get("alerts") {
        for (name, on) in alerts.as_object().ok_or("alerts: kinds with true or false")? {
            let kind = events::kind(name).ok_or_else(|| format!("alerts: unknown kind {name}"))?;
            if flag(on, name)? {
                o.alerts.insert(kind.into());
            } else {
                o.alerts.remove(kind);
            }
        }
    }
    if let Some(v) = req.get("event_log") {
        o.event_log = flag(v, "event_log")?;
    }
    if let Some(v) = req.get("exclude_local") {
        o.exclude_local = flag(v, "exclude_local")?;
    }
    if let Some(v) = req.get("excluded_apps") {
        let ids: BTreeSet<i64> = v.as_array().ok_or("excluded_apps: app ids")?.iter().map(|i| i.as_i64().ok_or("excluded_apps: app ids")).collect::<Result<_, _>>()?;
        if ids.len() > MAX_EXCLUDED {
            return Err(format!("excluded_apps: at most {MAX_EXCLUDED}"));
        }
        for id in &ids {
            let known: bool = tx.query_row("SELECT EXISTS(SELECT 1 FROM apps WHERE id = ?1)", [id], |r| r.get(0)).map_err(|e| e.to_string())?;
            if !known {
                return Err(format!("excluded_apps: there is no app {id}"));
            }
        }
        o.excluded_apps = ids;
    }
    let leaves_out = o.exclude_local || !o.excluded_apps.is_empty();
    o.left_out_since = if leaves_out { o.left_out_since.or(Some(now)) } else { None };
    if let Some(v) = req.get("unused_allow_days") {
        o.unused_allow_days = if v.is_null() { None } else { Some(v.as_i64().filter(|d| (7..=365).contains(d)).ok_or("unused_allow_days: 7 to 365")?) };
    }
    if let Some(h) = req.get("history") {
        for (name, v) in h.as_object().ok_or("history: names and numbers")? {
            let (_, lo, hi) = LIMITS.iter().find(|l| l.0 == name).ok_or_else(|| format!("history: unknown value {name}"))?;
            // null goes back to the configuration's
            let n = if v.is_null() { None } else { Some(v.as_i64().filter(|n| (lo..=hi).contains(&n)).ok_or_else(|| format!("{name}: {lo} to {hi}"))?) };
            match name.as_str() {
                "fine_days" => o.history.fine_days = n,
                "minute_hours" => o.history.minute_hours = n,
                "hour_days" => o.history.hour_days = n,
                "day_days" => o.history.day_days = n,
                _ => o.history.size_cap_mb = n,
            }
        }
    }
    o.save(&tx)?;
    tx.commit().map_err(|e| e.to_string())?;
    Ok(get(conn, base))
}

#[cfg(test)]
mod tests {
    use super::*;

    fn db() -> Connection {
        let c = Connection::open_in_memory().unwrap();
        c.execute_batch("CREATE TABLE meta(key TEXT PRIMARY KEY, value TEXT NOT NULL); CREATE TABLE apps(id INTEGER PRIMARY KEY); INSERT INTO apps VALUES(3);").unwrap();
        c
    }

    #[test]
    fn everything_is_off_until_it_is_turned_on() {
        let c = db();
        let o = Options::load(&c);
        assert_eq!(o, Options::default());
        // a data plan and Ask to connect have switches of their own
        assert!(events::KINDS.iter().all(|k| o.on(k) == matches!(*k, "data_plan" | "ask_connect")));
        assert_eq!(serde_json::to_value(o.retention(&Retention::default())).unwrap(), serde_json::to_value(Retention::default()).unwrap());
    }

    #[test]
    fn a_change_keeps_the_rest_and_a_wrong_value_changes_nothing() {
        let (c, base) = (db(), Retention::default());
        set(&c, &json!({"alerts": {"firewall": true, "wifi": true}, "excluded_apps": [3]}), &base, 50).unwrap();
        set(&c, &json!({"alerts": {"wifi": false}, "history": {"fine_days": 7}}), &base, 60).unwrap();
        let o = Options::load(&c);
        assert!(o.on("firewall") && !o.on("wifi") && o.excluded_apps.contains(&3));
        assert_eq!(o.retention(&base).fine_days, 7);
        assert_eq!(o.left_out(), json!({"apps": [3], "local": false, "since": 50}));
        for bad in [json!({"history": {"fine_days": 0}}), json!({"event_log": true, "alerts": {"nonsense": true}}), json!({"excluded_apps": [9]}), json!({"history": {"other": 1}})] {
            assert!(set(&c, &bad, &base, 70).is_err());
            assert_eq!(Options::load(&c), o);
        }
        set(&c, &json!({"history": {"fine_days": null}, "excluded_apps": []}), &base, 80).unwrap();
        assert_eq!(Options::load(&c).retention(&base).fine_days, base.fine_days);
        assert!(Options::load(&c).left_out().is_null());
    }
}
