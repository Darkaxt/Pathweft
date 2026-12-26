//! Clearing history (NET-92): a period, for all apps or one, from every tier.
//! Coarser tiers lose exactly what the finer ones say belongs to the period.
//! Where the fine detail is gone, the period grows to whole hours, days or
//! months; `period` says so before anything is removed.
//!
//! The totals change in one transaction. The per-second rows then go in small
//! steps, so the recorder is never kept waiting; an interrupted run is taken up
//! again at the next start (`resume`).

use crate::store::Retention;
use crate::timeutil::{self, LocalDays};
use rusqlite::{params, Connection, OptionalExtension, Transaction, TransactionBehavior};
use serde::{Deserialize, Serialize};
use serde_json::{json, Value};
use std::collections::{BTreeSet, HashMap};
use std::time::Duration;

const STEP_ROWS: i64 = 20_000;
const PENDING: &str = "clearing";
/// Asks the writer, whose caches hold their ids, to drop names nothing uses any more.
pub const SWEEP: &str = "sweep_names";

#[derive(Clone, Debug, PartialEq, Serialize, Deserialize)]
struct Job {
    start: i64,
    end: i64,
    app: Option<i64>,
    /// The newest row when the totals changed: what is recorded meanwhile stays.
    through: i64,
}

fn sql(e: rusqlite::Error) -> String {
    e.to_string()
}

fn one(conn: &Connection, q: &str) -> Result<Option<i64>, String> {
    conn.query_row(q, [], |r| r.get(0)).map_err(sql)
}

/// Local midnight at or before `t`.
fn day_start(t: i64) -> i64 {
    let off = timeutil::local_offset(t);
    let guess = (t + off).div_euclid(86_400) * 86_400 - off;
    // The offset at midnight differs on a day the clocks change.
    guess + off - timeutil::local_offset(guess)
}

fn next_day(t: i64) -> i64 {
    day_start(day_start(t) + 26 * 3600)
}

fn month_start(t: i64) -> i64 {
    let mut d = day_start(t);
    let mut days = LocalDays::default();
    while days.day(d) % 100 != 1 {
        d = day_start(d - 3600);
    }
    d
}

fn next_month(t: i64) -> i64 {
    month_start(month_start(t) + 32 * 86_400)
}

fn up(t: i64, step: i64) -> i64 {
    -(-t).div_euclid(step) * step
}

fn fine_trimmed(conn: &Connection) -> Result<bool, String> {
    Ok(conn.query_row("SELECT value FROM meta WHERE key = 'deleted_through'", [], |r| r.get::<_, String>(0))
        .optional().map_err(sql)?.is_some_and(|v| v != "0"))
}

/// The period that can be removed exactly: `start` moves back and `end` on to
/// the borders of the finest tier that still holds them.
fn aligned(conn: &Connection, start: i64, end: i64, now: i64, ret: &Retention) -> Result<(i64, i64), String> {
    let end = end.min(now + 60);
    if end <= start {
        return Err("end must be after start".into());
    }
    let minutes = one(conn, "SELECT MIN(t) FROM minute")?.map_or(i64::MAX, |m| m.max(now - ret.minute_hours * 3600));
    let days = one(conn, "SELECT MIN(t) FROM day")?.unwrap_or(i64::MAX);
    let fine = one(conn, "SELECT MIN(t) FROM fine")?.unwrap_or(i64::MAX);
    let trimmed = fine_trimmed(conn)?;
    let mut keys = LocalDays::default();
    let mut border = |t: i64, on: bool| {
        // Daily host and adapter totals cannot be split once their detail is gone.
        let inside = if on { t - 1 } else { t };
        let midnight = day_start(t);
        let detail_from = if on { start.max(midnight) } else { t }.div_euclid(60) * 60;
        if inside >= minutes && detail_from >= minutes.div_euclid(60) * 60 && (!trimmed || detail_from >= fine) {
            if on { up(t, 60) } else { t.div_euclid(60) * 60 }
        } else if keys.day(inside) >= days {
            if on && midnight != t { next_day(t) } else { midnight }
        } else if on && month_start(t) != t {
            next_month(t)
        } else {
            month_start(t)
        }
    };
    Ok((border(start, false), border(end, true)))
}

