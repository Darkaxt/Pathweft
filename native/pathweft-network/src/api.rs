//! Pipe API (NET-07, docs/NETWORK-MONITOR.md section 5): one JSON request per
//! line, one JSON response per line. Read-only except the Protect changes
//! (`protect_set`, `protect_enable`, the GlassWire migration, folder blocks),
//! which only the installed Pathweft may make (NET-19, NET-23, NET-24). Every response carries `v`
//! and `ok`; row responses state truncation and coverage, and a response
//! never mixes tiers.

use crate::collector::{match_name, IfClass, LookupOutcome};
use crate::filter::{self, Filter};
use crate::net;
use crate::protect;
use crate::store::Retention;
use crate::timeutil::{self, LocalDays};
use rusqlite::{params_from_iter, types::Value as SqlValue, Connection, OptionalExtension};
use serde_json::{json, Map, Value};
use std::net::IpAddr;

pub const API_VERSION: i64 = 1;
pub const MAX_ROWS: i64 = 10_000;

/// What the API needs besides the database.
pub struct Context<'a> {
    pub retention: &'a Retention,
    pub now: i64,
    /// Collector and session state for `health`.
    pub runtime: &'a dyn Fn() -> Value,
    /// The pipe client is the installed Pathweft.exe (Protect changes).
    pub caller_allowed: bool,
    /// The store, for the writable connection Protect changes open.
    pub store_path: Option<&'a std::path::Path>,
    /// Runs netsh for Protect.
    pub runner: &'a dyn protect::Runner,
    /// Alerts, modes and lists (`ops.rs`); None outside the service.
    pub live: Option<&'a std::sync::Arc<crate::watch::Live>>,
}

fn sql(e: rusqlite::Error) -> String {
    e.to_string()
}

pub fn failure(msg: impl Into<String>) -> Value {
    json!({"v": API_VERSION, "ok": false, "error": msg.into()})
}

/// Handles one request line.
pub fn handle(conn: &Connection, line: &[u8], ctx: &Context) -> Value {
    let req: Value = match serde_json::from_slice(line) {
        Ok(v) => v,
        Err(e) => return failure(format!("bad request: {e}")),
    };
    if let Some(v) = req.get("v").and_then(Value::as_i64) {
        if v != API_VERSION {
            return failure(format!("unsupported version {v}; this service speaks {API_VERSION}"));
        }
    }
    let op = req.get("op").and_then(Value::as_str).unwrap_or("");
    let r = match op {
        "rows" => rows(conn, &req),
        "rows_range" => rows_range(conn, &req),
        "gaps" => gaps_op(conn, &req),
        "apps" => apps(conn, &req),
        "usage" => usage(conn, &req, ctx),
        "series" => series(conn, &req, ctx),
        "hosts" => hosts(conn, &req, ctx),
        "lookups" => lookups(conn, &req),
        "live" => live(conn, &req, ctx),
        "health" => health(conn, ctx),
        "ports" => ports(conn, &req, ctx),
        "app_hosts" => app_hosts(conn, &req, ctx),
        "app_series" => app_series(conn, &req, ctx),
        "protect_list" => protect::list(conn, ctx.runner),
        "protect_set" | "protect_enable" | "protect_migrate_stage" | "protect_migrate_start" | "protect_migrate_status" | "protect_migrate_undo" | "protect_folder"
        | "protect_rule_remove" | "protect_migrate_backup" | "protect_migrate_repair" => protect_change(op, &req, ctx),
        "" => Err("missing op".into()),
        other => crate::ops::handle(other, conn, &req, ctx).unwrap_or_else(|| Err(format!("unknown op {other}"))),
    };
    match r {
        Ok(Value::Object(mut m)) => {
            let mut out = Map::new();
            out.insert("v".into(), json!(API_VERSION));
            out.insert("ok".into(), json!(true));
            out.append(&mut m);
            Value::Object(out)
        }
        Ok(other) => other,
        Err(e) => failure(e),
    }
}

/// A time argument: Unix seconds or an RFC 3339 string.
fn time_arg(req: &Value, name: &str) -> Result<Option<i64>, String> {
    match req.get(name) {
        None | Some(Value::Null) => Ok(None),
        Some(Value::Number(n)) => n.as_i64().map(Some).ok_or_else(|| format!("{name}: not an integer")),
        Some(Value::String(s)) => timeutil::parse_rfc3339(s).map(Some).ok_or_else(|| format!("{name}: not an RFC 3339 time")),
        Some(_) => Err(format!("{name}: expected seconds or an RFC 3339 string")),
    }
}

fn range(req: &Value) -> Result<(i64, i64), String> {
    let start = time_arg(req, "start")?.ok_or("start is required")?;
    let end = time_arg(req, "end")?.ok_or("end is required")?;
    if end <= start {
        return Err("end must be after start".into());
    }
    Ok((start, end))
}

fn int_arg(req: &Value, name: &str, default: i64, lo: i64, hi: i64) -> Result<i64, String> {
    match req.get(name) {
        None | Some(Value::Null) => Ok(default),
        Some(v) => v.as_i64().map(|n| n.clamp(lo, hi)).ok_or_else(|| format!("{name}: not an integer")),
    }
}

fn proto_name(p: i64) -> &'static str {
    match p as u8 {
        net::PROTO_TCP => "tcp",
        net::PROTO_UDP => "udp",
        _ => "other",
    }
}

fn meta_i64(conn: &Connection, key: &str) -> i64 {
    conn.query_row("SELECT value FROM meta WHERE key=?1", [key], |r| r.get::<_, String>(0)).optional().ok().flatten().and_then(|v| v.parse().ok()).unwrap_or(0)
}

fn fine_span(conn: &Connection) -> Result<(Option<i64>, Option<i64>), String> {
    conn.query_row("SELECT MIN(t), MAX(t) FROM fine", [], |r| Ok((r.get(0)?, r.get(1)?))).map_err(sql)
}

/// The fine tier holds everything from `start` on: nothing was deleted yet,
/// or the oldest remaining row is at or before `start`.
fn fine_covers(conn: &Connection, start: i64, from: Option<i64>) -> bool {
    meta_i64(conn, "deleted_through") == 0 || from.is_some_and(|f| f <= start)
}

const ROW_SELECT: &str = "SELECT f.id, f.t, f.app, h.ip, f.port, f.proto, f.iface, f.rx, f.tx, n.name, f.dns_match
  FROM fine f JOIN hosts h ON h.id = f.host LEFT JOIN names n ON n.id = f.name";

fn row_json(r: &rusqlite::Row) -> rusqlite::Result<Value> {
    let dns: Option<String> = r.get(9)?;
    let m: i64 = r.get(10)?;
    Ok(json!({
        "id": r.get::<_, i64>(0)?,
        "t": timeutil::rfc3339(r.get(1)?),
        "app": r.get::<_, i64>(2)?,
        "ip": r.get::<_, String>(3)?,
        "port": r.get::<_, i64>(4)?,
        "proto": proto_name(r.get(5)?),
        "iface": IfClass::from_i64(r.get(6)?).name(),
        "in": r.get::<_, i64>(7)?,
        "out": r.get::<_, i64>(8)?,
        "dns": dns,
        "dns_match": match_name(m as u8),
    }))
}

fn query_rows(conn: &Connection, where_sql: &str, args: Vec<SqlValue>, limit: i64) -> Result<(Vec<Value>, bool, Option<i64>), String> {
    let mut st = conn.prepare(&format!("{ROW_SELECT} WHERE {where_sql} ORDER BY f.id LIMIT {}", limit + 1)).map_err(sql)?;
    let mut rows: Vec<Value> = st.query_map(params_from_iter(args), row_json).map_err(sql)?.collect::<Result<_, _>>().map_err(sql)?;
    let truncated = rows.len() as i64 > limit;
    rows.truncate(limit as usize);
    let last = rows.last().and_then(|r| r["id"].as_i64());
    Ok((rows, truncated, last))
}

