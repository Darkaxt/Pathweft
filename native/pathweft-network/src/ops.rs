//! The calls added for docs/NETWORK-PARITY.md: options, events, clearing,
//! the suspicious list and Protect's modes. `api.rs` passes on what it does not
//! know itself. Every change is taken only from the installed Pathweft.

use crate::api::Context;
use crate::options::{self, Options};
use crate::{clear, events, protect, store, suspicious, watch};
use rusqlite::Connection;
use serde_json::{json, Value};

/// None: not one of these calls.
pub fn handle(op: &str, conn: &Connection, req: &Value, ctx: &Context) -> Option<Result<Value, String>> {
    let known = matches!(
        op,
        "options" | "options_set" | "events" | "events_read" | "events_remove" | "event_add" | "clear_period" | "clear" | "suspicious_set" | "protect_modes" | "protect_mode" | "protect_ask" | "protect_profile"
    );
    known.then(|| run(op, conn, req, ctx))
}

fn run(op: &str, conn: &Connection, req: &Value, ctx: &Context) -> Result<Value, String> {
    let live = ctx.live.ok_or("this needs the running service")?;
    match op {
        "options" => return all_options(conn, ctx),
        "events" => return events::list(conn, req),
        "clear_period" => return clear::period(conn, req, ctx.now, ctx.retention),
        "protect_modes" => return live.modes.status(conn),
        _ => {}
    }
    if !ctx.caller_allowed {
        return Err(protect::CALLER_REFUSED.into());
    }
    let path = ctx.store_path.ok_or("the store is not writable here")?;
    let conn = store::open_write(path)?;
    match op {
        "options_set" => {
            options::set(&conn, req, &live.base, ctx.now)?;
            all_options(&conn, ctx)
        }
        "events_read" => events::change(&conn, req, false),
        "events_remove" => events::change(&conn, req, true),
        "event_add" => {
            let e = events::from_app(req, ctx.now)?;
            let kept = watch::publish(&conn, &Options::load(&conn), &*live.log, &e)?;
            Ok(json!({"id": kept.map(|k| k.0), "new": kept.is_some_and(|k| k.1)}))
        }
        "clear" => clear::start(conn, req, ctx.now, ctx.retention, ctx.runner.background()),
        "suspicious_set" => {
            let data = path.parent().ok_or("the store has no folder")?;
            let answer = suspicious::set(data, req)?;
            *live.suspicious.lock().unwrap() = suspicious::load(data).map(Into::into);
            Ok(answer)
        }
        "protect_mode" => live.modes.set(&conn, ctx.runner, req, ctx.now),
        "protect_ask" => live.modes.answer(&conn, ctx.runner, req, ctx.now),
        _ => live.modes.profile(conn, ctx.runner, req, ctx.now),
    }
}

fn all_options(conn: &Connection, ctx: &Context) -> Result<Value, String> {
    let live = ctx.live.ok_or("this needs the running service")?;
    let mut v = options::get(conn, &live.base);
    v["problems"] = json!(*live.problems.lock().unwrap());
    v["suspicious"] = suspicious::status(live.suspicious.lock().unwrap().as_deref());
    Ok(v)
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::protect::tests::Fake;
    use crate::store::{Retention, Store};

    #[test]
    fn changes_need_pathweft_and_reads_do_not() {
        let dir = std::env::temp_dir().join(format!("pathweft-network-ops-{}", std::process::id()));
        let _ = std::fs::remove_dir_all(&dir);
        std::fs::create_dir_all(&dir).unwrap();
        let path = dir.join("network.db");
        let s = Store::open(&path).unwrap();
        let (live, _) = watch::tests::live();
        let (ret, runtime, runner) = (Retention::default(), || Value::Null, Fake::default());
        let call = |allowed: bool, req: Value| {
            let ctx = Context { retention: &ret, now: 1_000_000, runtime: &runtime, caller_allowed: allowed, store_path: Some(&path), runner: &runner, live: Some(&live) };
            crate::api::handle(&s.conn, req.to_string().as_bytes(), &ctx)
        };
        for op in ["options", "events", "protect_modes"] {
            assert_eq!(call(false, json!({ "op": op }))["ok"], true, "{op}");
        }
        for op in ["options_set", "events_read", "events_remove", "event_add", "clear", "suspicious_set", "protect_mode", "protect_ask", "protect_profile"] {
            assert_eq!(call(false, json!({ "op": op }))["error"], protect::CALLER_REFUSED, "{op}");
        }
        let device = json!({"op": "event_add", "kind": "device", "severity": "notice", "subject": "x", "detail": {"what": "joined"}});
        assert_eq!(call(true, device.clone())["id"], Value::Null, "the kind is off");
        assert_eq!(call(true, json!({"op": "options_set", "alerts": {"device": true}}))["options"]["alerts"], json!(["device"]));
        assert_eq!(call(true, device)["new"], true);
        assert_eq!(call(false, json!({"op": "events"}))["unread"], 1);
        assert_eq!(call(true, json!({"op": "events_read", "through": 99}))["changed"], 1);
        assert_eq!(call(true, json!({"op": "suspicious_set", "name": "L", "date": "2026-12-24", "ranges": ["203.0.113.0/24"]}))["ranges"], 1);
        assert_eq!(call(false, json!({"op": "options"}))["suspicious"]["ranges"], 1);
        assert_eq!(call(true, json!({"op": "nothing"}))["ok"], false);
        drop(s);
        let _ = std::fs::remove_dir_all(&dir);
    }
}