fn times(req: &Value) -> Result<(i64, i64), String> {
    let get = |n: &str| req.get(n).and_then(Value::as_i64).ok_or_else(|| format!("{n} is required"));
    Ok((get("start")?.max(0), get("end")?))
}

/// `clear_period(start, end)`: what `clear` would really remove.
pub fn period(conn: &Connection, req: &Value, now: i64, ret: &Retention) -> Result<Value, String> {
    let (s, e) = times(req)?;
    let (s, e) = aligned(conn, s, e, now, ret)?;
    let pending = conn.query_row("SELECT 1 FROM meta WHERE key IN (?1, ?2)", [PENDING, SWEEP], |_| Ok(())).optional().map_err(sql)?.is_some();
    Ok(json!({"start": s, "end": e, "running": pending}))
}

type Cells = HashMap<(i64, i64, i64), (i64, i64)>;

fn cells(conn: &Connection, q: &str, out: &mut Cells, key: &mut dyn FnMut(i64) -> i64) -> Result<(), String> {
    let mut st = conn.prepare(q).map_err(sql)?;
    let mut rows = st.query([]).map_err(sql)?;
    while let Some(r) = rows.next().map_err(sql)? {
        let c = out.entry((key(r.get(0).map_err(sql)?), r.get(1).map_err(sql)?, r.get(2).map_err(sql)?)).or_default();
        c.0 += r.get::<_, i64>(3).map_err(sql)?;
        c.1 += r.get::<_, i64>(4).map_err(sql)?;
    }
    Ok(())
}

/// Takes `less` off the rows of a tier; what reaches nothing is removed.
fn subtract(conn: &Connection, tier: &str, less: &Cells) -> Result<(), String> {
    for ((t, app, iface), (rx, tx)) in less {
        conn.execute(&format!("UPDATE {tier} SET rx = MAX(rx - ?4, 0), tx = MAX(tx - ?5, 0) WHERE t = ?1 AND app = ?2 AND iface = ?3"), params![t, app, iface, rx, tx]).map_err(sql)?;
        conn.execute(&format!("DELETE FROM {tier} WHERE t = ?1 AND app = ?2 AND iface = ?3 AND rx = 0 AND tx = 0"), params![t, app, iface]).map_err(sql)?;
    }
    Ok(())
}