/// `rows(cursor, limit)`: fine-tier rows after a monotonic cursor.
fn rows(conn: &Connection, req: &Value) -> Result<Value, String> {
    let cursor = int_arg(req, "cursor", 0, 0, i64::MAX)?;
    let limit = int_arg(req, "limit", 1000, 1, MAX_ROWS)?;
    let deleted = meta_i64(conn, "deleted_through");
    let expired = cursor < deleted;
    let after = cursor.max(deleted);
    let (rows, truncated, last) = query_rows(conn, "f.id > ?1", vec![SqlValue::Integer(after)], limit)?;
    let (from, _) = fine_span(conn)?;
    let mut out = json!({
        "rows": rows,
        "next_cursor": last.unwrap_or(after),
        "truncated": truncated,
        "retention_from": from.map(timeutil::rfc3339),
    });
    if expired {
        let first: Option<i64> = conn.query_row("SELECT MIN(id) FROM fine", [], |r| r.get(0)).map_err(sql)?;
        out["cursor_expired"] = json!(true);
        out["first_id"] = json!(first);
        out["deleted_through"] = json!(deleted);
    }
    Ok(out)
}

/// `rows_range(start, end, limit)` with optional `after`, `app`, `ip`, `port`, `iface`.
fn rows_range(conn: &Connection, req: &Value) -> Result<Value, String> {
    let (start, end) = range(req)?;
    let limit = int_arg(req, "limit", 1000, 1, MAX_ROWS)?;
    let after = int_arg(req, "after", 0, 0, i64::MAX)?;
    let mut w = vec!["f.t >= ?".to_string(), "f.t < ?".into(), "f.id > ?".into()];
    let mut args = vec![SqlValue::Integer(start), SqlValue::Integer(end), SqlValue::Integer(after)];
    if let Some(app) = req.get("app").and_then(Value::as_i64) {
        w.push("f.app = ?".into());
        args.push(SqlValue::Integer(app));
    }
    if let Some(ip) = req.get("ip").and_then(Value::as_str) {
        let ip: IpAddr = ip.parse().map_err(|_| "ip: not an IP address")?;
        w.push("h.ip = ?".into());
        args.push(SqlValue::Text(net::canonical(ip).to_string()));
    }
    if let Some(port) = req.get("port").and_then(Value::as_i64) {
        w.push("f.port = ?".into());
        args.push(SqlValue::Integer(port));
    }
    if let Some(iface) = req.get("iface").and_then(Value::as_str) {
        let c = IfClass::parse(iface).ok_or("iface: unknown class")?;
        w.push("f.iface = ?".into());
        args.push(SqlValue::Integer(c as i64));
    }
    let (rows, truncated, last) = query_rows(conn, &w.join(" AND "), args, limit)?;
    let (from, _) = fine_span(conn)?;
    Ok(json!({
        "rows": rows,
        "truncated": truncated,
        "next_after": last,
        "retention_from": from.map(timeutil::rfc3339),
        "complete_coverage": fine_covers(conn, start, from),
        "gaps": gap_list(conn, start, end)?,
    }))
}

fn gap_list(conn: &Connection, start: i64, end: i64) -> Result<Vec<Value>, String> {
    let mut st = conn.prepare("SELECT start, end, reason FROM gaps WHERE end > ?1 AND start < ?2 ORDER BY start LIMIT 10000").map_err(sql)?;
    let v = st
        .query_map([start, end], |r| Ok(json!([timeutil::rfc3339(r.get(0)?), timeutil::rfc3339(r.get(1)?), r.get::<_, String>(2)?])))
        .map_err(sql)?
        .collect::<Result<_, _>>()
        .map_err(sql)?;
    Ok(v)
}

fn gaps_op(conn: &Connection, req: &Value) -> Result<Value, String> {
    let (start, end) = range(req)?;
    Ok(json!({ "gaps": gap_list(conn, start, end)? }))
}

fn app_json(r: &rusqlite::Row) -> rusqlite::Result<Value> {
    Ok(json!({
        "id": r.get::<_, i64>(0)?,
        "key": r.get::<_, String>(1)?,
        "kind": r.get::<_, String>(2)?,
        "name": r.get::<_, String>(3)?,
        "path": r.get::<_, Option<String>>(4)?,
        "publisher": r.get::<_, Option<String>>(5)?,
        "product": r.get::<_, Option<String>>(6)?,
        "version": r.get::<_, Option<String>>(7)?,
        "sha256": r.get::<_, Option<String>>(8)?,
        "service": r.get::<_, Option<String>>(9)?,
        "signed": r.get::<_, bool>(10)?,
        "first_seen": timeutil::rfc3339(r.get(11)?),
        "last_seen": timeutil::rfc3339(r.get(12)?),
    }))
}

const APP_SELECT: &str = "SELECT id, key, kind, name, path, publisher, product, version, sha256, service, signed, first_seen, last_seen FROM apps";

/// `apps(ids)`: identities; no ids lists all (bounded).
fn apps(conn: &Connection, req: &Value) -> Result<Value, String> {
    let ids: Vec<i64> = req.get("ids").and_then(Value::as_array).map(|a| a.iter().filter_map(Value::as_i64).take(MAX_ROWS as usize).collect()).unwrap_or_default();
    let (where_sql, args): (String, Vec<SqlValue>) = if ids.is_empty() {
        (String::new(), Vec::new())
    } else {
        (format!(" WHERE id IN ({})", vec!["?"; ids.len()].join(",")), ids.iter().map(|&i| SqlValue::Integer(i)).collect())
    };
    let mut st = conn.prepare(&format!("{APP_SELECT}{where_sql} ORDER BY id LIMIT {}", MAX_ROWS + 1)).map_err(sql)?;
    let mut list: Vec<Value> = st.query_map(params_from_iter(args), app_json).map_err(sql)?.collect::<Result<_, _>>().map_err(sql)?;
    let truncated = list.len() as i64 > MAX_ROWS;
    list.truncate(MAX_ROWS as usize);
    Ok(json!({ "apps": list, "truncated": truncated }))
}

/// A tier and the keys covering [start, end).
struct TierRange {
    tier: &'static str,
    lo: i64,
    /// Inclusive for day/month keys, exclusive for minute/hour times.
    hi: i64,
    inclusive: bool,
}

fn pick_tier(conn: &Connection, req: &Value, start: i64, end: i64, ctx: &Context, f: &Filter) -> Result<TierRange, String> {
    let ret = ctx.retention;
    let tier = match req.get("tier").and_then(Value::as_str) {
        _ if f.needs_fine() => "fine",
        Some("fine") => "fine",
        Some("minute") => "minute",
        Some("hour") => "hour",
        Some("day") => "day",
        Some("month") => "month",
        Some(other) => return Err(format!("tier: unknown {other}")),
        None => {
            let span = end - start;
            if start >= ctx.now - ret.minute_hours * 3600 && span <= 6 * 3600 {
                "minute"
            } else if start >= ctx.now - ret.hour_days * 86_400 && span <= 14 * 86_400 {
                "hour"
            } else if start >= ctx.now - ret.day_days * 86_400 && span <= 400 * 86_400 {
                "day"
            } else {
                "month"
            }
        }
    };
    if tier == "fine" && !fine_covered(conn, start, ctx)?.0 {
        return Err(filter::TOO_OLD.into());
    }
    let mut days = LocalDays::default();
    Ok(match tier {
        "fine" => TierRange { tier, lo: start, hi: end, inclusive: false },
        "minute" => TierRange { tier, lo: start.div_euclid(60) * 60, hi: end, inclusive: false },
        "hour" => TierRange { tier, lo: start.div_euclid(3600) * 3600, hi: end, inclusive: false },
        "day" => TierRange { tier, lo: days.day(start), hi: days.day(end - 1), inclusive: true },
        _ => TierRange { tier, lo: days.day(start) / 100, hi: days.day(end - 1) / 100, inclusive: true },
    })
}

