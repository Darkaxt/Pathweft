//! Byparr module (DL-07): retries failed HTTP(S) downloads that returned 403,
//! 429 or 503 once through a local Byparr instance (`POST <url>/v1`).
//!
//! Security/privacy (DL-09): cookies returned by Byparr are never logged.

use crate::modules::{DownloadModule, ModuleContext, ModuleNote, preserved_download_options};
use crate::rpc_client::CallError;
use async_trait::async_trait;
use serde::Deserialize;
use serde_json::{Map, Value, json};
use std::collections::{BTreeMap, BTreeSet, HashSet};
use std::time::Duration;
use url::Url;

#[derive(Debug, Clone, Deserialize)]
pub struct ByparrResponse {
    #[serde(default)]
    pub status: String,
    #[serde(default)]
    pub message: String,
    pub solution: Option<ByparrSolution>,
}

#[derive(Debug, Clone, Deserialize)]
pub struct ByparrSolution {
    #[serde(default)]
    pub cookies: Vec<ByparrCookie>,
    #[serde(default, rename = "userAgent")]
    pub user_agent: String,
}

#[derive(Debug, Clone, Deserialize)]
pub struct ByparrCookie {
    pub name: String,
    pub value: String,
    #[serde(default)]
    pub domain: String,
}

/// Detect whether an aria2-rust error message represents an HTTP 403, 429, or 503
/// failure.
pub fn detect_retryable_http_status(error_message: &str) -> Option<u16> {
    http_status(error_message).filter(|code| matches!(code, 403 | 429 | 503))
}

/// The HTTP status an aria2-rust error message names.
pub fn http_status(error_message: &str) -> Option<u16> {
    let lower = error_message.to_ascii_lowercase();
    let prefixes = [
        "http error:",
        // aria2-rust on a refused sign-in: "HTTP authentication failed: Authentication failed: HTTP 401"
        "authentication failed: http",
        "server returned error:",
        "unexpected http status code:",
        "http status",
        "status code:",
        "status:",
    ];
    for prefix in prefixes {
        if let Some(idx) = lower.find(prefix) {
            let rest = lower[idx + prefix.len()..].trim_start();
            let digits: String = rest.chars().take_while(|c| c.is_ascii_digit()).collect();
            if digits.len() == 3 {
                if let Ok(code) = digits.parse::<u16>() {
                    return Some(code);
                }
            }
        }
    }
    None
}

/// Parse a Byparr `/v1` JSON response body.
pub fn parse_byparr_response(body: &str) -> Result<ByparrResponse, String> {
    serde_json::from_str::<ByparrResponse>(body)
        .map_err(|e| format!("invalid Byparr JSON response: {e}"))
}

fn cookie_domain_matches(cookie_domain: &str, host: &str) -> bool {
    let host_lower = host.trim().to_ascii_lowercase();
    let domain_clean = cookie_domain
        .trim()
        .trim_start_matches('.')
        .to_ascii_lowercase();
    if domain_clean.is_empty() {
        return true;
    }
    host_lower == domain_clean || host_lower.ends_with(&format!(".{domain_clean}"))
}

/// Build a single `Cookie` header value from Byparr cookies for the given URL's host.
pub fn build_cookie_header(url_str: &str, cookies: &[ByparrCookie]) -> Option<String> {
    let parsed = Url::parse(url_str).ok()?;
    let host = parsed.host_str()?;
    let mut pairs = Vec::new();
    for cookie in cookies {
        if cookie.name.trim().is_empty() {
            continue;
        }
        if cookie_domain_matches(&cookie.domain, host) {
            pairs.push(format!("{}={}", cookie.name.trim(), cookie.value));
        }
    }
    if pairs.is_empty() {
        None
    } else {
        Some(pairs.join("; "))
    }
}

/// Tracks which GIDs have already been handled or created by Byparr to enforce
/// the retry-once guarantee across polls and restarts (#230).
#[derive(Debug, Default)]
pub struct RetryOnceTracker {
    handled_gids: HashSet<String>,
    retried_gids: HashSet<String>,
    /// URLs already sent through Byparr once (reserved before the retry is added, #230).
    retried_urls: HashSet<String>,
}

