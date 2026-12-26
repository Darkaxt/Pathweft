//! How many downloads run at once (DL-48): a number, or as many as it takes to reach a speed.
//! The rule is JDownloader's (DownloadWatchDog.checkForAdditionalDownloadSlots), https://github.com/mycodedoesnotcompile2/jdownloader_mirror

use super::Links;
use crate::rpc_client::RpcClient;
use serde_json::Value;
use std::collections::{BTreeMap, HashSet};
use std::time::{Duration, Instant};

const ENGINE_OPTION: &str = "max-concurrent-downloads";
/// By speed never more than the largest number there is to choose.
const MOST: usize = 16;
/// After a start the speed needs this long to tell something; one that does not flow yet is waited for longer, not for ever.
const SETTLE: Duration = Duration::from_secs(10);
const STUCK: Duration = Duration::from_secs(60);

pub(super) struct Places {
    /// None while the number from the settings counts.
    now: Option<usize>,
    /// What the engine was last told, while it is this file that tells it.
    told: Option<usize>,
    running: HashSet<String>,
    since: Instant,
}

impl Default for Places {
    fn default() -> Self {
        Self { now: None, told: None, running: HashSet::new(), since: Instant::now() }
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

async fn tell(rpc: &RpcClient, n: usize) -> bool {
    rpc.change_global_option(&BTreeMap::from([(ENGINE_OPTION.to_string(), n.to_string())])).await.is_ok()
}

impl Links {
    /// How many may run now, the ones that run included.
    pub(super) fn places(&self) -> usize {
        let by_speed = self.places.lock().unwrap_or_else(|e| e.into_inner()).now;
        by_speed.unwrap_or(self.settings().max_concurrent.max(1) as usize)
    }

    /// Once per round. The number itself reaches the engine with the other settings (main.rs).
    pub(super) async fn count_places(&self) {
        let s = self.settings();
        if s.concurrent_below_kbps == 0 {
            let told = {
                let mut p = self.places.lock().unwrap_or_else(|e| e.into_inner());
                p.now = None;
                p.told
            };
            if told.is_some() && tell(&self.rpc, s.max_concurrent.max(1) as usize).await {
                self.places.lock().unwrap_or_else(|e| e.into_inner()).told = None;
            }
            return;
        }
        let (Ok(active), Ok(stat)) = (self.rpc.tell_active().await, self.rpc.get_global_stat().await) else { return };
        // HOST-15: one that waits for the user holds no place.
        let asking: HashSet<String> = self.captchas.lock().unwrap_or_else(|e| e.into_inner()).iter().map(|c| c.job.clone()).collect();
        let on_the_way: HashSet<String> = self.in_flight.lock().unwrap_or_else(|e| e.into_inner()).keys().filter(|j| !asking.contains(*j)).cloned().collect();
        let loading: Vec<&Value> = active.iter().filter(|d| d["seeder"] != "true").collect();
        let r = Running {
            all: active.len() + on_the_way.len(),
            loading: loading.len() + on_the_way.len(),
            flowing: on_the_way.is_empty() && loading.iter().all(|d| number(&d["downloadSpeed"]) > 0),
        };
        let limit = s.effective_limits(&crate::schedule::evaluate(&s.schedule, crate::win::local_time())).0;
        let running: HashSet<String> = active.iter().filter_map(|d| d["gid"].as_str().map(str::to_string)).chain(on_the_way).collect();
        let (n, told) = {
            let mut p = self.places.lock().unwrap_or_else(|e| e.into_inner());
            if !running.is_subset(&p.running) {
                p.since = Instant::now();
            }
            p.running = running;
            let n = places(&r, p.since.elapsed(), number(&stat["downloadSpeed"]), s.concurrent_below_kbps * 1024, limit * 1024);
            p.now = Some(n);
            (n, p.told)
        };
        if told != Some(n) {
            // An answer that was lost may have been taken: it is said again in the next round.
            let took = tell(&self.rpc, n).await;
            self.places.lock().unwrap_or_else(|e| e.into_inner()).told = Some(if took { n } else { 0 });
        }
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
}