fn key_label(tier: &str, k: i64) -> String {
    match tier {
        "day" => format!("{:04}-{:02}-{:02}", k / 10_000, k / 100 % 100, k % 100),
        "month" => format!("{:04}-{:02}", k / 100, k % 100),
        _ => timeutil::rfc3339(k),
    }
}

fn tier_where(tr: &TierRange, col: &str) -> String {
    format!("{col} >= {} AND {col} {} {}", tr.lo, if tr.inclusive { "<=" } else { "<" }, tr.hi)
}

fn tier_coverage(conn: &Connection, tier: &str) -> Result<Option<i64>, String> {
    conn.query_row(&format!("SELECT MIN(t) FROM {tier}"), [], |r| r.get(0)).map_err(sql)
}

fn io(rx: i64, tx: i64) -> Value {
    json!({"in": rx, "out": tx})
}

/// `usage(start, end)`: per-app totals from one tier.
fn usage(conn: &Connection, req: &Value, ctx: &Context) -> Result<Value, String> {
    let (start, end) = range(req)?;
    let f = Filter::of(conn, req)?;
    let tr = pick_tier(conn, req, start, end, ctx, &f)?;
    let mut st = conn
        .prepare(&format!(
            "SELECT u.app, a.name, a.kind, u.iface, SUM(u.rx), SUM(u.tx) FROM {} u JOIN apps a ON a.id = u.app WHERE {}{} GROUP BY u.app, u.iface",
            tr.tier,
            tier_where(&tr, "u.t"),
            f.sql("u")
        ))
        .map_err(sql)?;
    let mut apps: std::collections::BTreeMap<i64, (String, String, i64, i64, Map<String, Value>)> = Default::default();
    let mut totals = [[0i64; 2]; 5];
    let (mut net_rx, mut net_tx) = (0i64, 0i64);
    let rows = st.query_map([], |r| Ok((r.get::<_, i64>(0)?, r.get::<_, String>(1)?, r.get::<_, String>(2)?, r.get::<_, i64>(3)?, r.get::<_, i64>(4)?, r.get::<_, i64>(5)?))).map_err(sql)?;
    for row in rows {
        let (app, name, kind, iface, rx, tx) = row.map_err(sql)?;
        let class = IfClass::from_i64(iface);
        let e = apps.entry(app).or_insert_with(|| (name, kind.clone(), 0, 0, Map::new()));
        e.4.insert(class.name().into(), io(rx, tx));
        totals[class as usize][0] += rx;
        totals[class as usize][1] += tx;
        if class != IfClass::Loopback {
            e.2 += rx;
            e.3 += tx;
            if kind != "tunnel" {
                net_rx += rx;
                net_tx += tx;
            }
        }
    }
    let mut list: Vec<Value> = apps
        .into_iter()
        .map(|(id, (name, kind, rx, tx, by))| json!({"app": id, "name": name, "kind": kind, "in": rx, "out": tx, "by_iface": by}))
        .collect();
    list.sort_by_key(|v| -(v["in"].as_i64().unwrap_or(0) + v["out"].as_i64().unwrap_or(0)));
    let totals: Map<String, Value> = IfClass::ALL.iter().map(|c| (c.name().to_string(), io(totals[*c as usize][0], totals[*c as usize][1]))).collect();
    Ok(json!({
        "tier": tr.tier,
        "from": key_label(tr.tier, tr.lo),
        "to": if tr.inclusive { key_label(tr.tier, tr.hi) } else { timeutil::rfc3339(tr.hi) },
        "coverage_from": tier_coverage(conn, tr.tier)?.map(|k| key_label(tr.tier, k)),
        "apps": list,
        "totals": totals,
        "network_total": io(net_rx, net_tx),
        "network_total_excludes": ["loopback", "tunnel overhead"],
        "left_out": crate::options::Options::load(conn).left_out(),
        "gaps": gap_list(conn, start, end)?,
    }))
}

/// The app filter of `series` and `ports`: one app, or every app except
/// tunnel overhead.
fn app_filter(alias: &str, app: Option<i64>) -> String {
    match app {
        Some(a) => format!("{alias}.app = {a}"),
        None => format!("{alias}.app NOT IN (SELECT id FROM apps WHERE kind = 'tunnel')"),
    }
}

/// The fine tier is kept for `start` (retention) and holds it (nothing older
/// deleted); also the oldest fine row.
fn fine_covered(conn: &Connection, start: i64, ctx: &Context) -> Result<(bool, Option<i64>), String> {
    let (from, _) = fine_span(conn)?;
    Ok((start >= ctx.now - ctx.retention.fine_days * 86_400 && fine_covers(conn, start, from), from))
}

/// `series(start, end, app?, tier?, step?)`: bucketed in/out from one tier,
/// loopback excluded; without `app`, tunnel overhead is excluded too. With
/// `step` (5-3600 s, range at most 6 h) the buckets come from the fine tier.
fn series(conn: &Connection, req: &Value, ctx: &Context) -> Result<Value, String> {
    let (start, end) = range(req)?;
    let app = req.get("app").and_then(Value::as_i64);
    let f = Filter::of(conn, req)?;
    if let Some(step) = req.get("step").filter(|v| !v.is_null()) {
        let step = step.as_i64().ok_or("step: not an integer")?;
        if !(5..=3600).contains(&step) {
            return Err("step: must be 5 to 3600 seconds".into());
        }
        if end - start > 6 * 3600 {
            return Err("step needs a range of at most 6 hours".into());
        }
        let mut st = conn
            .prepare(&format!(
                "SELECT (f.t / {step}) * {step} AS b, SUM(f.rx), SUM(f.tx) FROM fine f WHERE f.t >= {start} AND f.t < {end} AND f.iface != 3 AND {}{} GROUP BY b ORDER BY b",
                app_filter("f", app),
                f.sql("f")
            ))
            .map_err(sql)?;
        let points: Vec<Value> = st
            .query_map([], |r| Ok(json!([timeutil::rfc3339(r.get(0)?), r.get::<_, i64>(1)?, r.get::<_, i64>(2)?])))
            .map_err(sql)?
            .collect::<Result<_, _>>()
            .map_err(sql)?;
        let (covered, from) = fine_covered(conn, start, ctx)?;
        return Ok(json!({
            "tier": "fine",
            "step": step,
            "app": app,
            "points": points,
            "coverage_from": from.map(timeutil::rfc3339),
            "covered": covered,
            "gaps": gap_list(conn, start, end)?,
        }));
    }
    let tr = pick_tier(conn, req, start, end, ctx, &f)?;
    let filter = app_filter("u", app) + &f.sql("u");
    // Per-second rows are too many points: minutes, or hours on a longer range.
    let key = match tr.tier {
        "fine" if end - start <= 6 * 3600 => "u.t / 60 * 60",
        "fine" => "u.t / 3600 * 3600",
        _ => "u.t",
    };
    let mut st = conn
        .prepare(&format!("SELECT {key} AS k, SUM(u.rx), SUM(u.tx) FROM {} u WHERE {} AND u.iface != 3 AND {filter} GROUP BY k ORDER BY k", tr.tier, tier_where(&tr, "u.t")))
        .map_err(sql)?;
    let points: Vec<Value> = st
        .query_map([], |r| Ok(json!([key_label(tr.tier, r.get(0)?), r.get::<_, i64>(1)?, r.get::<_, i64>(2)?])))
        .map_err(sql)?
        .collect::<Result<_, _>>()
        .map_err(sql)?;
    Ok(json!({
        "tier": tr.tier,
        "app": app,
        "points": points,
        "coverage_from": tier_coverage(conn, tr.tier)?.map(|k| key_label(tr.tier, k)),
        "gaps": gap_list(conn, start, end)?,
    }))
}

