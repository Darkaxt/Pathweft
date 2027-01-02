//! How many downloads run at once (DL-48): a number, or as many as it takes to reach a speed.
//! The rule is JDownloader's (DownloadWatchDog.checkForAdditionalDownloadSlots), https://github.com/mycodedoesnotcompile2/jdownloader_mirror

use super::engine::site;
use super::{Job, Links, Step, Work, now};
use crate::rpc_client::CallError;
use aria2_core::request::request_group::GroupId;
use serde_json::{Value, json};
use std::collections::HashSet;
use std::sync::Arc;
use std::time::{Duration, Instant};
use tokio::sync::watch;

/// By speed never more than the largest number there is to choose.
const MOST: usize = 16;
/// After a start the speed needs this long to tell something; one that does not flow yet is waited for longer, not for ever.
const SETTLE: Duration = Duration::from_secs(10);
const STUCK: Duration = Duration::from_secs(60);

pub(super) struct Places {
    running: HashSet<String>,
    since: Instant,
    /// Jobs a decision by speed has started, until their download gets that start (#465).
    pub(super) started: HashSet<String>,
    /// As many run as there can be by speed.
    full: bool,
}

impl Default for Places {
    fn default() -> Self {
        Self { running: HashSet::new(), since: Instant::now(), started: HashSet::new(), full: false }
    }
}

#[cfg(test)]
impl Places {
    pub(super) fn set_test_admission_age(&mut self, since: Duration) {
        self.since = Instant::now().checked_sub(since).unwrap();
    }
}

struct Running {
    all: usize,
    /// Without those that only seed.
    loading: usize,
    /// Each of them gets data.
    flowing: bool,
}

fn places(r: &Running, since_start: Duration, speed: u64, below: u64, limit: u64) -> usize {
    if r.loading == 0 {
        return r.all + 1;
    }
    let near_limit = limit > 0 && speed > limit / 10 * 8;
    let enough = speed >= below || near_limit || r.loading >= MOST;
    if enough || since_start < if r.flowing { SETTLE } else { STUCK } { r.all } else { r.all + 1 }
}

fn torrent(d: &Value) -> Option<String> {
    d["infoHash"].as_str().filter(|h| !h.is_empty()).map(str::to_string)
}

/// Whether a row takes a place beside those of `torrents`, which it joins then: one torrent runs in one row at a time (#775).
fn takes_a_place(torrents: &mut HashSet<String>, torrent: Option<&String>) -> bool {
    torrent.is_none_or(|t| torrents.insert(t.clone()))
}

/// What runs or has its start already, and the first row that has none. The jobs on their way were read before the engine's rows and its
/// waiting rows before the running ones: a row only goes that way, so one that moves meanwhile is met, and it counts once (#475). The engine leaves
/// a torrent that runs in another row waiting whatever it is given, so that one neither starts nor is the next (#775).
fn sample(on_the_way: HashSet<String>, waiting: &[Value], active: &[Value], permits: &[GroupId]) -> (Running, HashSet<String>, Option<GroupId>) {
    let gid = |d: &Value| d["gid"].as_str().map(str::to_string);
    let mut running: HashSet<String> = active.iter().filter_map(gid).collect();
    let loading: Vec<&Value> = active.iter().filter(|d| d["seeder"] != "true").collect();
    let mut torrents: HashSet<String> = active.iter().filter_map(torrent).collect();
    let rows: Vec<(String, GroupId, Option<String>)> = waiting.iter().filter(|d| d["status"] == "waiting")
        .filter_map(|d| { let g = gid(d).filter(|g| !running.contains(g))?; let id = GroupId::from_hex_string(&g)?; Some((g, id, torrent(d))) }).collect();
    let mut starting = on_the_way.len();
    for (g, _, t) in rows.iter().filter(|(_, id, _)| permits.contains(id)) {
        if takes_a_place(&mut torrents, t.as_ref()) {
            starting += 1;
            running.insert(g.clone());
        }
    }
    let next = rows.iter().find(|(_, id, t)| !permits.contains(id) && t.as_ref().is_none_or(|t| !torrents.contains(t))).map(|(_, id, _)| *id);
    let flowing = starting == 0 && loading.iter().all(|d| number(&d["downloadSpeed"]) > 0);
    let r = Running { all: active.len() + starting, loading: loading.len() + starting, flowing };
    running.extend(on_the_way);
    (r, running, next)
}

