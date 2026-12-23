//! Site sign-ins module (DL-21): retries failed HTTP 401, FTP or SFTP auth
//! downloads once with credentials from Credential Manager (`Pathweft/Downloads/Site/<host>/v1`).
//!
//! Security/privacy (DL-09, DL-21): passwords are never logged or written to disk.

use crate::modules::byparr::http_status;
use crate::modules::{DownloadModule, ModuleContext, ModuleNote};
use crate::rpc_client::CallError;
use crate::settings::SiteSignIn;
use crate::testing::OVERRIDES;
use async_trait::async_trait;
use serde_json::{Map, Value};
use std::collections::{BTreeMap, HashSet};
use url::Url;

/// Whether an engine error message indicates an HTTP 401, FTP, or SFTP sign-in failure.
pub fn is_auth_failure(error_message: &str) -> bool {
    if http_status(error_message) == Some(401) {
        return true;
    }
    let lower = error_message.to_ascii_lowercase();
    // FTP 530 / USER or PASS rejection, and SFTP AuthFailed / NoCredentials.
    lower.contains("530")
        || lower.contains("authentication failed")
        || lower.contains("no valid credentials")
        || lower.contains("no authentication credentials")
        || lower.contains("login incorrect")
        || (lower.contains("pass") && lower.contains("rejected"))
        || (lower.contains("user") && lower.contains("rejected"))
}

/// Match a URL host against a configured site entry (exact or `*.host` for subdomains).
pub fn host_matches(pattern: &str, host: &str) -> bool {
    let pat = pattern.trim().to_ascii_lowercase();
    let h = host.trim().to_ascii_lowercase();
    if pat.is_empty() || h.is_empty() {
        return false;
    }
    if let Some(suffix) = pat.strip_prefix("*.") {
        !suffix.is_empty() && (h == suffix || h.ends_with(&format!(".{suffix}")))
    } else {
        h == pat
    }
}

pub fn find_site<'a>(sites: &'a [SiteSignIn], host: &str) -> Option<&'a SiteSignIn> {
    // Prefer exact match over wildcard.
    sites
        .iter()
        .find(|s| !s.host.trim().starts_with("*.") && host_matches(&s.host, host))
        .or_else(|| sites.iter().find(|s| host_matches(&s.host, host)))
}

pub struct SiteAuthModule {
    handled_gids: HashSet<String>,
    retried_gids: HashSet<String>,
}

impl SiteAuthModule {
    pub fn new() -> Self {
        Self {
            handled_gids: HashSet::new(),
            retried_gids: HashSet::new(),
        }
    }

    fn extract_uri(item: &Value) -> Option<String> {
        let files = item.get("files")?.as_array()?;
        for file in files {
            if let Some(uris) = file.get("uris").and_then(Value::as_array) {
                for u in uris {
                    if let Some(uri) = u.get("uri").and_then(Value::as_str) {
                        if uri.starts_with("http://")
                            || uri.starts_with("https://")
                            || uri.starts_with("ftp://")
                            || uri.starts_with("sftp://")
                        {
                            return Some(uri.to_string());
                        }
                    }
                }
            }
        }
        None
    }

    fn build_retry_options(
        old_opts: &BTreeMap<String, Value>,
        is_ftp_or_sftp: bool,
        user: &str,
        password: &str,
    ) -> Map<String, Value> {
        let mut new_opts = Map::new();
        for key in [
            "dir",
            "out",
            "follow-torrent",
            "follow-metalink",
            "user-agent",
            "referer",
        ] {
            if let Some(val) = old_opts.get(key).and_then(Value::as_str) {
                if !val.is_empty() {
                    new_opts.insert(key.to_string(), Value::String(val.to_string()));
                }
            }
        }
        if let Some(header) = old_opts.get("header") {
            if !header.is_null() {
                new_opts.insert("header".to_string(), header.clone());
            }
        }
        if is_ftp_or_sftp {
            new_opts.insert("ftp-user".to_string(), Value::String(user.to_string()));
            new_opts.insert("ftp-passwd".to_string(), Value::String(password.to_string()));
        } else {
            new_opts.insert("http-user".to_string(), Value::String(user.to_string()));
            new_opts.insert("http-passwd".to_string(), Value::String(password.to_string()));
        }
        new_opts
    }