/// The totals, hosts, events and gaps of the period, in one transaction.
fn totals(tx: Transaction<'_>, (s, e): (i64, i64), app: Option<i64>) -> Result<Job, String> {
    let job = Job { start: s, end: e, app, through: one(&tx, "SELECT MAX(id) FROM fine")?.unwrap_or(0) };
    let of = |a: &str| job.app.map_or(String::new(), |id| format!(" AND {a}app = {id}"));
    let app = of("");
    let mut days = LocalDays::default();

    // Hours only partly inside, from their minutes.
    let mut hour_part = Cells::new();
    let edges: BTreeSet<i64> = [s, e].into_iter().filter(|t| t.rem_euclid(3600) != 0).map(|t| t.div_euclid(3600) * 3600).collect();
    for h in &edges {
        cells(&tx, &format!("SELECT {h}, app, iface, SUM(rx), SUM(tx) FROM minute WHERE t >= {} AND t < {}{app} GROUP BY app, iface", s.max(*h), e.min(h + 3600)), &mut hour_part, &mut |t| t)?;
    }
    let (h0, h1) = (up(s, 3600), e.div_euclid(3600) * 3600);

    // Days only partly inside, from their hours.
    let part_days: BTreeSet<i64> = [s, e].into_iter().filter(|t| day_start(*t) != *t).map(day_start).collect();
    let mut day_part = Cells::new();
    for d in &part_days {
        let key = days.day(*d);
        cells(&tx, &format!("SELECT {key}, app, iface, SUM(rx), SUM(tx) FROM hour WHERE t >= {} AND t < {}{app} GROUP BY app, iface", h0.max(*d), h1.min(next_day(*d))), &mut day_part, &mut |t| t)?;
        for ((_, a, i), v) in hour_part.iter().filter(|((h, ..), _)| days.day(*h) == key) {
            let c = day_part.entry((key, *a, *i)).or_default();
            c.0 += v.0;
            c.1 += v.1;
        }
    }
    let part_keys: BTreeSet<i64> = part_days.iter().map(|d| days.day(*d)).collect();
    let not_part = if part_keys.is_empty() { String::new() } else { format!(" AND t NOT IN ({})", part_keys.iter().map(|k| k.to_string()).collect::<Vec<_>>().join(",")) };
    let whole_days = format!("t >= {} AND t <= {}{not_part}", days.day(s), days.day(e - 1));

    // Months only partly inside, from their days.
    let (m0, m1) = (days.day(s) / 100, days.day(e - 1) / 100);
    let part_months: BTreeSet<i64> = [(m0, month_start(s) != s), (m1, month_start(e) != e)].into_iter().filter(|m| m.1).map(|m| m.0).collect();
    let mut month_part: Cells = Cells::new();
    for ((d, a, i), v) in day_part.iter().filter(|((d, ..), _)| part_months.contains(&(d / 100))) {
        let c = month_part.entry((d / 100, *a, *i)).or_default();
        c.0 += v.0;
        c.1 += v.1;
    }
    for m in &part_months {
        cells(&tx, &format!("SELECT {m}, app, iface, SUM(rx), SUM(tx) FROM day WHERE {whole_days} AND t / 100 = {m}{app} GROUP BY app, iface"), &mut month_part, &mut |t| t)?;
    }
    let whole_months = (m0..=m1).filter(|m| (1..=12).contains(&(m % 100)) && !part_months.contains(m)).map(|m| m.to_string()).collect::<Vec<_>>().join(",");

    // Hosts of a day that is partly inside: known per second for the fine days, else the day's go.
    let fine_from = one(&tx, "SELECT MIN(t) FROM fine")?;
    let trimmed = fine_trimmed(&tx)?;
    for d in &part_days {
        let (lo, hi, key) = (s.max(*d), e.min(next_day(*d)), days.day(*d));
        if trimmed && fine_from.is_none_or(|f| f > lo) {
            tx.execute(&format!("DELETE FROM day_hosts WHERE t = {key}{app}"), []).map_err(sql)?;
            continue;
        }
        let mut less = Cells::new();
        cells(&tx, &format!("SELECT {key}, app, host, SUM(rx), SUM(tx) FROM fine WHERE t >= {lo} AND t < {hi}{app} GROUP BY app, host"), &mut less, &mut |t| t)?;
        for ((t, a, host), (rx, tb)) in less {
            // A finished day keeps only its largest hosts; the others are in host 0.
            for h in [host, 0] {
                if tx.execute("UPDATE day_hosts SET rx = MAX(rx - ?4, 0), tx = MAX(tx - ?5, 0) WHERE t = ?1 AND app = ?2 AND host = ?3", params![t, a, h, rx, tb]).map_err(sql)? > 0 {
                    break;
                }
            }
        }
        tx.execute(&format!("DELETE FROM day_hosts WHERE t = {key} AND rx = 0 AND tx = 0{app}"), []).map_err(sql)?;
    }

    let minute = s.div_euclid(60) * 60;
    let mut run = vec![
        format!("DELETE FROM minute WHERE t >= {minute} AND t < {e}{app}"),
        format!("DELETE FROM hour WHERE t >= {h0} AND t < {h1}{app}"),
        format!("DELETE FROM day WHERE {whole_days}{app}"),
        format!("DELETE FROM month WHERE t IN ({whole_months}){app}"),
        format!("DELETE FROM day_hosts WHERE {whole_days}{app}"),
        format!("DELETE FROM events WHERE last >= {s} AND t < {e}{app}"),
    ];
    if job.app.is_none() {
        // Adapter totals per minute are kept as long as the minutes.
        for d in &part_days {
            let (lo, hi, key) = (s.max(*d), e.min(next_day(*d)), days.day(*d));
            run.push(format!(
                "UPDATE adapters_day SET rx = MAX(rx - COALESCE((SELECT SUM(a.rx) FROM adapters a WHERE a.luid = adapters_day.luid AND a.t >= {lo} AND a.t < {hi}), 0), 0),
                 tx = MAX(tx - COALESCE((SELECT SUM(a.tx) FROM adapters a WHERE a.luid = adapters_day.luid AND a.t >= {lo} AND a.t < {hi}), 0), 0) WHERE t = {key}"
            ));
        }
        run.push(format!("DELETE FROM adapters WHERE t >= {minute} AND t < {e}"));
        run.push(format!("DELETE FROM adapters_day WHERE {whole_days}"));
        let earlier = one(&tx, &format!("SELECT MIN(t) FROM month WHERE t < {m0} OR (t = {m0} AND {})", i64::from(part_months.contains(&m0))))?;
        let everything = earlier.is_none() || (one(&tx, "SELECT MIN(t) FROM hour")?.is_none_or(|h| h >= s) && one(&tx, "SELECT MIN(t) FROM day")?.is_none_or(|d| d >= days.day(s)));
        if everything {
            // History now starts at the end of the period; there is nothing before it to be missing.
            run.push(format!("DELETE FROM gaps WHERE start < {e}"));
            if let Some(last) = one(&tx, &format!("SELECT MAX(id) FROM fine WHERE t < {e}"))? {
                run.push(format!("INSERT OR REPLACE INTO meta(key, value) VALUES('deleted_through', MAX({last}, COALESCE((SELECT CAST(value AS INTEGER) FROM meta WHERE key = 'deleted_through'), 0)))"));
            }
        } else {
            run.push(format!("INSERT INTO gaps(start, end, reason) VALUES({s}, {e}, 'cleared')"));
        }
    }
    for q in &run {
        tx.execute_batch(q).map_err(|x| format!("{x}: {q}"))?;
    }
    subtract(&tx, "hour", &hour_part)?;
    subtract(&tx, "day", &day_part)?;
    subtract(&tx, "month", &month_part)?;
    tx.execute("INSERT OR REPLACE INTO meta(key, value) VALUES(?1, ?2)", params![PENDING, serde_json::to_string(&job).map_err(|e| e.to_string())?]).map_err(sql)?;
    tx.commit().map_err(sql)?;
    Ok(job)
}

