//! How many downloads run at once (DL-48): a number, or as many as it takes to reach a speed.
//! The rule is JDownloader's (DownloadWatchDog.checkForAdditionalDownloadSlots), https://github.com/mycodedoesnotcompile2/jdownloader_mirror

use super::engine::site;
use super::{Job, Links, Step, Work, now};
use aria2_core::request::request_group::GroupId;
use serde_json::Value;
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
}

impl Default for Places {
    fn default() -> Self {
        Self { running: HashSet::new(), since: Instant::now() }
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

fn number(v: &Value) -> u64 {
    v.as_str().and_then(|s| s.parse().ok()).unwrap_or(0)
}

impl Links {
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

    async fn admit_tick(self: &Arc<Self>) {
        let s = self.settings();
        if s.concurrent_below_kbps == 0 {
            self.hand_over_by_number(s.max_concurrent.max(1) as usize).await;
        } else {
            self.admit_by_speed(&s).await;
        }
    }

    async fn hand_over_by_number(self: &Arc<Self>, limit: usize) {
        let in_flight: HashSet<String> = self
            .in_flight
            .lock()
            .unwrap_or_else(|e| e.into_inner())
            .keys()
            .cloned()
            .collect();
        let ready = |j: &&Job| {
            matches!(j.work, Work::File { .. })
                && j.step == Step::Waiting
                && !j.paused
                && j.after <= now()
                && !in_flight.contains(&j.id)
        };
        if !self.store().jobs.iter().any(|j| ready(&j)) {
            return;
        }
        let (Ok(active), Ok(waiting)) = (self.rpc.tell_active().await, self.rpc.tell_waiting_all().await) else { return };
        let asking: HashSet<String> = self.captchas.lock().unwrap_or_else(|e| e.into_inner()).iter().map(|c| c.job.clone()).collect();
        let busy = active.len() + waiting.iter().filter(|d| d["status"] == "waiting").count() + in_flight.difference(&asking).count();
        if busy >= limit {
            return;
        }
        self.spawn_ready_jobs(limit - busy, &asking);
    }

    async fn admit_by_speed(self: &Arc<Self>, s: &crate::settings::Settings) {
        let (Ok(active), Ok(waiting), Ok(stat)) = (
            self.rpc.tell_active().await,
            self.rpc.tell_waiting_all().await,
            self.rpc.get_global_stat().await,
        ) else {
            return;
        };
        let asking: HashSet<String> = self.captchas.lock().unwrap_or_else(|e| e.into_inner()).iter().map(|c| c.job.clone()).collect();
        let job_ids: HashSet<String> = self.store().jobs.iter().map(|j| j.id.clone()).collect();
        let on_the_way: HashSet<String> = self
            .in_flight
            .lock()
            .unwrap_or_else(|e| e.into_inner())
            .keys()
            .filter(|j| job_ids.contains(*j) && !asking.contains(*j))
            .cloned()
            .collect();

        let active_gids: HashSet<String> = active.iter().filter_map(|d| d["gid"].as_str().map(str::to_string)).collect();
        // One that runs already was started by another decision: its permit would start it again later without one.
        for gid in active_gids.iter().filter_map(|g| GroupId::from_hex_string(g)) {
            self.permits.take(gid);
        }
        let waiting_rows: Vec<&Value> = waiting.iter().filter(|d| d["status"] == "waiting").collect();
        let waiting_gids: HashSet<String> = waiting_rows.iter().filter_map(|d| d["gid"].as_str().map(str::to_string)).collect();
        let permitted_waiting: HashSet<String> = self
            .permits
            .list()
            .into_iter()
            .map(|g| g.to_hex_string())
            .filter(|g| !active_gids.contains(g) && waiting_gids.contains(g))
            .collect();

        let loading: Vec<&Value> = active.iter().filter(|d| d["seeder"] != "true").collect();
        let r = Running {
            all: active.len() + permitted_waiting.len() + on_the_way.len(),
            loading: loading.len() + permitted_waiting.len() + on_the_way.len(),
            flowing: on_the_way.is_empty()
                && permitted_waiting.is_empty()
                && loading.iter().all(|d| number(&d["downloadSpeed"]) > 0),
        };
        let limit = s.effective_limits(&crate::schedule::evaluate(&s.schedule, crate::win::local_time())).0;
        let running: HashSet<String> = active_gids.into_iter().chain(permitted_waiting).chain(on_the_way).collect();
        let n = {
            let mut p = self.places.lock().unwrap_or_else(|e| e.into_inner());
            if !running.is_subset(&p.running) {
                p.since = Instant::now();
            }
            p.running = running;
            places(&r, p.since.elapsed(), number(&stat["downloadSpeed"]), s.concurrent_below_kbps * 1024, limit * 1024)
        };
        if n <= r.all {
            return;
        }
        // Start at most one: first waiting engine row without a permit, else one ready job.
        for d in waiting_rows {
            if let Some(gid_str) = d["gid"].as_str() {
                if let Some(gid) = GroupId::from_hex_string(gid_str) {
                    if !self.permits.has(gid) {
                        self.permits.grant(gid);
                        return;
                    }
                }
            }
        }
        self.spawn_ready_jobs(1, &asking);
    }

    fn spawn_ready_jobs(self: &Arc<Self>, count: usize, asking: &HashSet<String>) {
        let mut to_start = Vec::new();
        {
            let s = self.store();
            let asked: HashSet<String> = s.jobs.iter().filter(|j| asking.contains(&j.id)).filter_map(site).collect();
            let mut flights = self.in_flight.lock().unwrap_or_else(|e| e.into_inner());
            let ts = now();
            for j in &s.jobs {
                if to_start.len() >= count {
                    break;
                }
                let ready = matches!(j.work, Work::File { .. }) && j.step == Step::Waiting && !j.paused && j.after <= ts;
                if !ready || flights.contains_key(&j.id) || site(j).is_some_and(|st| asked.contains(&st)) {
                    continue;
                }
                let (cancel_tx, cancel_rx) = watch::channel(false);
                flights.insert(j.id.clone(), cancel_tx);
                to_start.push((j.clone(), cancel_rx));
            }
        }
        for (job, cancel_rx) in to_start {
            let links = Arc::clone(self);
            tokio::spawn(async move {
                links.hand_over_one(job, cancel_rx).await;
            });
        }
    }

    /// Force-start a waiting engine row in speed mode without pausing anything else.
    pub async fn force_start(&self, gid: &str) -> Result<(), String> {
        let s = self.settings();
        if s.concurrent_below_kbps == 0 {
            return Err("Force start is only available in speed mode".into());
        }
        let parsed = GroupId::from_hex_string(gid).ok_or_else(|| format!("Unknown download: {gid}"))?;
        let waiting = self
            .rpc
            .tell_waiting_all()
            .await
            .map_err(|e| format!("Could not read waiting downloads: {e}"))?;
        let is_waiting = waiting
            .iter()
            .any(|d| d["gid"].as_str() == Some(gid) && d["status"].as_str() == Some("waiting"));
        if !is_waiting {
            return Err(format!("Download {gid} is not waiting"));
        }
        if !self.permits.grant(parsed) {
            return Err("How many run at once is being changed; try again in a moment".into());
        }
        Ok(())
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