fn number(v: &Value) -> u64 {
    v.as_str().and_then(|s| s.parse().ok()).unwrap_or(0)
}

impl Job {
    /// Nothing holds it up but the number that run at once.
    fn has_its_turn_next(&self, on_the_way: bool) -> bool {
        matches!(self.work, Work::File { .. }) && self.step == Step::Waiting && !self.paused && !on_the_way && self.after <= now()
    }

    /// What its row says: while it waits for a place, that, and not what a site answered some time ago.
    pub(super) fn row_note(&self, on_the_way: bool, turn: &str) -> String {
        if self.has_its_turn_next(on_the_way) && self.torbox_phase() != Some("retry") { turn.into() } else { self.provider_note().to_owned() }
    }

    /// The bytes it has: what TorBox did so far, or the part of the file that was here when it was last tried.
    pub(super) fn done(&self) -> u64 {
        ((self.progress * self.size as f64) as u64).max(self.had.min(self.size))
    }
}

impl Links {
    /// Why a download that could start does not (DL-48).
    pub(super) fn turn(&self) -> String {
        let s = self.settings();
        if s.concurrent_below_kbps == 0 {
            format!("for its turn, {} at once", s.max_concurrent.max(1))
        } else if self.places.lock().unwrap_or_else(|e| e.into_inner()).full {
            format!("for its turn, {MOST} at once is the most")
        } else {
            "for its turn".into()
        }
    }

    pub(super) fn on_the_way(&self) -> HashSet<String> {
        self.in_flight.lock().unwrap_or_else(|e| e.into_inner()).keys().cloned().collect()
    }

    /// Independent admission loop (DL-48): runs every 2 s or when woken, using only local engine reads.
    pub(super) async fn admit_loop(self: Arc<Self>, mut shutdown: watch::Receiver<bool>) {
        let mut interval = tokio::time::interval(Duration::from_secs(2));
        interval.set_missed_tick_behavior(tokio::time::MissedTickBehavior::Skip);
        loop {
            tokio::select! {
                _ = shutdown.changed() => if *shutdown.borrow() { return },
                _ = interval.tick() => {}
                _ = self.admit_wake.notified() => {}
            }
            if *shutdown.borrow() {
                return;
            }
            // An engine that does not answer must not hold up the service's stop.
            tokio::select! {
                _ = self.admit_tick() => {}
                _ = async { while !*shutdown.borrow_and_update() { if shutdown.changed().await.is_err() { break } } } => return,
            }
        }
    }

    pub(super) async fn admit_tick(self: &Arc<Self>) {
        let s = self.settings();
        if s.concurrent_below_kbps == 0 {
            self.hand_over_by_number(s.max_concurrent.max(1) as usize).await;
        } else {
            self.admit_by_speed(&s).await;
        }
    }

    async fn hand_over_by_number(self: &Arc<Self>, limit: usize) {
        self.places.lock().unwrap_or_else(|e| e.into_inner()).started.clear();
        let in_flight = self.on_the_way();
        if !self.store().jobs.iter().any(|j| j.has_its_turn_next(in_flight.contains(&j.id))) {
            return;
        }
        // In this order a row that starts meanwhile is met.
        let (Ok(waiting), Ok(active)) = (
            self.rpc.tell_waiting_all_keys(&["gid", "status", "infoHash"]).await,
            self.rpc.tell_active_keys(&["gid", "status", "infoHash"]).await,
        ) else { return };
        let asking: HashSet<String> = self.captchas.lock().unwrap_or_else(|e| e.into_inner()).iter().map(|c| c.job.clone()).collect();
        let jobs: HashSet<&String> = in_flight.difference(&asking).collect();
        let theirs = self.rows_of(jobs.iter().copied());
        let mut torrents: HashSet<String> = active.iter().filter_map(torrent).collect();
        let waits = waiting.iter().filter(|d| d["status"] == "waiting" && takes_a_place(&mut torrents, torrent(d).as_ref()));
        let rows: HashSet<&str> = active.iter().chain(waits).filter_map(|d| d["gid"].as_str()).filter(|g| !theirs.contains(*g)).collect();
        let busy = rows.len() + jobs.len();
        if busy >= limit {
            return;
        }
        self.spawn_ready_jobs(limit - busy, &asking, false);
    }

