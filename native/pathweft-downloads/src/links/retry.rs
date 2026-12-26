//! DL-46: a download whose site is busy or out of reach for the moment waits and is tried again by itself. The waits follow
//! JDownloader (https://github.com/mycodedoesnotcompile2/jdownloader_mirror, XFileSharingProBasic), which asks a site that
//! answered 503 again after a quarter of an hour, however often.

use super::engine::{done, typed_header};
use super::mirrors::{Mirror, Mirrors, folder_and_name, site_name};
use super::replacement::Next;
use super::{Handed, Links, Source, key_of, now};
use crate::modules::byparr::{self, detect_retryable_http_status, http_status};
use crate::resolver::web::unresolved_name;
use crate::testing::OVERRIDES;
use serde_json::Value;
use std::time::Duration;
use url::Url;

/// Minutes before the next try; a try that brought more of the file starts them over.
const WAITS: [u64; 4] = [2, 5, 10, 15];
/// A site that says it is busy is asked without end; one that gives no answer at all about a day long.
pub(super) const OUT_OF_REACH: u32 = 100;

pub(super) fn wait(times: u32) -> u64 {
    60 * WAITS[(times as usize).min(WAITS.len() - 1)]
}

/// The words for a failure that passes, and whether the site itself answered so. None for one that stays.
pub(super) fn passing(d: &Value, site: &str) -> Option<(String, bool)> {
    let message = d["errorMessage"].as_str().unwrap_or("");
    if let Some(status) = http_status(message) {
        return match status {
            429 | 503 => Some((format!("{site} is busy ({status})"), true)),
            408 | 500 | 502 | 504 | 520..=530 => Some((format!("{site} has a fault at the moment ({status})"), true)),
            _ => None,
        };
    }
    // The engine has one code for all that goes wrong on the way; these stay as they are.
    let small = message.to_ascii_lowercase();
    let stays = ["proxy requires", "proxy auth", "redirect", "invalid http", "not satisfiable"].iter().any(|w| small.contains(w));
    match d["errorCode"].as_str() {
        Some("2") => Some((format!("{site} did not answer in time"), false)),
        Some("6") if !stays => Some((format!("The connection to {site} failed"), false)),
        _ => None,
    }
}

impl Links {
    /// Whether a failed row of the engine is about to wait for its next try: other programs are not told that it failed.
    pub(super) fn comes_back(&self, d: &Value) -> bool {
        let gid = d["gid"].as_str().unwrap_or("");
        passing(d, "").is_some() && !self.stays_failed.lock().unwrap_or_else(|e| e.into_inner()).contains(gid)
    }

    fn stays(&self, gid: &str) -> bool {
        self.stays_failed.lock().unwrap_or_else(|e| e.into_inner()).insert(gid.to_string());
        false
    }

    /// Puts it back among the waiting ones; false when its failure stays.
    pub(super) async fn again_later(&self, d: &Value, mut h: Handed) -> bool {
        let Some((why, answered)) = passing(d, &site_name(&h.source)) else { return false };
        let (gid, had) = (d["gid"].as_str().unwrap_or(""), done(d));
        let times = if had > h.had { 0 } else { h.busy };
        if !answered && times >= OUT_OF_REACH {
            return self.stays(gid);
        }
        let Some((dir, name)) = folder_and_name(d) else { return self.stays(gid) };
        h.busy = times + 1;
        let pause = OVERRIDES.busy_wait.filter(|_| answered).unwrap_or_else(|| wait(times));
        let next = if h.mirrors.several() {
            h.mirrors.later(why, pause, now());
            Next::Mirror(h.mirrors.next(now()).unwrap_or(0))
        } else {
            h.note = why;
            Next::Later(pause)
        };
        let options = self.kept_options(gid).await;
        if let Some(kept) = self.store().downloads.get_mut(gid) {
            *kept = h;
        }
        match self.back_to_waiting(gid, had, &dir, &name, options, next).await {
            Ok(id) if !answered && !self.settings().proxy.enabled => {
                // DL-32: Pathweft looks the name up in Control D's log and stops the tries when it is blocked.
                let name = match d["files"][0]["uris"][0]["uri"].as_str().and_then(|u| Url::parse(u).ok()) {
                    Some(url) => tokio::time::timeout(Duration::from_secs(5), unresolved_name(&url)).await.ok().flatten(),
                    None => None,
                };
                self.edit(&id, |j| j.unresolved = name.unwrap_or_default());
            }
            Ok(_) => {}
            Err(e) => tracing::warn!("{e}"),
        }
        true
    }