/// The per-second rows and the DNS lookups, in steps that let the recorder write between them.
fn rows(conn: &Connection, job: &Job, pause: Duration) -> Result<usize, String> {
    let app = job.app.map_or(String::new(), |id| format!(" AND app = {id}"));
    let q = format!("DELETE FROM fine WHERE id IN (SELECT id FROM fine WHERE t >= ?1 AND t < ?2 AND id <= ?3{app} LIMIT {STEP_ROWS})");
    let mut removed = 0;
    loop {
        let n = conn.execute(&q, [job.start, job.end, job.through]).map_err(sql)?;
        removed += n;
        if (n as i64) < STEP_ROWS {
            break;
        }
        std::thread::sleep(pause);
    }
    let mut from = job.start.div_euclid(60) * 60;
    loop {
        let next: Option<i64> = conn.query_row("SELECT MIN(t) FROM lookups WHERE t >= ?1 AND t < ?2", [from, job.end], |r| r.get(0)).map_err(sql)?;
        let Some(next) = next else { break };
        from = next + 6 * 3600;
        conn.execute(&format!("DELETE FROM lookups WHERE t >= ?1 AND t < ?2{app}"), [next, from.min(job.end)]).map_err(sql)?;
        std::thread::sleep(pause);
    }
    let tx = conn.unchecked_transaction().map_err(sql)?;
    tx.execute("DELETE FROM meta WHERE key = ?1", [PENDING]).map_err(sql)?;
    tx.execute("INSERT OR REPLACE INTO meta(key, value) VALUES(?1, '1')", [SWEEP]).map_err(sql)?;
    tx.commit().map_err(sql)?;
    Ok(removed)
}

/// Gives the freed space back once the writer has swept the names.
fn shrink(conn: &Connection) -> Result<(), String> {
    for _ in 0..60 {
        if conn.query_row("SELECT 1 FROM meta WHERE key = ?1", [SWEEP], |_| Ok(())).optional().map_err(sql)?.is_none() {
            break;
        }
        std::thread::sleep(Duration::from_millis(500));
    }
    let free = || one(conn, "PRAGMA freelist_count").map(|n| n.unwrap_or(0));
    let mut left = free()?;
    while left > 0 {
        conn.execute_batch("PRAGMA incremental_vacuum(2000);").map_err(sql)?;
        let now = free()?;
        if now >= left {
            break;
        }
        left = now;
        std::thread::sleep(Duration::from_millis(20));
    }
    Ok(())
}