    async fn handle_failed_item(&mut self, ctx: &mut ModuleContext<'_>, item: &Value) {
        let Some(gid) = item.get("gid").and_then(Value::as_str) else {
            return;
        };
        if self.handled_gids.contains(gid) {
            return;
        }
        let error_msg = item
            .get("errorMessage")
            .and_then(Value::as_str)
            .unwrap_or("");
        if !is_auth_failure(error_msg) {
            return;
        }
        // Do not overlap with links.rs (DL-16) or another module (Byparr).
        if ctx.owned.read().is_ok_and(|o| o.contains(gid)) {
            return;
        }
        if ctx.notes.get(gid).is_some_and(|n| n.module != self.name()) {
            return;
        }

        if self.retried_gids.contains(gid) {
            self.handled_gids.insert(gid.to_string());
            let replaces = ctx.notes.get(gid).and_then(|n| n.replaces.clone());
            ctx.notes.insert(
                gid.to_string(),
                ModuleNote {
                    module: self.name().to_string(),
                    note: "The site refused the sign-in".to_string(),
                    replaces,
                    url: None,
                },
            );
            return;
        }

        let Some(uri) = Self::extract_uri(item) else {
            self.handled_gids.insert(gid.to_string());
            return;
        };
        let Ok(parsed) = Url::parse(&uri) else {
            self.handled_gids.insert(gid.to_string());
            return;
        };
        let Some(host) = parsed.host_str() else {
            self.handled_gids.insert(gid.to_string());
            return;
        };
        let Some(site) = find_site(&ctx.settings.sites, host) else {
            return;
        };
        let cred_target = OVERRIDES.site_credential(&site.host);
        let Some(password) = crate::win::read_credential(&cred_target) else {
            return;
        };
        let Ok(old_opts) = ctx.rpc.get_option(gid).await else {
            return;
        };

        let is_ftp_or_sftp = matches!(parsed.scheme(), "ftp" | "sftp");
        let new_opts = Self::build_retry_options(&old_opts, is_ftp_or_sftp, &site.user, &password);
        self.handled_gids.insert(gid.to_string());

        match ctx.rpc.add_uri(&[uri], &new_opts).await {
            Ok(new_gid) => {
                let _ = ctx.rpc.remove_download_result(gid).await;
                self.retried_gids.insert(new_gid.clone());
                ctx.notes.remove(gid);
                ctx.notes.insert(
                    new_gid,
                    ModuleNote {
                        module: self.name().to_string(),
                        note: "Signed in".to_string(),
                        replaces: Some(gid.to_string()),
                        url: None,
                    },
                );
                let _ = ctx.persist();
            }
            Err(CallError::Rejected(e)) => {
                ctx.notes.insert(
                    gid.to_string(),
                    ModuleNote {
                        module: self.name().to_string(),
                        note: format!("Sign-in retry failed: {e}"),
                        replaces: None,
                        url: None,
                    },
                );
            }
            Err(CallError::Uncertain(_)) => {}
        }
    }
}

#[async_trait]
impl DownloadModule for SiteAuthModule {
    fn name(&self) -> &'static str {
        "site_auth"
    }

    fn restore(&mut self, notes: &BTreeMap<String, ModuleNote>) {
        for (gid, note) in notes {
            if note.module != self.name() {
                continue;
            }
            if let Some(old) = &note.replaces {
                self.handled_gids.insert(old.clone());
                self.retried_gids.insert(gid.clone());
            } else {
                self.handled_gids.insert(gid.clone());
            }
        }
    }

    async fn poll(&mut self, ctx: &mut ModuleContext<'_>) {
        if ctx.settings.sites.is_empty() {
            return;
        }
        let Ok(stopped) = ctx.rpc.tell_stopped_all().await else {
            return;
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
    fn matches_exact_and_wildcard_hosts_without_lookalikes() {
        assert!(host_matches("example.com", "EXAMPLE.COM"));
        assert!(!host_matches("example.com", "sub.example.com"));
        assert!(host_matches("*.example.com", "sub.example.com"));
        assert!(host_matches("*.example.com", "example.com"));
        assert!(!host_matches("*.example.com", "notexample.com"));
    }

    #[test]
    fn detects_http_ftp_and_sftp_auth_failures() {
        assert!(is_auth_failure("HTTP error: 401"));
        assert!(is_auth_failure("FTP error: 530 Login incorrect"));
        assert!(is_auth_failure("Authentication failed (password)"));
        assert!(!is_auth_failure("HTTP error: 403"));
        assert!(!is_auth_failure("HTTP error: 404"));
    }
}