    async fn admit_by_speed(self: &Arc<Self>, s: &crate::settings::Settings) {
        let before = self.permits.changes();
        let asking: HashSet<String> = self.captchas.lock().unwrap_or_else(|e| e.into_inner()).iter().map(|c| c.job.clone()).collect();
        let on_the_way: HashSet<String> = {
            let s = self.store();
            let flights = self.in_flight.lock().unwrap_or_else(|e| e.into_inner());
            s.jobs.iter().map(|j| &j.id).filter(|j| flights.contains_key(*j) && !asking.contains(*j)).cloned().collect()
        };
        const KEYS: &[&str] = &["gid", "status", "downloadSpeed", "completedLength", "totalLength", "infoHash", "seeder"];
        let Ok(mut waiting) = self.rpc.tell_waiting_all_keys(KEYS).await else { return };
        let (Ok(mut active), Ok(stat)) = (self.rpc.tell_active_keys(KEYS).await, self.rpc.get_global_stat().await) else { return };
        let permits = self.permits.list();
        // A start was given or used while the lists were read: they do not belong together, the next look decides.
        if self.permits.changes() != before {
            return;
        }
        // One that runs already was started by another decision: its permit would start it again later without one.
        for gid in active.iter().filter_map(|d| GroupId::from_hex_string(d["gid"].as_str()?)) {
            self.permits.take(gid);
        }
        let theirs = self.rows_of(on_the_way.iter());
        for list in [&mut waiting, &mut active] {
            list.retain(|d| d["gid"].as_str().is_none_or(|g| !theirs.contains(g)));
        }
        let (r, running, next) = sample(on_the_way, &waiting, &active, &permits);
        let limit = s.effective_limits(&crate::schedule::evaluate(&s.schedule, crate::win::local_time())).0;
        let n = {
            let mut p = self.places.lock().unwrap_or_else(|e| e.into_inner());
            if !running.is_subset(&p.running) {
                p.since = Instant::now();
            }
            p.running = running;
            p.full = r.loading >= MOST;
            places(&r, p.since.elapsed(), number(&stat["downloadSpeed"]), s.concurrent_below_kbps * 1024, limit * 1024)
        };
        if n <= r.all {
            return;
        }
        // One start: the first row of the engine without one, else a job.
        if let Some(gid) = next {
            self.permits.grant(gid);
            return;
        }
        self.spawn_ready_jobs(1, &asking, true);
    }

    fn spawn_ready_jobs(self: &Arc<Self>, count: usize, asking: &HashSet<String>, by_speed: bool) {
        let mut to_start = Vec::new();
        {
            let s = self.store();
            let asked: HashSet<String> = s.jobs.iter().filter(|j| asking.contains(&j.id)).filter_map(site).collect();
            let mut flights = self.in_flight.lock().unwrap_or_else(|e| e.into_inner());
            for j in &s.jobs {
                if to_start.len() >= count {
                    break;
                }
                if !j.has_its_turn_next(flights.contains_key(&j.id)) || site(j).is_some_and(|st| asked.contains(&st)) {
                    continue;
                }
                let (cancel_tx, cancel_rx) = watch::channel(false);
                flights.insert(j.id.clone(), cancel_tx);
                to_start.push((j.clone(), cancel_rx));
            }
        }
        {
            let mut p = self.places.lock().unwrap_or_else(|e| e.into_inner());
            for (job, _) in &to_start {
                if by_speed { p.started.insert(job.id.clone()); } else { p.started.remove(&job.id); }
            }
        }
        for (job, cancel_rx) in to_start {
            let links = Arc::clone(self);
            tokio::spawn(async move {
                links.hand_over_one(job, cancel_rx).await;
            });
        }
    }