static DONE: std::sync::Mutex<BTreeSet<String>> = std::sync::Mutex::new(BTreeSet::new());

/// Whether Byparr leaves this failed download as it is: only then does it wait for its next try (DL-46).
pub fn is_done_with(gid: &str) -> bool {
    DONE.lock().unwrap_or_else(|e| e.into_inner()).contains(gid)
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum RetryDecision {
    Retry,
    AlreadyRetriedFailed,
    Ignore,
}

impl RetryOnceTracker {
    pub fn evaluate(&self, gid: &str) -> RetryDecision {
        if self.handled_gids.contains(gid) {
            return RetryDecision::Ignore;
        }
        if self.retried_gids.contains(gid) {
            return RetryDecision::AlreadyRetriedFailed;
        }
        RetryDecision::Retry
    }

    /// A failed download whose URL already went through Byparr is not retried again.
    pub fn url_already_retried(&self, uri: &str) -> bool {
        self.retried_urls.contains(uri)
    }

    pub fn reserve_url(&mut self, uri: &str) {
        self.retried_urls.insert(uri.to_string());
    }

    /// The reservation is only needed until the retry is recorded by GID (or known not added),
    /// so a link the user adds again later still gets its own Byparr retry.
    pub fn release_url(&mut self, uri: &str) {
        self.retried_urls.remove(uri);
    }

    pub fn mark_handled(&mut self, gid: &str) {
        DONE.lock().unwrap_or_else(|e| e.into_inner()).insert(gid.to_string());
        self.handled_gids.insert(gid.to_string());
    }

    pub fn record_retry(&mut self, old_gid: &str, new_gid: &str) {
        self.handled_gids.insert(old_gid.to_string());
        self.retried_gids.insert(new_gid.to_string());
    }

    /// Restore persisted retry identity from `modules.json` before the first poll (#230).
    pub fn restore_from_notes(&mut self, notes: &BTreeMap<String, ModuleNote>) {
        for (gid, note) in notes {
            if note.module != "byparr" {
                continue;
            }
            if let Some(url) = &note.url {
                if note.note == RESERVED_NOTE || note.note == UNKNOWN_NOTE {
                    self.retried_urls.insert(url.clone());
                }
            }
            if let Some(old) = &note.replaces {
                self.handled_gids.insert(old.clone());
                self.retried_gids.insert(gid.clone());
            } else {
                self.mark_handled(gid);
            }
        }
    }
}

/// The note written (and persisted) on the failed download before its retry is added (#230).
const RESERVED_NOTE: &str = "Retrying through Byparr";
/// The add was sent but its reply was lost: the retry may exist under an unknown GID, so the
/// reservation stays (no second retry of that link in this or a later run).
const UNKNOWN_NOTE: &str = "Byparr retry sent, outcome unknown";

pub struct ByparrModule {
    http: reqwest::Client,
    tracker: RetryOnceTracker,
}

impl ByparrModule {
    pub fn new() -> Result<Self, String> {
        let http = reqwest::Client::builder()
            .timeout(Duration::from_secs(70))
            .build()
            .map_err(|e| format!("failed to build Byparr HTTP client: {e}"))?;
        Ok(Self {
            http,
            tracker: RetryOnceTracker::default(),
        })
    }

    fn extract_http_uri(item: &Value) -> Option<String> {
        let first = crate::rpc_client::first_file(item);
        if let Some(uris) = first.get("uris").and_then(Value::as_array) {
            for u in uris {
                if let Some(uri) = u.get("uri").and_then(Value::as_str)
                    && (uri.starts_with("http://") || uri.starts_with("https://"))
                {
                    return Some(uri.to_string());
                }
            }
        }
        let files = item.get("files")?.as_array()?;
        for file in files {
            if let Some(uris) = file.get("uris").and_then(Value::as_array) {
                for u in uris {
                    if let Some(uri) = u.get("uri").and_then(Value::as_str) {
                        if uri.starts_with("http://") || uri.starts_with("https://") {
                            return Some(uri.to_string());
                        }
                    }
                }
            }
        }
        None
    }

    fn is_cancelled(ctx: &ModuleContext<'_>, expected_url: &str) -> bool {
        if *ctx.shutdown_rx.borrow() {
            return true;
        }
        match ctx.shared_settings.read() {
            Ok(s) => !s.byparr.enabled || s.byparr.url != expected_url,
            Err(_) => true,
        }
    }

    async fn request_solution(
        &self,
        ctx: &ModuleContext<'_>,
        uri: &str,
    ) -> Result<ByparrSolution, Option<String>> {
        let byparr_url = ctx.settings.byparr.url.clone();
        let endpoint = format!("{}/v1", byparr_url.trim_end_matches('/'));
        let req_body = json!({
            "cmd": "request.get",
            "url": uri,
            "maxTimeout": 60000,
        });

        if Self::is_cancelled(ctx, &byparr_url) {
            return Err(None);
        }
        // #229: the request (send and body) is abandoned as soon as the service stops or Byparr
        // is turned off or pointed elsewhere, checked every 250 ms.
        let http = self.http.clone();
        let work = async move {
            let resp = http
                .post(&endpoint)
                .json(&req_body)
                .send()
                .await
                .map_err(|_| "Byparr unreachable".to_string())?;
            resp.text()
                .await
                .map_err(|_| "Byparr unreachable".to_string())
        };
        tokio::pin!(work);
        let mut tick = tokio::time::interval(Duration::from_millis(250));
        let body_text = loop {
            tokio::select! {
                res = &mut work => match res {
                    Ok(t) => break t,
                    Err(msg) => return Err(Some(msg)),
                },
                _ = tick.tick() => {
                    if Self::is_cancelled(ctx, &byparr_url) {
                        return Err(None);
                    }
                }
            }
        };
        if Self::is_cancelled(ctx, &byparr_url) {
            return Err(None);
        }
        let parsed = parse_byparr_response(&body_text).map_err(Some)?;
        if !parsed.status.eq_ignore_ascii_case("ok") {
            let msg = if parsed.message.trim().is_empty() {
                "Byparr failed to solve challenge".to_string()
            } else {
                parsed.message
            };
            return Err(Some(msg));
        }
        parsed
            .solution
            .ok_or_else(|| Some("Byparr returned no solution".to_string()))
    }

    fn build_retry_options(
        old_opts: &BTreeMap<String, Value>,
        global_opts: &BTreeMap<String, Value>,
        uri: &str,
        solution: &ByparrSolution,
    ) -> Map<String, Value> {
        let mut new_opts = preserved_download_options(old_opts, global_opts);
        new_opts.remove("header");

        let mut headers: Vec<String> = Vec::new();
        if let Some(existing_header) = old_opts.get("header") {
            match existing_header {
                Value::String(s) => {
                    for line in s.lines() {
                        if !line.trim().is_empty()
                            && !line.to_ascii_lowercase().starts_with("cookie:")
                        {
                            headers.push(line.to_string());
                        }
                    }
                }
                Value::Array(arr) => {
                    for h in arr {
                        if let Some(s) = h.as_str() {
                            if !s.trim().is_empty()
                                && !s.to_ascii_lowercase().starts_with("cookie:")
                            {
                                headers.push(s.to_string());
                            }
                        }
                    }
                }
                _ => {}
            }
        }
        if let Some(cookie_val) = build_cookie_header(uri, &solution.cookies) {
            headers.push(format!("Cookie: {cookie_val}"));
        }
        if !headers.is_empty() {
            new_opts.insert(
                "header".to_string(),
                Value::Array(headers.into_iter().map(Value::String).collect()),
            );
        }

        if !solution.user_agent.trim().is_empty() {
            new_opts.insert(
                "user-agent".to_string(),
                Value::String(solution.user_agent.clone()),
            );
        } else if let Some(ua) = old_opts.get("user-agent").and_then(Value::as_str) {
            if !ua.is_empty() {
                new_opts.insert("user-agent".to_string(), Value::String(ua.to_string()));
            }
        }
        new_opts
    }

    async fn handle_failed_item(&mut self, ctx: &mut ModuleContext<'_>, item: &Value) {
        let Some(gid) = item.get("gid").and_then(Value::as_str) else {
            return;
        };
        let error_msg = item
            .get("errorMessage")
            .and_then(Value::as_str)
            .unwrap_or("");
        if detect_retryable_http_status(error_msg).is_none() {
            return;
        }
        // Resolved links and TorBox files get a fresh link instead (DL-16).
        if ctx.owned.read().is_ok_and(|o| o.contains(gid)) {
            return;
        }

        match self.tracker.evaluate(gid) {
            RetryDecision::Ignore => return,
            RetryDecision::AlreadyRetriedFailed => {
                self.tracker.mark_handled(gid);
                let existing = ctx.notes.get(gid).cloned();
                ctx.notes.insert(
                    gid.to_string(),
                    ModuleNote {
                        module: self.name().to_string(),
                        note: format!("Through Byparr (retry failed: {error_msg})"),
                        replaces: existing.as_ref().and_then(|n| n.replaces.clone()),
                        url: existing.and_then(|n| n.url),
                    },
                );
                return;
            }
            RetryDecision::Retry => {}
        }

        let Some(uri) = Self::extract_http_uri(item) else {
            self.tracker.mark_handled(gid);
            return;
        };
        // A sign-in typed into the link is written nowhere (DL-46), so it cannot be noted for a retry.
        if crate::resolver::text::signed_in(&uri) {
            self.tracker.mark_handled(gid);
            return;
        }
        if self.tracker.url_already_retried(&uri) {
            // Its replacement was reserved before a restart but never recorded: no second retry.
            self.tracker.mark_handled(gid);
            return;
        }

        let expected_url = ctx.settings.byparr.url.clone();
        if Self::is_cancelled(ctx, &expected_url) {
            return;
        }
        let solution = match self.request_solution(ctx, &uri).await {
            Ok(sol) => sol,
            Err(None) => return, // cancelled by stop or config change
            Err(Some(msg)) => {
                self.tracker.mark_handled(gid);
                ctx.notes.insert(
                    gid.to_string(),
                    ModuleNote {
                        module: self.name().to_string(),
                        note: msg,
                        replaces: None,
                        url: Some(uri),
                    },
                );
                return;
            }
        };

        if Self::is_cancelled(ctx, &expected_url) {
            return;
        }

        // Re-verify the old GID still exists and is still in error, and getOption succeeds (#229).
        let current = match ctx.rpc.tell_status(gid).await {
            Ok(s) => s,
            Err(_) => {
                self.tracker.mark_handled(gid);
                return;
            }
        };
        if current.get("status").and_then(Value::as_str) != Some("error") {
            self.tracker.mark_handled(gid);
            return;
        }
        let Ok(old_opts) = ctx.rpc.get_option(gid).await else {
            self.tracker.mark_handled(gid);
            ctx.notes.insert(
                gid.to_string(),
                ModuleNote {
                    module: self.name().to_string(),
                    note: "Byparr retry skipped: could not read original options".to_string(),
                    replaces: None,
                    url: Some(uri),
                },
            );
            return;
        };

        self.dispatch_retry(ctx, gid, uri, &old_opts, &solution, &expected_url)
            .await;
    }

    /// Reserve the retry durably, add it, and record what happened (#230).
    async fn dispatch_retry(
        &mut self,
        ctx: &mut ModuleContext<'_>,
        gid: &str,
        uri: String,
        old_opts: &BTreeMap<String, Value>,
        solution: &ByparrSolution,
        expected_url: &str,
    ) {
        // Without the engine's answer the download keeps its row and is looked at again.
        let Ok(global_opts) = ctx.rpc.get_global_option().await else { return };
        // Reserve the retry durably before adding it; if that cannot be saved, no retry.
        ctx.notes.insert(
            gid.to_string(),
            ModuleNote {
                module: self.name().to_string(),
                note: RESERVED_NOTE.to_string(),
                replaces: None,
                url: Some(uri.clone()),
            },
        );
        if let Err(e) = ctx.persist() {
            tracing::warn!("Byparr retry not attempted: modules.json could not be saved: {e}");
            ctx.notes.remove(gid);
            self.tracker.mark_handled(gid);
            return;
        }
        self.tracker.reserve_url(&uri);
        if Self::is_cancelled(ctx, expected_url) {
            // Nothing was added: drop the reservation again.
            self.tracker.mark_handled(gid);
            ctx.notes.remove(gid);
            self.tracker.release_url(&uri);
            let _ = ctx.persist();
            return;
        }

        let new_opts = Self::build_retry_options(old_opts, &global_opts, &uri, solution);
        let outcome = crate::links::add_instead(ctx.rpc, gid, &[uri.clone()], &new_opts).await;
        self.tracker.mark_handled(gid);
        let (key, note, replaces) = match outcome {
            Ok(new_gid) => {
                self.tracker.record_retry(gid, &new_gid);
                self.tracker.release_url(&uri);
                ctx.notes.remove(gid);
                (new_gid, "Through Byparr".to_string(), Some(gid.to_string()))
            }
            Err(CallError::Rejected(e)) => {
                // Refused by the engine: nothing was added.
                self.tracker.release_url(&uri);
                (gid.to_string(), format!("Byparr retry failed: {e}"), None)
            }
            Err(CallError::Uncertain(e)) => {
                tracing::warn!("Byparr retry outcome unknown: {}", aria2_core::session::session_entry::text_for_log(&e));
                (gid.to_string(), UNKNOWN_NOTE.to_string(), None)
            }
        };
        ctx.notes.insert(
            key,
            ModuleNote {
                module: self.name().to_string(),
                note,
                replaces,
                url: Some(uri),
            },
        );
        if let Err(e) = ctx.persist() {
            tracing::warn!("modules.json could not be saved after a Byparr retry: {e}");
        }
    }
}

#[async_trait]
impl DownloadModule for ByparrModule {
    fn name(&self) -> &'static str {
        "byparr"
    }

    fn restore(&mut self, notes: &BTreeMap<String, ModuleNote>) {
        self.tracker.restore_from_notes(notes);
    }

    async fn poll(&mut self, ctx: &mut ModuleContext<'_>) {
        // #229: failures that existed when On was accepted (service start or the settings
        // change, recorded by the reconciler before it published On) are never retried.
        if let Ok(mut baseline) = ctx.failed_baseline.lock() {
            for gid in baseline.drain(..) {
                self.tracker.mark_handled(&gid);
            }
        }
        if !ctx.settings.byparr.enabled {
            return;
        }
        let stopped = match ctx
            .rpc
            .tell_stopped_all_keys(&["gid", "status", "errorCode", "errorMessage", "dir", "pathweftFiles"])
            .await
        {
            Ok(list) => list,
            Err(_) => return,
        };

        for item in &stopped {
            if item.get("status").and_then(Value::as_str) != Some("error") {
                continue;
            }
            self.handle_failed_item(ctx, item).await;
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn extract_http_uri_reads_pathweft_files_summary() {
        let row = json!({
            "gid": "1",
            "pathweftFiles": {
                "count": 1,
                "selectedCount": 1,
                "first": { "index": "1", "path": "D:/Out/a.bin", "length": "10", "completedLength": "0", "uris": [{ "uri": "https://example.test/a.bin", "status": "used" }] }
            }
        });
        assert_eq!(
            ByparrModule::extract_http_uri(&row).as_deref(),
            Some("https://example.test/a.bin")
        );
    }

    #[test]
    fn detects_retryable_http_statuses_only() {
        assert_eq!(detect_retryable_http_status("HTTP error: 403"), Some(403));
        assert_eq!(detect_retryable_http_status("HTTP error: 429"), Some(429));
        assert_eq!(
            detect_retryable_http_status("Server returned error: 503"),
            Some(503)
        );
        assert_eq!(
            detect_retryable_http_status("Unexpected HTTP status code: 403"),
            Some(403)
        );
        assert_eq!(detect_retryable_http_status("HTTP error: 404"), None);
        assert_eq!(detect_retryable_http_status("Server returned error: 500"), None);
        assert_eq!(detect_retryable_http_status("HTTP error: 4030"), None);
        assert_eq!(detect_retryable_http_status("Resource not found"), None);
    }

    #[test]
    fn parses_byparr_response_and_builds_cookie_header_for_host() {
        let json = r#"{
            "status": "ok",
            "message": "Challenge solved!",
            "solution": {
                "userAgent": "Mozilla/5.0 TestAgent",
                "cookies": [
                    {"name": "cf_clearance", "value": "abc123", "domain": ".example.com"},
                    {"name": "session", "value": "xyz", "domain": "dl.example.com"},
                    {"name": "other", "value": "nope", "domain": "unrelated.org"}
                ]
            }
        }"#;
        let parsed = parse_byparr_response(json).expect("valid Byparr JSON");
        assert_eq!(parsed.status, "ok");
        let sol = parsed.solution.expect("solution present");
        assert_eq!(sol.user_agent, "Mozilla/5.0 TestAgent");

        let header = build_cookie_header("https://dl.example.com/file.zip", &sol.cookies)
            .expect("cookie header built");
        assert_eq!(header, "cf_clearance=abc123; session=xyz");

        let none = build_cookie_header("https://another.net/file.zip", &sol.cookies);
        assert_eq!(none, None);
    }

    #[test]
    fn retry_keeps_folder_name_and_follow_options() {
        let old: BTreeMap<String, Value> = [
            ("dir", "D:/agent"),
            ("out", "a.torrent"),
            ("follow-torrent", "false"),
            ("follow-metalink", "false"),
            ("split", "5"),
        ]
        .into_iter()
        .map(|(k, v)| (k.to_string(), Value::String(v.to_string())))
        .collect();
        let global: BTreeMap<String, Value> = [("split", "5")]
            .into_iter()
            .map(|(k, v)| (k.to_string(), Value::String(v.to_string())))
            .collect();
        let solution: ByparrSolution =
            serde_json::from_str(r#"{"url":"http://h/a","cookies":[],"userAgent":"UA"}"#).unwrap();
        let new = ByparrModule::build_retry_options(&old, &global, "http://h/a.torrent", &solution);
        for key in ["dir", "out", "follow-torrent", "follow-metalink"] {
            assert_eq!(new.get(key), old.get(key), "{key}");
        }
        assert!(!new.contains_key("split"));
    }

    #[test]
    fn retry_once_tracker_prevents_loops_and_restores_from_notes() {
        let mut tracker = RetryOnceTracker::default();
        assert_eq!(tracker.evaluate("gid1"), RetryDecision::Retry);

        tracker.record_retry("gid1", "gid2");
        assert_eq!(tracker.evaluate("gid1"), RetryDecision::Ignore);
        assert_eq!(
            tracker.evaluate("gid2"),
            RetryDecision::AlreadyRetriedFailed
        );

        let mut persisted = BTreeMap::new();
        persisted.insert(
            "gid2".to_string(),
            ModuleNote {
                module: "byparr".to_string(),
                note: "Through Byparr".to_string(),
                replaces: Some("gid1".to_string()),
                url: Some("https://example.com/a.bin".to_string()),
            },
        );
        let mut restored = RetryOnceTracker::default();
        restored.restore_from_notes(&persisted);
        assert_eq!(restored.evaluate("gid1"), RetryDecision::Ignore);
        assert_eq!(
            restored.evaluate("gid2"),
            RetryDecision::AlreadyRetriedFailed
        );
        assert!(!restored.url_already_retried("https://example.com/a.bin"));

        // A retry reserved before a crash blocks a second retry of the same link (#230).
        persisted.insert(
            "gid3".to_string(),
            ModuleNote {
                module: "byparr".to_string(),
                note: RESERVED_NOTE.to_string(),
                replaces: None,
                url: Some("https://example.com/b.bin".to_string()),
            },
        );
        let mut after_crash = RetryOnceTracker::default();
        after_crash.restore_from_notes(&persisted);
        assert!(after_crash.url_already_retried("https://example.com/b.bin"));
        after_crash.release_url("https://example.com/b.bin");
        assert!(!after_crash.url_already_retried("https://example.com/b.bin"));
    }
}