/// `hosts(start, end, app?, limit?)`: top remote hosts, from the fine tier
/// when it covers the range, else from the daily top-hosts table.
fn hosts(conn: &Connection, req: &Value, ctx: &Context) -> Result<Value, String> {
    let (start, end) = range(req)?;
    let limit = int_arg(req, "limit", 50, 1, MAX_ROWS)?;
    let f = Filter::of(conn, req)?;
    let app = req.get("app").and_then(Value::as_i64);
    let (from, _) = fine_span(conn)?;
    let use_fine = start >= ctx.now - ctx.retention.fine_days * 86_400 && fine_covers(conn, start, from);
    if f.needs_fine() && !use_fine {
        return Err(filter::TOO_OLD.into());
    }
    let app_filter = app.map(|a| format!(" AND x.app = {a}")).unwrap_or_default() + &f.sql("x");
    // One pass over the range: every host's totals feed the per-scope totals, the largest `limit` are listed.
    let (source, sql_text) = if use_fine {
        (
            "fine",
            format!(
                "SELECT h.ip, n.name, SUM(x.rx), SUM(x.tx), GROUP_CONCAT(DISTINCT x.port), GROUP_CONCAT(DISTINCT x.app) FROM fine x JOIN hosts h ON h.id = x.host LEFT JOIN names n ON n.id = x.name
                 WHERE x.t >= {start} AND x.t < {end}{app_filter} GROUP BY x.host ORDER BY SUM(x.rx) + SUM(x.tx) DESC"
            ),
        )
    } else {
        let mut days = LocalDays::default();
        let (lo, hi) = (days.day(start), days.day(end - 1));
        (
            "day_hosts",
            format!(
                "SELECT COALESCE(h.ip, 'other'), n.name, SUM(x.rx), SUM(x.tx), NULL, GROUP_CONCAT(DISTINCT x.app) FROM day_hosts x LEFT JOIN hosts h ON h.id = x.host LEFT JOIN names n ON n.id = x.name
                 WHERE x.t >= {lo} AND x.t <= {hi}{app_filter} GROUP BY x.host ORDER BY SUM(x.rx) + SUM(x.tx) DESC"
            ),
        )
    };
    let mut scopes: std::collections::BTreeMap<&'static str, (i64, i64)> = Default::default();
    let mut list: Vec<Value> = Vec::new();
    let mut st = conn.prepare(&sql_text).map_err(sql)?;
    let mut rows = st.query([]).map_err(sql)?;
    while let Some(r) = rows.next().map_err(sql)? {
        let ip: String = r.get(0).map_err(sql)?;
        let scope = ip.parse::<IpAddr>().map(|a| net::scope(&a)).unwrap_or("other");
        let (rx, tx): (i64, i64) = (r.get(2).map_err(sql)?, r.get(3).map_err(sql)?);
        let e = scopes.entry(scope).or_default();
        e.0 += rx;
        e.1 += tx;
        if list.len() as i64 >= limit {
            continue;
        }
        let ports: Option<String> = r.get(4).map_err(sql)?;
        // NET-48: the apps that used the host in the range, for the map's country list
        let apps: Option<String> = r.get(5).map_err(sql)?;
        let apps: Vec<i64> = apps.map(|p| p.split(',').filter_map(|x| x.parse::<i64>().ok()).collect()).unwrap_or_default();
        list.push(json!({"ip": ip, "name": r.get::<_, Option<String>>(1).map_err(sql)?, "scope": scope, "in": rx, "out": tx,
            "ports": ports.map(|p| p.split(',').filter_map(|x| x.parse::<i64>().ok()).collect::<Vec<_>>()), "apps": apps}));
    }
    drop(rows);
    let scopes: Map<String, Value> = scopes.into_iter().map(|(k, (rx, tx))| (k.to_string(), io(rx, tx))).collect();
    Ok(json!({ "source": source, "app": app, "hosts": list, "scopes": scopes, "gaps": gap_list(conn, start, end)? }))
}

fn query_type_name(qtype: i64) -> String {
    match qtype {
        1 => "A", 5 => "CNAME", 12 => "PTR", 15 => "MX", 16 => "TXT",
        28 => "AAAA", 33 => "SRV", 64 => "SVCB", 65 => "HTTPS", 255 => "ANY",
        _ => return qtype.to_string(),
    }.into()
}