/// `clear(start, end, app?)`. `background`: the per-second rows go on a thread of their own.
pub fn start(conn: Connection, req: &Value, now: i64, ret: &Retention, background: bool) -> Result<Value, String> {
    let (s, e) = times(req)?;
    let tx = Transaction::new_unchecked(&conn, TransactionBehavior::Immediate).map_err(sql)?;
    if tx.query_row("SELECT 1 FROM meta WHERE key = ?1", [PENDING], |_| Ok(())).optional().map_err(sql)?.is_some() {
        return Err("history is still being cleared; try again in a moment".into());
    }
    let (s, e) = aligned(&tx, s, e, now, ret)?;
    if req.get("confirmed").and_then(Value::as_bool) == Some(true)
        && (req["start"].as_i64() != Some(s) || req["end"].as_i64() != Some(e))
    {
        return Err("The clearable period has changed. Preview the period again before clearing.".into());
    }
    let job = totals(tx, (s, e), req.get("app").and_then(Value::as_i64))?;
    let answer = json!({"start": s, "end": e, "app": job.app});
    let finish = move || {
        let r = rows(&conn, &job, Duration::from_millis(if background { 20 } else { 0 }));
        match r.and_then(|n| if background { shrink(&conn).map(|()| n) } else { Ok(n) }) {
            Ok(n) => crate::log::info!("history cleared: {n} fine rows"),
            Err(e) => crate::log::warning!("clearing history: {e}"),
        }
    };
    if background {
        std::thread::Builder::new().name("clear".into()).spawn(finish).map_err(|e| e.to_string())?;
    } else {
        finish();
    }
    Ok(answer)
}

/// The writer's part: drops addresses and names nothing refers to. Only the
/// writer adds them, so what is unused now stays unused until this ends.
pub fn sweep(store: &mut crate::store::Store) -> Result<(), String> {
    if store.meta(SWEEP).is_none() {
        return Ok(());
    }
    // Finding what is used takes the time; it only reads.
    store
        .conn
        .execute_batch(
            "PRAGMA temp_store = MEMORY;
             CREATE TEMP TABLE used_hosts AS SELECT host AS id FROM fine UNION SELECT host FROM day_hosts;
             CREATE TEMP TABLE used_names AS SELECT name AS id FROM fine WHERE name IS NOT NULL UNION SELECT name FROM day_hosts UNION SELECT name FROM lookups;",
        )
        .map_err(sql)?;
    let r = store.conn.execute_batch(&format!(
        "BEGIN IMMEDIATE; DELETE FROM hosts WHERE id NOT IN (SELECT id FROM used_hosts); DELETE FROM names WHERE id NOT IN (SELECT id FROM used_names);
         DELETE FROM meta WHERE key = '{SWEEP}'; COMMIT;"
    ));
    if r.is_err() {
        let _ = store.conn.execute_batch("ROLLBACK");
    }
    let _ = store.conn.execute_batch("DROP TABLE used_hosts; DROP TABLE used_names;");
    store.forget_hosts_and_names();
    r.map_err(sql)
}