    /// The same for a plain link the engine had from the start. True while Byparr has to try it first.
    pub(super) async fn plain_again_later(&self, d: &Value) -> bool {
        let gid = d["gid"].as_str().unwrap_or("");
        if self.stays_failed.lock().unwrap_or_else(|e| e.into_inner()).contains(gid) {
            return false;
        }
        let mut addresses: Vec<&str> = Vec::new();
        for u in d["files"][0]["uris"].as_array().into_iter().flatten().filter_map(|u| u["uri"].as_str()) {
            if !addresses.contains(&u) {
                addresses.push(u);
            }
        }
        let one_file = d.get("infoHash").is_none() && d["files"].as_array().is_some_and(|f| f.len() == 1);
        if !one_file || addresses.is_empty() || passing(d, "").is_none() {
            return self.stays(gid);
        }
        let byparrs = detect_retryable_http_status(d["errorMessage"].as_str().unwrap_or("")).is_some();
        if byparrs && self.settings().byparr.enabled && !byparr::is_done_with(gid) {
            return true;
        }
        let options = self.kept_options(gid).await;
        // Its password is not kept anywhere, so it could only be refused.
        if ["http-user", "ftp-user"].iter().any(|k| options.get(*k).and_then(Value::as_str).is_some_and(|u| !u.is_empty())) {
            return self.stays(gid);
        }
        let had = done(d);
        let named = had > 0 || options.contains_key("out");
        let direct = |url: &str| Source::Direct { url: url.into(), referer: typed_header(&options.clone().into_iter().collect(), "referer"), cookie: None };
        let mut mirrors = Mirrors::default();
        mirrors.add(Mirror::new(direct(addresses[0]), None), addresses[1..].iter().map(|u| Mirror::new(direct(u), None)).collect());
        let h = Handed {
            source: direct(addresses[0]),
            note: String::new(),
            refreshed: false,
            had: 0,
            restart_416_used: false,
            single_use: false,
            mirrors,
            key: if named { d["files"][0]["path"].as_str().map(key_of).unwrap_or_default() } else { String::new() },
            size: d["totalLength"].as_str().and_then(|n| n.parse().ok()).unwrap_or(0),
            size_precision: None,
            busy: 0,
            at: now(),
            password: None,
        };
        self.store().downloads.insert(gid.to_string(), h.clone());
        if !self.again_later(d, h).await {
            self.store().downloads.remove(gid);
        }
        false
    }
}

#[cfg(test)]
mod tests {
    use super::super::{Job, Step, Store};
    use super::super::replacement::job_for;
    use super::*;
    use serde_json::{Map, json};
    use std::path::Path;

    fn failed(code: &str, message: &str) -> Value {
        json!({ "gid": "1", "status": "error", "errorCode": code, "errorMessage": message })
    }

    #[test]
    fn only_what_passes_is_tried_again() {
        let words = |code: &str, message: &str| passing(&failed(code, message), "Site");
        assert_eq!(words("29", "Recoverable error: Server returned error: 503"), Some(("Site is busy (503)".into(), true)));
        assert_eq!(words("8", "Recoverable error: Server returned error: 500"), Some(("Site has a fault at the moment (500)".into(), true)));
        assert_eq!(words("2", "Recoverable error: Connection timeout"), Some(("Site did not answer in time".into(), false)));
        assert_eq!(words("6", "Recoverable error: Temporary network failure: connection reset"), Some(("The connection to Site failed".into(), false)));
        for (code, message) in [("3", "Recoverable error: Server returned error: 404"), ("6", "Recoverable error: Server returned error: 403"), ("9", "Fatal error: Insufficient disk space"), ("6", "Too many redirects"), ("8", "HTTP error: 416")] {
            assert_eq!(words(code, message), None, "{message}");
        }
    }

    #[test]
    fn the_waits_grow_to_a_quarter_of_an_hour() {
        assert_eq!([0, 1, 2, 3, 4, 500].map(wait), [120, 300, 600, 900, 900, 900]);
    }

    fn handed(busy: u32) -> Handed {
        serde_json::from_value(json!({ "source": { "kind": "direct", "url": "https://a.example/f.zip" }, "note": "a.example is busy (503)", "busy": busy, "key": "k" })).unwrap()
    }

    #[test]
    fn it_waits_with_its_reason_over_a_restart_and_the_user_starts_it_at_once() {
        let job = job_for("job-1".into(), handed(3), 7, Path::new("out"), "f.zip", Map::new(), Next::Later(900));
        let mut job: Job = serde_json::from_value(serde_json::to_value(&job).unwrap()).unwrap();
        assert!(job.step == Step::Waiting && job.after > now() + 890 && job.note == "a.example is busy (503)" && !job.unnamed);
        assert_eq!((job.busy, job.had, job.again), (3, 7, true));
        job.anew();
        assert_eq!((job.busy, job.after), (0, 0));
        // What the user starts again begins with the short wait.
        assert_eq!(job_for("job-2".into(), handed(3), 0, Path::new("out"), "f.zip", Map::new(), Next::Restart).busy, 0);
    }

    #[test]
    fn a_file_whose_name_is_not_known_yet_gets_the_sites_name() {
        let mut h = handed(1);
        h.key.clear();
        assert!(job_for("job-1".into(), h.clone(), 0, Path::new("out"), "get.php", Map::new(), Next::Later(120)).unnamed);
        assert!(!job_for("job-1".into(), h, 5, Path::new("out"), "f.zip", Map::new(), Next::Later(120)).unnamed);
    }

    #[test]
    fn an_older_list_has_no_count() {
        let s: Store = serde_json::from_value(json!({ "downloads": { "1": { "source": { "kind": "direct", "url": "https://a.example/f" } } } })).unwrap();
        assert_eq!(s.downloads["1"].busy, 0);
    }
}