/// Lookup spans overlapping [start, end). At the boundaries a span keeps
/// its original count and bounds: individual timestamps are not stored.
fn lookups(conn: &Connection, req: &Value) -> Result<Value, String> {
    let (start, end) = range(req)?;
    let limit = int_arg(req, "limit", 1000, 1, MAX_ROWS)?;
    let detail = match req.get("detail") {
        None | Some(Value::Null) => false,
        Some(v) => v.as_bool().ok_or("detail: not a boolean")?,
    };
    let mut filter = String::from("l.t >= ? AND l.t < ? AND l.last >= ? AND l.first < ?");
    let mut args = vec![SqlValue::Integer(start.saturating_sub(59)), SqlValue::Integer(end), SqlValue::Integer(start), SqlValue::Integer(end)];
    if let Some(app) = req.get("app").filter(|v| !v.is_null()) {
        filter.push_str(" AND l.app = ?");
        args.push(SqlValue::Integer(app.as_i64().ok_or("app: not an integer")?));
    }
    if let Some(names) = req.get("names").filter(|v| !v.is_null()) {
        let names = names.as_array().ok_or("names: expected an array")?;
        if names.len() > MAX_ROWS as usize {
            return Err(format!("names: at most {MAX_ROWS} entries"));
        }
        if names.is_empty() {
            filter.push_str(" AND 0");
        } else {
            filter.push_str(&format!(" AND n.name IN ({})", vec!["?"; names.len()].join(",")));
            for name in names {
                let name = name.as_str().ok_or("names: expected strings")?;
                args.push(SqlValue::Text(name.trim_end_matches('.').to_ascii_lowercase()));
            }
        }
    }
    let source = format!("FROM lookups l JOIN names n ON n.id = l.name WHERE {filter}");
    let statement = if detail {
        format!("SELECT l.app, n.name, l.qtype, l.outcome, l.count, l.first, l.last, 0 {source}
                 ORDER BY l.last DESC, n.name, l.app, l.qtype, l.outcome DESC LIMIT ?")
    } else {
        format!("SELECT app, name, qtype, outcome, total, first_seen, last_seen, failed FROM (
                   SELECT l.app, n.name, l.qtype, l.outcome, SUM(l.count) OVER grp AS total,
                          MIN(l.first) OVER grp AS first_seen, MAX(l.last) OVER grp AS last_seen,
                          SUM(CASE WHEN l.outcome >= {} THEN l.count ELSE 0 END) OVER grp AS failed,
                          ROW_NUMBER() OVER (grp ORDER BY l.last DESC, l.outcome DESC) AS latest
                   {source} WINDOW grp AS (PARTITION BY l.app, l.name, l.qtype)
                 ) WHERE latest = 1 ORDER BY total DESC, name, app, qtype LIMIT ?", LookupOutcome::NxDomain as i64)
    };
    args.push(SqlValue::Integer(limit + 1));
    let mut st = conn.prepare(&statement).map_err(sql)?;
    let mut list: Vec<Value> = st.query_map(params_from_iter(args), |r| {
        let mut row = json!({
            "app": r.get::<_, i64>(0)?, "name": r.get::<_, String>(1)?, "type": query_type_name(r.get(2)?),
            "outcome": LookupOutcome::label(r.get(3)?), "count": r.get::<_, i64>(4)?,
            "first": r.get::<_, i64>(5)?, "last": r.get::<_, i64>(6)?,
        });
        if !detail {
            row["failed"] = json!(r.get::<_, i64>(7)?);
        }
        Ok(row)
    }).map_err(sql)?.collect::<Result<_, _>>().map_err(sql)?;
    let truncated = list.len() as i64 > limit;
    list.truncate(limit as usize);
    if detail {
        Ok(json!({"spans": list, "truncated": truncated}))
    } else {
        Ok(json!({"lookups": list, "truncated": truncated, "gaps": gap_list(conn, start, end)?}))
    }
}

/// `ports(start, end, app?, limit?)`: in/out per protocol and remote port
/// from the fine tier; `covered` is false when the range is older than it.
fn ports(conn: &Connection, req: &Value, ctx: &Context) -> Result<Value, String> {
    let (start, end) = range(req)?;
    let limit = int_arg(req, "limit", 50, 1, 500)?;
    let app = req.get("app").and_then(Value::as_i64);
    let mut st = conn
        .prepare(&format!(
            "SELECT f.proto, f.port, SUM(f.rx), SUM(f.tx) FROM fine f WHERE f.t >= {start} AND f.t < {end} AND f.iface != 3 AND {}{}
             GROUP BY f.proto, f.port ORDER BY SUM(f.rx) + SUM(f.tx) DESC, f.proto, f.port LIMIT {limit}",
            app_filter("f", app),
            Filter::of(conn, req)?.sql("f")
        ))
        .map_err(sql)?;
    let list: Vec<Value> = st
        .query_map([], |r| Ok(json!({"proto": proto_name(r.get(0)?), "port": r.get::<_, i64>(1)?, "in": r.get::<_, i64>(2)?, "out": r.get::<_, i64>(3)?})))
        .map_err(sql)?
        .collect::<Result<_, _>>()
        .map_err(sql)?;
    let (covered, from) = fine_covered(conn, start, ctx)?;
    Ok(json!({"app": app, "ports": list, "coverage_from": from.map(timeutil::rfc3339), "covered": covered}))
}

/// `app_hosts(start, end)`: per app, distinct remote hosts and the top host
/// (DNS name, else address) by bytes, from the fine tier.
fn app_hosts(conn: &Connection, req: &Value, ctx: &Context) -> Result<Value, String> {
    let (start, end) = range(req)?;
    let mut st = conn
        .prepare(&format!(
            "SELECT f.app, h.ip, MAX(n.name), SUM(f.rx), SUM(f.tx) FROM fine f JOIN hosts h ON h.id = f.host LEFT JOIN names n ON n.id = f.name
             WHERE f.t >= {start} AND f.t < {end}{} GROUP BY f.app, f.host",
            Filter::of(conn, req)?.sql("f")
        ))
        .map_err(sql)?;
    // app -> (hosts, top label, top in, top out, top address)
    let mut apps: std::collections::BTreeMap<i64, (i64, String, i64, i64, String)> = Default::default();
    let rows = st
        .query_map([], |r| Ok((r.get::<_, i64>(0)?, r.get::<_, String>(1)?, r.get::<_, Option<String>>(2)?, r.get::<_, i64>(3)?, r.get::<_, i64>(4)?)))
        .map_err(sql)?;
    for row in rows {
        let (app, ip, name, rx, tx) = row.map_err(sql)?;
        let e = apps.entry(app).or_insert((0, String::new(), -1, 0, String::new()));
        e.0 += 1;
        if rx + tx > e.2 + e.3 {
            e.1 = name.unwrap_or_else(|| ip.clone());
            e.2 = rx;
            e.3 = tx;
            e.4 = ip;
        }
    }
    let list: Vec<Value> =
        apps.into_iter().map(|(app, (n, top, rx, tx, ip))| json!({"app": app, "hosts": n, "top": top, "top_ip": ip, "top_in": rx, "top_out": tx})).collect();
    let (covered, from) = fine_covered(conn, start, ctx)?;
    Ok(json!({"apps": list, "coverage_from": from.map(timeutil::rfc3339), "covered": covered}))
}

/// `app_series(start, end, step)`: every app's download and upload per `step`
/// seconds from the fine tier (Protect's traffic charts, NET-50); loopback is out.
fn app_series(conn: &Connection, req: &Value, ctx: &Context) -> Result<Value, String> {
    let (start, end) = range(req)?;
    let step = req.get("step").and_then(Value::as_i64).ok_or("step: missing")?;
    if !(60..=86_400).contains(&step) {
        return Err("step: must be 60 to 86400 seconds".into());
    }
    if (end - start) / step > 500 {
        return Err("step: at most 500 buckets".into());
    }
    let mut st = conn
        .prepare(&format!(
            "SELECT f.app, (f.t / {step}) * {step} AS b, SUM(f.rx), SUM(f.tx) FROM fine f WHERE f.t >= {start} AND f.t < {end} AND f.iface != 3 GROUP BY f.app, b ORDER BY f.app, b"
        ))
        .map_err(sql)?;
    let mut apps: std::collections::BTreeMap<i64, Vec<Value>> = Default::default();
    let rows = st.query_map([], |r| Ok((r.get::<_, i64>(0)?, r.get::<_, i64>(1)?, r.get::<_, i64>(2)?, r.get::<_, i64>(3)?))).map_err(sql)?;
    for row in rows {
        let (app, b, rx, tx) = row.map_err(sql)?;
        apps.entry(app).or_default().push(json!([b, rx, tx]));
    }
    let list: Vec<Value> = apps.into_iter().map(|(app, points)| json!({"app": app, "points": points})).collect();
    let (covered, from) = fine_covered(conn, start, ctx)?;
    Ok(json!({"step": step, "apps": list, "coverage_from": from.map(timeutil::rfc3339), "covered": covered}))
}

/// `protect_set(app, dir, block)` and `protect_enable(on)`: only from the
/// installed Pathweft, on a writable connection of their own.
fn protect_change(op: &str, req: &Value, ctx: &Context) -> Result<Value, String> {
    if !ctx.caller_allowed {
        return Err(protect::CALLER_REFUSED.into());
    }
    let path = ctx.store_path.ok_or("the store is not writable here")?;
    let data = path.parent().ok_or("the store has no folder")?;
    if op == "protect_migrate_stage" {
        return crate::migrate::stage(req);
    }
    let conn = crate::store::open_write(path)?;
    match op {
        "protect_enable" => {
            let on = req.get("on").and_then(Value::as_bool).ok_or("on: true or false is required")?;
            return protect::enable(&conn, ctx.runner, on);
        }
        "protect_migrate_start" => return crate::migrate::start(&conn, data, path, ctx.runner, ctx.now),
        "protect_migrate_status" => return crate::migrate::status(&conn, data),
        "protect_migrate_undo" => return crate::migrate::undo(&conn, data, path, ctx.runner, req),
        "protect_migrate_backup" => return crate::migrate::backup(&conn, data, req),
        "protect_migrate_repair" => return crate::migrate::repair(&conn, data, path, ctx.runner, req, ctx.now),
        "protect_rule_remove" => return crate::folders::remove_rule(&conn, ctx.runner, req),
        "protect_folder" => {
            let root = std::env::current_exe().ok().and_then(|e| protect::installed_pathweft(&e)).and_then(|p| p.parent().map(|p| p.to_path_buf()));
            return crate::folders::change(&conn, path, ctx.runner, req, root.as_deref(), ctx.now);
        }
        _ => {}
    }
    let app = req.get("app").and_then(Value::as_i64).ok_or("app is required")?;
    let dir = req.get("dir").and_then(Value::as_str).ok_or("dir is required")?;
    let block = req.get("block").and_then(Value::as_bool).ok_or("block: true or false is required")?;
    // NET-76: allow=true with block=false adds Pathweft's allow rule.
    let allow = req.get("allow").and_then(Value::as_bool).unwrap_or(false);
    if block && allow {
        return Err("block and allow cannot both be true".into());
    }
    protect::change(&conn, ctx.runner, app, dir, block, allow, ctx.now)
}

/// `live(seconds)`: per-app bytes over the last seconds written (fine tier).
fn live(conn: &Connection, req: &Value, ctx: &Context) -> Result<Value, String> {
    let seconds = int_arg(req, "seconds", 10, 1, 300)?;
    // NET-78: the newest second up to now; a row stamped ahead of the clock must not pin the window.
    let latest: Option<i64> = conn.query_row("SELECT MAX(t) FROM fine WHERE t <= ?1", [ctx.now + 60], |r| r.get(0)).map_err(sql)?;
    let Some(latest) = latest else {
        return Ok(json!({"apps": [], "window": seconds, "latest": null}));
    };
    let from = latest - seconds + 1;
    let mut st = conn
        .prepare("SELECT f.app, a.name, a.kind, SUM(f.rx), SUM(f.tx) FROM fine f JOIN apps a ON a.id = f.app WHERE f.t BETWEEN ?1 AND ?2 GROUP BY f.app ORDER BY SUM(f.rx) + SUM(f.tx) DESC LIMIT 200")
        .map_err(sql)?;
    let list: Vec<Value> = st
        .query_map([from, latest], |r| {
            let (rx, tx): (i64, i64) = (r.get(3)?, r.get(4)?);
            Ok(json!({"app": r.get::<_, i64>(0)?, "name": r.get::<_, String>(1)?, "kind": r.get::<_, String>(2)?, "in": rx, "out": tx,
                "in_per_s": rx as f64 / seconds as f64, "out_per_s": tx as f64 / seconds as f64}))
        })
        .map_err(sql)?
        .collect::<Result<_, _>>()
        .map_err(sql)?;
    Ok(json!({"apps": list, "window": seconds, "latest": timeutil::rfc3339(latest), "lag_s": ctx.now - latest, "left_out": crate::options::Options::load(conn).left_out()}))
}

fn health(conn: &Connection, ctx: &Context) -> Result<Value, String> {
    let q = |s: &str| conn.query_row(s, [], |r| r.get::<_, i64>(0)).unwrap_or(0);
    let used = (q("PRAGMA page_count") - q("PRAGMA freelist_count")) * q("PRAGMA page_size");
    let mut tiers = Map::new();
    for tier in ["fine", "minute", "hour", "day", "month", "day_hosts", "lookups"] {
        let (lo, hi): (Option<i64>, Option<i64>) = conn.query_row(&format!("SELECT MIN(t), MAX(t) FROM {tier}"), [], |r| Ok((r.get(0)?, r.get(1)?))).map_err(sql)?;
        let label = |k: i64| match tier {
            "day" | "day_hosts" => key_label("day", k),
            "month" => key_label("month", k),
            _ => timeutil::rfc3339(k),
        };
        tiers.insert(tier.into(), json!({"from": lo.map(label), "to": hi.map(label)}));
    }
    let (first_id, last_id): (Option<i64>, Option<i64>) = conn.query_row("SELECT MIN(id), MAX(id) FROM fine", [], |r| Ok((r.get(0)?, r.get(1)?))).map_err(sql)?;
    let (from, to) = fine_span(conn)?;
    let days = match (from, to) {
        (Some(a), Some(b)) if b > a => (b - a) as f64 / 86_400.0,
        _ => 0.0,
    };
    Ok(json!({
        "runtime": (ctx.runtime)(),
        "store": {
            "used_bytes": used,
            "file_bytes": q("PRAGMA page_count") * q("PRAGMA page_size"),
            "bytes_per_day_estimate": if days >= 0.01 { Some((used as f64 / days) as i64) } else { None },
            "fine_ids": {"first": first_id, "last": last_id, "deleted_through": meta_i64(conn, "deleted_through")},
            "apps": q("SELECT COUNT(*) FROM apps"),
            "hosts": q("SELECT COUNT(*) FROM hosts"),
            "names": q("SELECT COUNT(*) FROM names"),
            "lookups": q("SELECT COUNT(*) FROM lookups"),
            "tiers": tiers,
        },
        "retention": ctx.retention,
    }))
}

#[cfg(test)]
pub mod tests {
    use super::*;
    use crate::store::{AppRecord, RowIn, Store};

    pub fn setup(name: &str) -> (Store, i64, i64) {
        let (s, a, now, _) = setup_at(name);
        (s, a, now)
    }

    fn setup_at(name: &str) -> (Store, i64, i64, std::path::PathBuf) {
        let dir = std::env::temp_dir().join(format!("pathweft-network-api-{}-{name}", std::process::id()));
        let _ = std::fs::remove_dir_all(&dir);
        std::fs::create_dir_all(&dir).unwrap();
        let mut s = Store::open(&dir.join("network.db")).unwrap();
        let (a, _) = s.app(&AppRecord { key: "path:c:\\curl.exe".into(), kind: "app".into(), name: "curl.exe".into(), ..Default::default() }, 0).unwrap();
        let (t, _) = s.app(&AppRecord { key: "bucket:tunnel-overhead".into(), kind: "tunnel".into(), name: "Tailscale tunnel overhead".into(), ..Default::default() }, 0).unwrap();
        let now = 1_796_205_601;
        let mut days = LocalDays::default();
        let row = |t: i64, app: i64, ip: &str, iface: IfClass, rx: u64, dns: Option<&str>| RowIn {
            t,
            app,
            remote: ip.parse().unwrap(),
            port: 443,
            proto: 6,
            iface,
            rx,
            tx: 1,
            dns: dns.map(Into::into),
            dns_match: dns.map(|_| 1).unwrap_or(0),
        };
        s.write(
            &[
                row(now - 30, a, "198.51.100.20", IfClass::Physical, 1000, Some("speed.cloudflare.com")),
                row(now - 20, a, "198.51.100.20", IfClass::Physical, 500, None),
                row(now - 10, t, "203.0.113.7", IfClass::Physical, 300, None),
                row(now - 10, a, "127.0.0.1", IfClass::Loopback, 99, None),
            ],
            &mut days,
        )
        .unwrap();
        s.add_gap(now - 3600, now - 3000, "service_stopped").unwrap();
        (s, a, now, dir.join("network.db"))
    }

    pub fn call(s: &Store, now: i64, req: Value) -> Value {
        call_as(s, now, req, false, None, &crate::protect::tests::Fake::default())
    }

    fn call_as(s: &Store, now: i64, req: Value, caller_allowed: bool, store_path: Option<&std::path::Path>, runner: &dyn protect::Runner) -> Value {
        let ret = Retention::default();
        let rt = || json!({"state": "test"});
        let ctx = Context { retention: &ret, now, runtime: &rt, caller_allowed, store_path, runner, live: None };
        handle(&s.conn, req.to_string().as_bytes(), &ctx)
    }

    #[test]
    fn lookups_group_and_filter_dns_only_apps_and_return_spans() {
        use crate::collector::LookupOutcome::*;
        use crate::store::LookupIn;
        let mut s = Store::open(std::path::Path::new(":memory:")).unwrap();
        let make_app = |name: &str| AppRecord { key: format!("name:{name}"), kind: "app".into(), name: name.into(), ..Default::default() };
        let a = s.app(&make_app("example.exe"), 60).unwrap().0;
        let b = s.app(&make_app("other.exe"), 60).unwrap().0;
        let row = |app, name: &str, qtype, outcome, count, first: i64, last| LookupIn {
            t: first.div_euclid(60) * 60, app, name: name.into(), qtype, outcome, count, first, last,
        };
        s.write_batch(&[], &[
            row(a, "example.com", 1, Answered, 3, 63, 65),
            row(a, "example.com", 1, NxDomain, 2, 67, 69),
            row(a, "example.com", 1, Zero, 1, 120, 120),
            row(a, "example.com", 28, Empty, 1, 63, 63),
            row(a, "other.example.com", 65400, Refused, 1, 63, 63),
            row(b, "example.com", 1, Timeout, 1, 63, 63),
        ], &mut LocalDays::default()).unwrap();
        s.add_gap(80, 90, "sleep").unwrap();
        let r = call(&s, 130, json!({"v":1,"op":"lookups","start":60,"end":130}));
        assert_eq!(r["ok"], true, "{r}");
        assert_eq!(r["lookups"].as_array().unwrap().len(), 4);
        assert_eq!(r["lookups"][0], json!({"app":a,"name":"example.com","type":"A","count":6,"failed":2,"first":63,"last":120,"outcome":"zero"}));
        assert_eq!(r["gaps"].as_array().unwrap().len(), 1);
        let r = call(&s, 130, json!({"op":"lookups","start":64,"end":120,"app":a,"names":["EXAMPLE.COM.", "missing.example.com"],"detail":true}));
        assert_eq!(r["ok"], true, "{r}");
        assert_eq!(r["spans"], json!([
            {"app":a,"name":"example.com","type":"A","count":2,"first":67,"last":69,"outcome":"nxdomain"},
            {"app":a,"name":"example.com","type":"A","count":3,"first":63,"last":65,"outcome":"answered"},
        ]));
        let r = call(&s, 130, json!({"op":"lookups","start":60,"end":130,"app":a,"names":["other.example.com"],"limit":1}));
        assert_eq!(r["lookups"][0]["type"], "65400");
        assert_eq!(r["lookups"][0]["failed"], 1);
        assert_eq!(call(&s, 130, json!({"op":"apps","ids":[a]}))["apps"][0]["name"], "example.exe");
    }

    #[test]
    fn series_step_buckets_the_fine_tier() {
        let (s, a, now) = setup("step");
        let r = call(&s, now, json!({"v": 1, "op": "series", "start": now - 60, "end": now, "step": 5}));
        assert_eq!(r["ok"], true, "{r}");
        assert_eq!(r["tier"], "fine");
        assert_eq!(r["covered"], true);
        // now - 30 and now - 20 fall in different 5 s buckets; tunnel and loopback are out.
        let p = r["points"].as_array().unwrap();
        assert_eq!(p.len(), 2);
        assert_eq!(p[0][0], timeutil::rfc3339((now - 30) / 5 * 5));
        assert_eq!(p[0][1], 1000);
        assert_eq!(p[1][1], 500);
        let r = call(&s, now, json!({"v": 1, "op": "series", "start": now - 3600, "end": now, "step": 3600, "app": a}));
        assert_eq!(r["points"].as_array().unwrap().len(), 1);
        assert_eq!(r["points"][0][1], 1500);
        assert_eq!(call(&s, now, json!({"v": 1, "op": "series", "start": now - 7 * 3600, "end": now, "step": 60}))["ok"], false);
        assert_eq!(call(&s, now, json!({"v": 1, "op": "series", "start": now - 60, "end": now, "step": 1}))["ok"], false);
    }

    #[test]
    fn ports_group_by_protocol_and_remote_port() {
        let (s, a, now) = setup("ports");
        let r = call(&s, now, json!({"v": 1, "op": "ports", "start": now - 60, "end": now}));
        assert_eq!(r["ok"], true, "{r}");
        assert_eq!(r["covered"], true);
        assert_eq!(r["ports"].as_array().unwrap().len(), 1);
        assert_eq!(r["ports"][0], json!({"proto": "tcp", "port": 443, "in": 1500, "out": 2}));
        let r = call(&s, now, json!({"v": 1, "op": "ports", "start": now - 60, "end": now, "app": a, "limit": 1}));
        assert_eq!(r["ports"][0]["in"], 1500);
        s.set_meta("deleted_through", "1").unwrap();
        let r = call(&s, now, json!({"v": 1, "op": "ports", "start": now - 120, "end": now}));
        assert_eq!(r["covered"], false);
    }

    #[test]
    fn app_hosts_counts_hosts_and_names_the_top_one() {
        let (s, a, now) = setup("apphosts");
        let r = call(&s, now, json!({"v": 1, "op": "app_hosts", "start": now - 60, "end": now}));
        assert_eq!(r["ok"], true, "{r}");
        let apps = r["apps"].as_array().unwrap();
        assert_eq!(apps.len(), 2);
        let curl = apps.iter().find(|x| x["app"] == a).unwrap();
        assert_eq!(curl["hosts"], 1);
        assert_eq!(curl["top"], "speed.cloudflare.com");
        assert_eq!(curl["top_ip"], "198.51.100.20");
        assert_eq!(curl["top_in"], 1500);
        assert_eq!(curl["top_out"], 2);
        let other = apps.iter().find(|x| x["app"] != a).unwrap();
        assert_eq!(other["top"], "203.0.113.7");
    }

    #[test]
    fn app_series_buckets_each_app() {
        let (s, a, now) = setup("appseries");
        let r = call(&s, now, json!({"v": 1, "op": "app_series", "start": now - 3600, "end": now, "step": 3600}));
        assert_eq!(r["ok"], true, "{r}");
        let apps = r["apps"].as_array().unwrap();
        let curl = apps.iter().find(|x| x["app"] == a).unwrap();
        // 1000 + 500 in, 1 + 1 out; the loopback row is out.
        let total: i64 = curl["points"].as_array().unwrap().iter().map(|p| p[1].as_i64().unwrap()).sum();
        assert_eq!(total, 1500);
        assert_eq!(curl["points"].as_array().unwrap().iter().map(|p| p[2].as_i64().unwrap()).sum::<i64>(), 2);
        assert_eq!(call(&s, now, json!({"v": 1, "op": "app_series", "start": now - 86_400, "end": now, "step": 60}))["ok"], false);
        assert_eq!(call(&s, now, json!({"v": 1, "op": "app_series", "start": now - 60, "end": now, "step": 5}))["ok"], false);
    }

    #[test]
    fn protect_changes_only_from_the_installed_pathweft() {
        let (s, a, now, path) = setup_at("protect");
        let fake = crate::protect::tests::Fake::default();
        let set = json!({"v": 1, "op": "protect_set", "app": a, "dir": "out", "block": true});
        let r = call_as(&s, now, set.clone(), false, Some(&path), &fake);
        assert_eq!(r["ok"], false);
        assert_eq!(r["error"], protect::CALLER_REFUSED);
        assert!(fake.calls.borrow().is_empty());
        // curl.exe has no path in this store: refused with a reason.
        let r = call_as(&s, now, set, true, Some(&path), &fake);
        assert_eq!(r["ok"], false);
        assert!(r["error"].as_str().unwrap().contains("no program path"), "{r}");
        let r = call_as(&s, now, json!({"v": 1, "op": "protect_enable", "on": false}), true, Some(&path), &fake);
        assert_eq!(r["ok"], true, "{r}");
        let r = call(&s, now, json!({"v": 1, "op": "protect_list"}));
        assert_eq!(r["ok"], true);
        assert_eq!(r["on"], false);
    }

    #[test]
    fn migration_and_folder_ops_only_from_the_installed_pathweft() {
        let _g = crate::migrate::tests::LOCK.lock().unwrap_or_else(|e| e.into_inner());
        crate::migrate::tests::reset_state();
        let (s, _, now, path) = setup_at("migrate");
        let fake = crate::protect::tests::Fake::default();
        for req in [
            json!({"v": 1, "op": "protect_migrate_stage", "reset": true, "removes": ["GlassWire.in.app_1"]}),
            json!({"v": 1, "op": "protect_migrate_start"}),
            json!({"v": 1, "op": "protect_migrate_status"}),
            json!({"v": 1, "op": "protect_migrate_undo", "stamp": 1}),
            json!({"v": 1, "op": "protect_migrate_backup", "stamp": 1}),
            json!({"v": 1, "op": "protect_migrate_repair", "stamp": 1, "creates": []}),
            json!({"v": 1, "op": "protect_folder", "path": "C:\\Tools", "dir": "out", "block": true}),
            json!({"v": 1, "op": "protect_rule_remove", "rule": "Pathweft Protect m1-1 in"}),
        ] {
            let r = call_as(&s, now, req.clone(), false, Some(&path), &fake);
            assert_eq!(r["error"], protect::CALLER_REFUSED, "{req}");
        }
        assert!(fake.calls.borrow().is_empty());
        let r = call_as(&s, now, json!({"v": 1, "op": "protect_migrate_stage", "reset": true, "removes": ["GlassWire.in.app_1"]}), true, Some(&path), &fake);
        assert_eq!(r["removes"], 1, "{r}");
        let r = call_as(&s, now, json!({"v": 1, "op": "protect_migrate_status"}), true, Some(&path), &fake);
        assert_eq!(r["job"]["state"], "idle", "{r}");
        assert_eq!(r["staged"]["removes"], 1);
        let r = call(&s, now, json!({"v": 1, "op": "protect_list"}));
        assert_eq!(r["extra"], json!([]));
        assert_eq!(r["folders"], json!([]));
        crate::migrate::tests::reset_state();
    }

    #[test]
    fn rows_cursor_pages_and_expiry() {
        let (s, a, now) = setup("rows");
        let r = call(&s, now, json!({"v": 1, "op": "rows", "cursor": 0, "limit": 2}));
        assert_eq!(r["ok"], true);
        assert_eq!(r["rows"].as_array().unwrap().len(), 2);
        assert_eq!(r["truncated"], true);
        assert_eq!(r["rows"][0]["dns"], "speed.cloudflare.com");
        assert_eq!(r["rows"][0]["dns_match"], "same-pid-answer");
        assert_eq!(r["rows"][0]["app"], a);
        assert_eq!(r["rows"][0]["iface"], "physical");
        let next = r["next_cursor"].as_i64().unwrap();
        let r = call(&s, now, json!({"v": 1, "op": "rows", "cursor": next, "limit": 10}));
        assert_eq!(r["rows"].as_array().unwrap().len(), 1, "loopback is not a fine row");
        assert_eq!(r["truncated"], false);
        s.set_meta("deleted_through", "2").unwrap();
        let r = call(&s, now, json!({"v": 1, "op": "rows", "cursor": 1}));
        assert_eq!(r["cursor_expired"], true);
    }

    #[test]
    fn guests_count_in_usage_without_connection_rows() {
        let (mut s, _, now) = setup("guests");
        let (g, _) = s.app(&AppRecord { key: "bucket:vethernet-guests".into(), kind: "guests".into(), name: "vEthernet guests (WSL, Hyper-V)".into(), ..Default::default() }, 0).unwrap();
        let mut days = LocalDays::default();
        s.write_totals(now - 5, g, IfClass::VEthernet, 10_000_000, 4_000, &mut days).unwrap();
        let r = call(&s, now, json!({"v": 1, "op": "usage", "start": now - 3600, "end": now}));
        let guests = r["apps"].as_array().unwrap().iter().find(|a| a["app"] == g).unwrap().clone();
        assert_eq!(guests["kind"], "guests");
        assert_eq!(guests["by_iface"]["vethernet"]["in"], 10_000_000);
        assert_eq!(r["network_total"]["in"], 1500 + 10_000_000);
        let r = call(&s, now, json!({"v": 1, "op": "rows_range", "start": now - 60, "end": now, "app": g}));
        assert_eq!(r["rows"].as_array().unwrap().len(), 0);
        let r = call(&s, now, json!({"v": 1, "op": "series", "start": now - 3600, "end": now, "tier": "day"}));
        assert_eq!(r["points"][0][1], 1500 + 10_000_000);
    }

    #[test]
    fn usage_excludes_loopback_and_tunnel_from_network_total() {
        let (s, _, now) = setup("usage");
        let r = call(&s, now, json!({"v": 1, "op": "usage", "start": now - 3600, "end": now}));
        assert_eq!(r["ok"], true, "{r}");
        assert_eq!(r["tier"], "minute");
        assert_eq!(r["network_total"]["in"], 1500);
        assert_eq!(r["totals"]["loopback"]["in"], 99);
        assert_eq!(r["totals"]["physical"]["in"], 1800);
        assert_eq!(r["gaps"].as_array().unwrap().len(), 1);
        let r = call(&s, now, json!({"v": 1, "op": "series", "start": now - 3600, "end": now, "tier": "hour"}));
        assert_eq!(r["points"][0][1], 1500);
    }

    #[test]
    fn range_filters_hosts_apps_and_errors() {
        let (s, a, now) = setup("range");
        let r = call(&s, now, json!({"v": 1, "op": "rows_range", "start": now - 25, "end": now, "ip": "198.51.100.20"}));
        assert_eq!(r["rows"].as_array().unwrap().len(), 1);
        let r = call(&s, now, json!({"v": 1, "op": "hosts", "start": now - 60, "end": now, "app": a}));
        assert_eq!(r["source"], "fine");
        assert_eq!(r["hosts"][0]["name"], "speed.cloudflare.com");
        assert_eq!(r["hosts"][0]["in"], 1500);
        assert_eq!(r["scopes"]["internet"]["in"], 1500);
        let r = call(&s, now, json!({"v": 1, "op": "hosts", "start": now - 60, "end": now, "limit": 1}));
        let listed: i64 = r["hosts"].as_array().unwrap().iter().map(|h| h["in"].as_i64().unwrap() + h["out"].as_i64().unwrap()).sum();
        let scoped: i64 = r["scopes"].as_object().unwrap().values().map(|v| v["in"].as_i64().unwrap() + v["out"].as_i64().unwrap()).sum();
        assert!(scoped >= listed);
        // NET-65: the one-pass query lists `limit` hosts and still sums every host into the scopes
        let full = call(&s, now, json!({"v": 1, "op": "hosts", "start": now - 60, "end": now}));
        assert_eq!(r["hosts"].as_array().unwrap().len(), 1);
        assert!(full["hosts"].as_array().unwrap().len() > 1);
        assert_eq!(r["scopes"], full["scopes"]);
        assert_eq!(r["hosts"][0], full["hosts"][0]);
        // NET-48: each host lists the apps that used it
        let r = call(&s, now, json!({"v": 1, "op": "hosts", "start": now - 60, "end": now}));
        let host = |ip: &str| r["hosts"].as_array().unwrap().iter().find(|h| h["ip"] == ip).unwrap().clone();
        assert_eq!(host("198.51.100.20")["apps"], json!([a]));
        let other = host("203.0.113.7")["apps"].as_array().unwrap().clone();
        assert!(other.len() == 1 && other[0] != json!(a));
        let r = call(&s, now, json!({"v": 1, "op": "apps", "ids": [a]}));
        assert_eq!(r["apps"][0]["name"], "curl.exe");
        let r = call(&s, now, json!({"v": 1, "op": "live", "seconds": 30}));
        assert_eq!(r["apps"].as_array().unwrap().len(), 2);
        s.conn.execute("INSERT INTO fine(t, app, host, port, proto, iface, rx, tx, dns_match) VALUES(?1, ?2, 1, 1, 6, 0, 9, 9, 0)", [now + 7200, a]).unwrap();
        assert_eq!(call(&s, now, json!({"v": 1, "op": "live", "seconds": 30})), r, "a row ahead of the clock changes nothing");
        assert_eq!(call(&s, now, json!({"v": 2, "op": "health"}))["ok"], false);
        assert_eq!(call(&s, now, json!({"op": "nope"}))["ok"], false);
        assert_eq!(call(&s, now, json!({"op": "usage", "start": 5, "end": 1}))["ok"], false);
        let h = call(&s, now, json!({"v": 1, "op": "health"}));
        assert_eq!(h["runtime"]["state"], "test");
        assert!(h["store"]["used_bytes"].as_i64().unwrap() > 0);
    }
}