/// Finishes a run the service was stopped in.
pub fn resume(conn: &Connection) -> Result<(), String> {
    let job: Option<String> = conn.query_row("SELECT value FROM meta WHERE key = ?1", [PENDING], |r| r.get(0)).optional().map_err(sql)?;
    if let Some(job) = job.and_then(|j| serde_json::from_str::<Job>(&j).ok()) {
        rows(conn, &job, Duration::ZERO)?;
    }
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::collector::IfClass;
    use crate::store::{open_write, AppRecord, RowIn, Store};
    use std::path::PathBuf;

    struct Fixture {
        path: PathBuf,
        store: Store,
        a: i64,
        b: i64,
        now: i64,
    }

    fn fixture(name: &str) -> Fixture {
        let dir = std::env::temp_dir().join(format!("pathweft-network-clear-{}-{name}", std::process::id()));
        let _ = std::fs::remove_dir_all(&dir);
        std::fs::create_dir_all(&dir).unwrap();
        let path = dir.join("network.db");
        let mut store = Store::open(&path).unwrap();
        let mut app = |n: &str| store.app(&AppRecord { key: n.into(), kind: "app".into(), name: n.into(), ..Default::default() }, 0).unwrap().0;
        let (a, b) = (app("a"), app("b"));
        // 14:25:40 UTC on a day in the middle of a month
        Fixture { path, store, a, b, now: 1_797_776_740 }
    }

    impl Fixture {
        fn write(&mut self, rows: &[(i64, i64, u64)]) {
            let rows: Vec<RowIn> = rows
                .iter()
                .map(|(t, app, rx)| RowIn { t: *t, app: *app, remote: "198.51.100.20".parse().unwrap(), port: 443, proto: 6, iface: IfClass::Physical, rx: *rx, tx: 1, dns: Some("a.example".into()), dns_match: 1 })
                .collect();
            self.store.write(&rows, &mut LocalDays::default()).unwrap();
        }
        fn sum(&self, tier: &str, app: i64) -> i64 {
            self.store.conn.query_row(&format!("SELECT COALESCE(SUM(rx), 0) FROM {tier} WHERE app = {app}"), [], |r| r.get(0)).unwrap()
        }
        fn clear(&self, req: Value) -> Value {
            start(open_write(&self.path).unwrap(), &req, self.now, &Retention::default(), false).unwrap()
        }
        fn count(&self, q: &str) -> i64 {
            self.store.conn.query_row(q, [], |r| r.get(0)).unwrap()
        }
    }

    const TIERS: [&str; 6] = ["fine", "minute", "hour", "day", "month", "day_hosts"];

    #[test]
    fn the_last_hour_leaves_every_tier_with_the_rest() {
        let mut f = fixture("hour");
        let (a, b, now) = (f.a, f.b, f.now);
        f.write(&[(now - 2 * 86_400, a, 1), (now - 7200, a, 10), (now - 3700, a, 100), (now - 3000, a, 1_000), (now - 60, a, 10_000), (now - 60, b, 7)]);
        f.clear(json!({"start": now - 3600, "end": now}));
        for t in TIERS {
            assert_eq!((f.sum(t, a), f.sum(t, b)), (111, 0), "{t}");
        }
        assert_eq!(f.count("SELECT COUNT(*) FROM gaps WHERE reason = 'cleared'"), 1);
        assert_eq!(f.count("SELECT COUNT(*) FROM meta WHERE key = 'clearing'"), 0);
        assert_eq!(f.count("SELECT COUNT(*) FROM meta WHERE key = 'deleted_through' AND value != '0'"), 0, "older rows can still be read");
    }

    #[test]
    fn one_app_keeps_the_others_and_adds_no_gap() {
        let mut f = fixture("app");
        let (a, b, now) = (f.a, f.b, f.now);
        f.write(&[(now - 40 * 86_400, a, 5), (now - 40 * 86_400, b, 6), (now - 50, a, 10), (now - 50, b, 20)]);
        f.clear(json!({"start": 0, "end": now, "app": a}));
        for t in TIERS {
            assert_eq!((f.sum(t, a), f.sum(t, b)), (0, 26), "{t}");
        }
        assert_eq!(f.count("SELECT COUNT(*) FROM gaps"), 0);
    }

    #[test]
    fn all_of_it() {
        let mut f = fixture("all");
        let (a, b, now) = (f.a, f.b, f.now);
        f.write(&[(now - 500 * 86_400, a, 5), (now - 3 * 86_400, b, 6), (now - 5, a, 10)]);
        f.store.add_gap(now - 900, now - 800, "sleep").unwrap();
        f.clear(json!({"start": 0, "end": now}));
        for t in TIERS {
            assert_eq!(f.count(&format!("SELECT COUNT(*) FROM {t}")), 0, "{t}");
        }
        assert_eq!(f.count("SELECT COUNT(*) FROM gaps"), 0);
        assert_eq!(f.count("SELECT CAST(value AS INTEGER) FROM meta WHERE key = 'deleted_through'"), 3);
        // recording goes on
        f.write(&[(now + 5, a, 9)]);
        assert_eq!(f.sum("month", a), 9);
    }

    #[test]
    fn an_old_period_grows_to_what_is_still_known() {
        let mut f = fixture("old");
        let (a, now) = (f.a, f.now);
        let old = now - 200 * 86_400;
        f.write(&[(old, a, 5), (old - 3 * 86_400, a, 50), (now - 60, a, 1)]);
        // Only the days are left of that time.
        for t in ["fine", "minute", "hour"] {
            f.store.conn.execute(&format!("DELETE FROM {t} WHERE t < ?1"), [now - 86_400]).unwrap();
        }
        let p = period(&f.store.conn, &json!({"start": old - 60, "end": old + 60}), now, &Retention::default()).unwrap();
        assert_eq!((p["start"].as_i64().unwrap(), p["end"].as_i64().unwrap()), (day_start(old - 60), next_day(old + 60)));
        f.clear(json!({"start": old - 60, "end": old + 60}));
        assert_eq!((f.sum("day", a), f.sum("month", a)), (51, 51));
        assert!(start(open_write(&f.path).unwrap(), &json!({"start": 5, "end": 5}), now, &Retention::default(), false).is_err());
    }

    #[test]
    fn trimmed_hours_clear_only_after_confirming_the_whole_day() {
        let mut f = fixture("trimmed-hours");
        let (a, now) = (f.a, f.now);
        let d = day_start(now - 30 * 86_400);
        let key = LocalDays::default().day(d);
        f.write(&[(d - 3600, a, 3), (d + 7200, a, 5), (d + 10_800, a, 7), (now - 60, a, 11)]);
        for tier in ["fine", "minute"] {
            f.store.conn.execute(&format!("DELETE FROM {tier} WHERE t < ?1"), [day_start(now)]).unwrap();
        }
        f.store.conn.execute("INSERT OR REPLACE INTO meta VALUES('deleted_through', '3')", []).unwrap();
        f.store.conn.execute("INSERT INTO adapters_day(t, luid, alias, class, rx, tx) VALUES(?1, 1, 'sample', 'physical', 12, 0), (?2, 1, 'sample', 'physical', 11, 0)", [key, LocalDays::default().day(now)]).unwrap();
        let raw = json!({"start": d + 7200, "end": d + 10_800, "confirmed": true});
        let p = period(&f.store.conn, &raw, now, &Retention::default()).unwrap();
        assert_eq!((p["start"].as_i64(), p["end"].as_i64()), (Some(d), Some(next_day(d))));
        assert!(start(open_write(&f.path).unwrap(), &raw, now, &Retention::default(), false).is_err());
        assert_eq!(f.sum("day_hosts", a), 26);
        f.clear(json!({"start": p["start"], "end": p["end"], "confirmed": true}));
        for tier in ["hour", "day", "month", "day_hosts"] {
            assert_eq!(f.sum(tier, a), 14, "{tier}");
        }
        for tier in ["fine", "minute"] {
            assert_eq!(f.sum(tier, a), 11, "{tier}");
        }
        assert_eq!(f.count("SELECT SUM(rx) FROM adapters_day"), 11);
    }

    #[test]
    fn an_interrupted_run_is_finished_at_the_next_start() {
        let mut f = fixture("resume");
        let (a, now) = (f.a, f.now);
        f.write(&[(now - 7200, a, 3), (now - 60, a, 10)]);
        let tx = Transaction::new_unchecked(&f.store.conn, TransactionBehavior::Immediate).unwrap();
        totals(tx, ((now - 3600) / 60 * 60, up(now, 60)), None).unwrap();
        // Recorded between the two steps: it stays.
        f.write(&[(now - 3, a, 100)]);
        assert_eq!((f.sum("hour", a), f.sum("fine", a)), (103, 113));
        resume(&f.store.conn).unwrap();
        assert_eq!(f.sum("fine", a), 103);
        f.store.conn.execute("INSERT INTO hosts(ip) VALUES('203.0.113.77')", []).unwrap();
        sweep(&mut f.store).unwrap();
        assert_eq!(f.count("SELECT COUNT(*) FROM meta WHERE key = 'sweep_names'"), 0);
        assert_eq!(f.count("SELECT COUNT(*) FROM hosts"), 1);
        f.write(&[(now, a, 1)]);
        assert_eq!(f.count("SELECT COUNT(*) FROM fine f JOIN hosts h ON h.id = f.host"), f.count("SELECT COUNT(*) FROM fine"));
    }
}
