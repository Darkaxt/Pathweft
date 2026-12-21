//! Byparr module (DL-07): retries failed HTTP(S) downloads that returned 403,
//! 429 or 503 once through a local Byparr instance (`POST <url>/v1`).
//!
//! Security/privacy (DL-09): cookies returned by Byparr are never logged.

use crate::modules::{DownloadModule, ModuleContext, ModuleNote};
use async_trait::async_trait;
use serde::Deserialize;
use serde_json::{Map, Value, json};
use std::collections::HashSet;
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
///
/// In vendored `aria2-core`:
/// - `aria2-core/src/http/skip_response/handler.rs:320-344` formats 503 as
///   `"Server returned error: 503"` and 403/429 as `"HTTP error: 403"` / `"HTTP error: 429"`.
/// - `aria2-core/src/http/response_processor/processor.rs:300` formats `"HTTP error: {status_code}"`.
/// - `aria2-core/src/http/response_processor/validate.rs:73` formats `"Unexpected HTTP status code: {status}"`.
/// - `aria2-core/src/error.rs:101-102` formats `ServerError { code }` as `"Server returned error: {code}"`.
pub fn detect_retryable_http_status(error_message: &str) -> Option<u16> {
    let lower = error_message.to_ascii_lowercase();
    let prefixes = [
        "http error:",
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
                    if matches!(code, 403 | 429 | 503) {
                        return Some(code);
                    }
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

/// Check whether a cookie's domain matches the target URL's host.
fn cookie_domain_matches(cookie_domain: &str, host: &str) -> bool {
    let host_lower = host.trim().to_ascii_lowercase();
    let domain_clean = cookie_domain
        .trim()
        .trim_start_matches('.')
        .to_ascii_lowercase();
    if domain_clean.is_empty() {
        return true;
    }
    if host_lower == domain_clean {
        return true;
    }
    host_lower.ends_with(&format!(".{domain_clean}"))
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
/// the retry-once guarantee.
#[derive(Debug, Default)]
pub struct RetryOnceTracker {
    /// Original failed GIDs already processed (retried or noted as unreachable/error).
    handled_gids: HashSet<String>,
    /// New GIDs that were created by a Byparr retry.
    retried_gids: HashSet<String>,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum RetryDecision {
    /// First time seeing this failed GID: eligible for Byparr retry.
    Retry,
    /// This GID was itself created by Byparr and failed again: do not retry.
    AlreadyRetriedFailed,
    /// Already processed previously: ignore.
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

    pub fn mark_handled(&mut self, gid: &str) {
        self.handled_gids.insert(gid.to_string());
    }

    pub fn record_retry(&mut self, old_gid: &str, new_gid: &str) {
        self.handled_gids.insert(old_gid.to_string());
        self.retried_gids.insert(new_gid.to_string());
    }
}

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
}

#[async_trait]
impl DownloadModule for ByparrModule {
    fn name(&self) -> &'static str {
        "byparr"
    }

    async fn poll(&mut self, ctx: &mut ModuleContext<'_>) {
        if !ctx.settings.byparr.enabled {
            return;
        }

        let stopped = match ctx.rpc.tell_stopped(0, 100).await {
            Ok(list) => list,
            Err(_) => return,
        };

        for item in stopped {
            let status = item.get("status").and_then(Value::as_str).unwrap_or("");
            if status != "error" {
                continue;
            }
            let Some(gid) = item.get("gid").and_then(Value::as_str) else {
                continue;
            };
            let error_msg = item
                .get("errorMessage")
                .and_then(Value::as_str)
                .unwrap_or("");
            if detect_retryable_http_status(error_msg).is_none() {
                continue;
            }

            match self.tracker.evaluate(gid) {
                RetryDecision::Ignore => continue,
                RetryDecision::AlreadyRetriedFailed => {
                    self.tracker.mark_handled(gid);
                    let existing_replaces = ctx.notes.get(gid).and_then(|n| n.replaces.clone());
                    ctx.notes.insert(
                        gid.to_string(),
                        ModuleNote {
                            module: self.name().to_string(),
                            note: format!("Through Byparr (retry failed: {error_msg})"),
                            replaces: existing_replaces,
                        },
                    );
                    continue;
                }
                RetryDecision::Retry => {}
            }

            let Some(uri) = Self::extract_http_uri(&item) else {
                self.tracker.mark_handled(gid);
                continue;
            };

            let endpoint = format!(
                "{}/v1",
                ctx.settings.byparr.url.trim_end_matches('/')
            );
            let req_body = json!({
                "cmd": "request.get",
                "url": uri,
                "maxTimeout": 60000,
            });

            let resp = match self.http.post(&endpoint).json(&req_body).send().await {
                Ok(r) => r,
                Err(_) => {
                    self.tracker.mark_handled(gid);
                    ctx.notes.insert(
                        gid.to_string(),
                        ModuleNote {
                            module: self.name().to_string(),
                            note: "Byparr unreachable".to_string(),
                            replaces: None,
                        },
                    );
                    continue;
                }
            };

            let body_text = match resp.text().await {
                Ok(t) => t,
                Err(_) => {
                    self.tracker.mark_handled(gid);
                    ctx.notes.insert(
                        gid.to_string(),
                        ModuleNote {
                            module: self.name().to_string(),
                            note: "Byparr unreachable".to_string(),
                            replaces: None,
                        },
                    );
                    continue;
                }
            };

            let parsed = match parse_byparr_response(&body_text) {
                Ok(p) => p,
                Err(e) => {
                    self.tracker.mark_handled(gid);
                    ctx.notes.insert(
                        gid.to_string(),
                        ModuleNote {
                            module: self.name().to_string(),
                            note: e,
                            replaces: None,
                        },
                    );
                    continue;
                }
            };

            if !parsed.status.eq_ignore_ascii_case("ok") {
                self.tracker.mark_handled(gid);
                let msg = if parsed.message.trim().is_empty() {
                    "Byparr failed to solve challenge".to_string()
                } else {
                    parsed.message
                };
                ctx.notes.insert(
                    gid.to_string(),
                    ModuleNote {
                        module: self.name().to_string(),
                        note: msg,
                        replaces: None,
                    },
                );
                continue;
            }

            let Some(solution) = parsed.solution else {
                self.tracker.mark_handled(gid);
                ctx.notes.insert(
                    gid.to_string(),
                    ModuleNote {
                        module: self.name().to_string(),
                        note: "Byparr returned no solution".to_string(),
                        replaces: None,
                    },
                );
                continue;
            };

            // Preserve dir, out, header, user-agent from the failed download.
            let old_opts = ctx.rpc.get_option(gid).await.unwrap_or_default();
            let mut new_opts = Map::new();
            if let Some(dir) = old_opts.get("dir").and_then(Value::as_str) {
                if !dir.is_empty() {
                    new_opts.insert("dir".to_string(), Value::String(dir.to_string()));
                }
            }
            if let Some(out) = old_opts.get("out").and_then(Value::as_str) {
                if !out.is_empty() {
                    new_opts.insert("out".to_string(), Value::String(out.to_string()));
                }
            }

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
            if let Some(cookie_val) = build_cookie_header(&uri, &solution.cookies) {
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

            match ctx.rpc.add_uri(&[uri], &new_opts).await {
                Ok(new_gid) => {
                    let _ = ctx.rpc.remove_download_result(gid).await;
                    self.tracker.record_retry(gid, &new_gid);
                    ctx.notes.remove(gid);
                    ctx.notes.insert(
                        new_gid,
                        ModuleNote {
                            module: self.name().to_string(),
                            note: "Through Byparr".to_string(),
                            replaces: Some(gid.to_string()),
                        },
                    );
                }
                Err(e) => {
                    self.tracker.mark_handled(gid);
                    ctx.notes.insert(
                        gid.to_string(),
                        ModuleNote {
                            module: self.name().to_string(),
                            note: format!("Byparr retry failed: {e}"),
                            replaces: None,
                        },
                    );
                }
            }
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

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
    fn retry_once_tracker_prevents_loops() {
        let mut tracker = RetryOnceTracker::default();
        assert_eq!(tracker.evaluate("gid1"), RetryDecision::Retry);

        tracker.record_retry("gid1", "gid2");
        assert_eq!(tracker.evaluate("gid1"), RetryDecision::Ignore);
        assert_eq!(
            tracker.evaluate("gid2"),
            RetryDecision::AlreadyRetriedFailed
        );

        tracker.mark_handled("gid2");
        assert_eq!(tracker.evaluate("gid2"), RetryDecision::Ignore);
    }
}