    /// Force start by speed (DL-48): one more start, and nothing else changes. False, with nothing done, while the engine starts downloads by
    /// number: its permits say which rule is in force, the settings may be ahead of it (#478). `whole`: the user starts this one row, which he
    /// saw waiting for a choice of its files. Without it such a torrent is left as it is, and the second is true (#766).
    pub async fn force_start(&self, gid: &str, whole: bool) -> Result<(bool, bool), String> {
        let _one = self.programs.one.lock().await;
        if self.automatic_torrent_hold(gid).is_some() {
            let row = self.rpc.tell_status(gid).await?;
            if row["status"] == "paused" && self.resume_exact_metadata(gid, &row).await?.is_some() {
                let _ = self.rpc.save_session().await;
                return Ok((true, false));
            }
            return Ok((false, true));
        }
        let id = GroupId::from_hex_string(gid).ok_or("It is no longer in the list as it was; look at the list again")?;
        if !self.permits.is_enabled() {
            return Ok((false, false));
        }
        let row = self.rpc.call_checked("aria2.tellStatus", vec![json!(gid)]).await.map_err(|e| match e {
            CallError::Rejected(_) => "It is no longer in the list as it was; look at the list again",
            CallError::Uncertain(_) => "The engine did not answer",
        })?;
        match row["status"].as_str() {
            Some("active") => return Ok((true, false)),
            Some("waiting") => {}
            // One that was still stopping runs on at once; its permit is taken back at the next look (#479).
            Some("paused") => {
                if whole {
                    self.engine_does("aria2.unpause", gid).await?;
                } else if self.resume_or_leave(gid).await? {
                    return Ok((false, true));
                }
                // From this moment it may go by number: then it is the first in line, and no other is paused for it (#478).
                if !self.permits.grant(id) && self.rpc.change_position(gid, 0, "POS_SET").await.is_err() {
                    // One that runs already has no place in the line.
                    let runs = matches!(self.rpc.tell_status(gid).await, Ok(d) if d["status"] == "active");
                    return if runs { Ok((true, false)) } else { Err("It could not be put first in line; use Force start again".into()) };
                }
                return Ok((true, false));
            }
            _ => return Err("It waits for nothing any more".into()),
        }
        Ok((self.permits.grant(id), false))
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn by_speed_one_more_starts_only_while_all_together_are_too_slow() {
        let run = |all, loading, flowing| Running { all, loading, flowing };
        let (soon, later) = (Duration::from_secs(5), Duration::from_secs(11));
        assert_eq!(places(&run(0, 0, true), Duration::ZERO, 0, 5000, 0), 1, "the first starts at once");
        assert_eq!(places(&run(2, 0, true), Duration::ZERO, 0, 5000, 0), 3, "seeding holds up nothing");
        assert_eq!(places(&run(3, 3, true), soon, 100, 5000, 0), 3, "the last one's speed is not known yet");
        assert_eq!(places(&run(3, 3, true), later, 100, 5000, 0), 4);
        assert_eq!(places(&run(3, 3, true), later, 5000, 5000, 0), 3, "fast enough");
        assert_eq!(places(&run(3, 3, true), later, 850, 5000, 1000), 3, "the speed limit is nearly reached");
        assert_eq!(places(&run(3, 3, false), later, 100, 5000, 0), 3, "one is still getting ready");
        assert_eq!(places(&run(3, 3, false), Duration::from_secs(61), 100, 5000, 0), 4, "one that stands still does not stop the rest");
        assert_eq!(places(&run(16, 16, true), later, 100, 5000, 0), 16);
        assert_eq!(places(&run(18, 15, true), later, 100, 5000, 0), 19);
    }

    #[test]
    fn a_row_that_starts_between_the_two_lists_counts_once_and_gets_no_second_start() {
        let row = |gid: &str, status: &str| json!({ "gid": gid, "status": status, "downloadSpeed": "0" });
        let (a, b, c) = ("000000000000000a", "000000000000000b", "000000000000000c");
        let waiting = [row(a, "waiting"), row("000000000000000d", "paused"), row(b, "waiting"), row(c, "waiting")];
        let (r, running, next) = sample(HashSet::from(["job-1".to_string()]), &waiting, &[row(a, "active")], &[GroupId::from_hex_string(b).unwrap()]);
        assert_eq!((r.all, r.loading, r.flowing), (3, 3, false));
        assert_eq!(running, [a, b, "job-1"].map(str::to_string).into());
        assert_eq!(next, GroupId::from_hex_string(c));
    }

    #[tokio::test]
    async fn copies_of_a_running_torrent_do_not_hold_up_the_others() {
        use crate::links::replacement::tests::{mock_rpc, test_links};
        let row = |n: u64, status: &str, torrent: &str| json!({ "gid": format!("{n:016x}"), "status": status, "infoHash": torrent, "downloadSpeed": "0", "seeder": if status == "active" { "true" } else { "false" } });
        let running = json!([row(100, "active", "aa")]);
        let waiting: Value = (1..=20).map(|n| row(n, "waiting", "aa")).chain([row(50, "waiting", "")]).collect();
        let (l, dir) = test_links(mock_rpc(move |method, params| {
            let result = match method {
                "aria2.tellActive" => running.clone(),
                "aria2.tellWaiting" if params[1] == 0 => waiting.clone(),
                "aria2.getGlobalStat" => json!({ "downloadSpeed": "0" }),
                _ => json!([]),
            };
            json!({ "jsonrpc": "2.0", "id": "pathweft", "result": result })
        }).await);
        let id = |n: u64| GroupId::from_hex_string(&format!("{n:016x}")).unwrap();
        l.settings.write().unwrap().concurrent_below_kbps = 5000;
        l.permits.enable();
        // One of the copies was given a start already; the engine keeps it for later.
        l.permits.grant(id(1));
        l.admit_tick().await;
        let given = l.permits.list();
        assert!(given.len() == 2 && given.contains(&id(50)), "{given:?}");
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[tokio::test]
    async fn by_number_copies_of_a_running_torrent_do_not_hold_up_a_job() {
        use crate::links::replacement::tests::{mock_rpc, test_links};
        for (copies, starts) in [(true, true), (false, false)] {
            let row = |n: u64, status: &str, torrent: String| json!({ "gid": format!("{n:016x}"), "status": status, "infoHash": torrent });
            let running = json!([row(100, "active", "aa".into())]);
            let waiting: Value = if copies { (1..=20).map(|n| row(n, "waiting", "aa".into())).collect() } else { (1..=3).map(|n| row(n, "waiting", format!("b{n}"))).collect() };
            let (l, dir) = test_links(mock_rpc(move |method, params| {
                let result = match method {
                    "aria2.tellActive" => running.clone(),
                    "aria2.tellWaiting" if params[1] == 0 => waiting.clone(),
                    _ => json!([]),
                };
                json!({ "jsonrpc": "2.0", "id": "pathweft", "result": result })
            }).await);
            {
                let mut s = l.settings.write().unwrap();
                (s.concurrent_below_kbps, s.max_concurrent) = (0, 3);
            }
            l.store().jobs.push(crate::links::hand_over_tests::job(&[]));
            l.admit_tick().await;
            assert_eq!(l.in_flight.lock().unwrap().contains_key("job-1"), starts, "copies {copies}");
            let _ = std::fs::remove_dir_all(&dir);
        }
    }

    #[test]
    fn finished_row_is_not_replaced_without_decision_and_waiting_job_is_no_engine_capacity() {
        use aria2_core::request::request_group::DownloadOptions;
        use aria2_core::request::request_group_man::RequestGroupMan;

        let man = RequestGroupMan::new();
        man.set_max_concurrent(5);
        let permits = man.start_permits();
        permits.enable();

        let g1 = man.add_group(vec!["http://example.com/1.bin".into()], DownloadOptions::default()).unwrap();
        let g2 = man.add_group(vec!["http://example.com/2.bin".into()], DownloadOptions::default()).unwrap();
        let g3 = man.add_group(vec!["http://example.com/3.bin".into()], DownloadOptions::default()).unwrap();

        // Admit g1 and g2; g3 waits.
        permits.grant(g1);
        permits.grant(g2);
        let started = man.fill_from_reserver();
        assert_eq!(started.len(), 2);
        assert_eq!(man.active_count(), 2);

        // When g1 finishes, a promotion pass without a new permit must NOT start g3.
        let ended = started[0].read().unwrap().create_download_result();
        assert!(man.demote_group(g1, ended));
        assert_eq!(man.active_count(), 1);
        assert!(man.fill_from_reserver().is_empty(), "finished row must not be replaced without a decision");
        assert_eq!(man.get_waiting_groups().len(), 1);

        // A waiting resolver job counts in `all` for speed decisions, never as an engine permit for g3.
        let r = Running { all: 2, loading: 2, flowing: false };
        assert_eq!(places(&r, Duration::from_secs(5), 100, 5000, 0), 2, "no extra slot while resolver is in flight");
        assert!(!permits.has(g3));
        assert!(man.fill_from_reserver().is_empty());
    }
}
