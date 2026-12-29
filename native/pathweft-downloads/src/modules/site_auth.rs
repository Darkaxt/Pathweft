//! Site sign-ins module (DL-21): retries failed HTTP 401, FTP or SFTP auth
//! downloads once with credentials from Credential Manager (`Pathweft/Downloads/Site/<host>/v1`).
//!
//! Security/privacy (DL-09, DL-21): passwords are never logged or written to disk.

use crate::modules::byparr::http_status;
use crate::modules::{DownloadModule, ModuleContext, ModuleNote, preserved_download_options};
use crate::rpc_client::CallError;
use crate::settings::SiteSignIn;
use crate::testing::OVERRIDES;
use async_trait::async_trait;
use serde_json::{Map, Value};
use std::collections::{BTreeMap, HashSet};
use url::Url;

const RESERVED_NOTE: &str = "Signing in";
const UNKNOWN_NOTE: &str = "Sign-in retry sent, outcome unknown";
const REFUSED_NOTE: &str = "The site refused the sign-in";

fn has_standalone_530(text: &str) -> bool {
    let bytes = text.as_bytes();
    let mut i = 0;
    while i + 3 <= bytes.len() {
        if &bytes[i..i + 3] == b"530" {
            let left_ok = i == 0 || !bytes[i - 1].is_ascii_digit();
            let right_ok = i + 3 == bytes.len() || !bytes[i + 3].is_ascii_digit();
            if left_ok && right_ok {
                return true;
            }
        }
        i += 1;
    }
    false
}

/// Whether an engine error message indicates an auth failure for the given URL scheme.
pub fn is_auth_failure(scheme: &str, error_message: &str) -> bool {
    match scheme {
        // The second form is the engine's answer when the sign-in it had was refused.
        "http" | "https" => http_status(error_message) == Some(401) || error_message.to_ascii_lowercase().contains("credentials already tried"),
        "ftp" => {
            let lower = error_message.to_ascii_lowercase();
            has_standalone_530(&lower)
                || lower.contains("login incorrect")
                || lower.contains("ftp command 'pass' rejected")
                || lower.contains("ftp command 'user' rejected")
        }
        "sftp" => {
            let lower = error_message.to_ascii_lowercase();
            lower.contains("authentication failed")
                || lower.contains("no valid credentials")
                || lower.contains("no authentication credentials")
        }
        _ => false,
    }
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
    reserved_urls: HashSet<String>,
}

impl SiteAuthModule {
    pub fn new() -> Self {
        Self {
            handled_gids: HashSet::new(),
            retried_gids: HashSet::new(),
            reserved_urls: HashSet::new(),
        }
    }

    fn extract_uri(item: &Value) -> Option<String> {
        let first = crate::rpc_client::first_file(item);
        if let Some(uris) = first.get("uris").and_then(Value::as_array) {
            for u in uris {
                if let Some(uri) = u.get("uri").and_then(Value::as_str)
                    && (uri.starts_with("http://")
                        || uri.starts_with("https://")
                        || uri.starts_with("ftp://")
                        || uri.starts_with("sftp://"))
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
        global_opts: &BTreeMap<String, Value>,
        is_ftp_or_sftp: bool,
        user: &str,
        password: &str,
    ) -> Map<String, Value> {
        let mut new_opts = preserved_download_options(old_opts, global_opts);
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
        // The kept sign-in takes the place of one typed into the link, which is written nowhere (DL-46).
        let Some(uri) = Self::extract_uri(item).map(|u| crate::resolver::text::without_sign_in(&u)) else {
            return;
        };
        let Ok(parsed) = Url::parse(&uri) else {
            return;
        };
        let error_msg = item
            .get("errorMessage")
            .and_then(Value::as_str)
            .unwrap_or("");
        if !is_auth_failure(parsed.scheme(), error_msg) {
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
                    note: REFUSED_NOTE.to_string(),
                    replaces,
                    url: None,
                },
            );
            return;
        }
        if self.reserved_urls.contains(&uri) {
            self.handled_gids.insert(gid.to_string());
            return;
        }

        let Some(host) = parsed.host_str() else {
            self.handled_gids.insert(gid.to_string());
            return;
        };
        let Some(site) = find_site(&ctx.settings.sites, host) else {
            return;
        };
        let Some(cred_target) = OVERRIDES.site_credential(&site.host) else {
            return;
        };
        let Some(password) = crate::win::read_credential(&cred_target) else {
            return;
        };
        let Ok(old_opts) = ctx.rpc.get_option(gid).await else {
            return;
        };
        let Ok(global_opts) = ctx.rpc.get_global_option().await else {
            return;
        };

        // Reserve durably before adding so a crash or uncertain reply never retries twice.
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
            tracing::warn!("site sign-in retry not attempted: modules.json could not be saved: {e}");
            ctx.notes.remove(gid);
            self.handled_gids.insert(gid.to_string());
            return;
        }
        self.reserved_urls.insert(uri.clone());

        let is_ftp_or_sftp = matches!(parsed.scheme(), "ftp" | "sftp");
        let new_opts = Self::build_retry_options(&old_opts, &global_opts, is_ftp_or_sftp, &site.user, &password);
        self.handled_gids.insert(gid.to_string());

        match crate::links::add_instead(ctx.rpc, gid, &[uri.clone()], &new_opts).await {
            Ok(new_gid) => {
                self.retried_gids.insert(new_gid.clone());
                self.reserved_urls.remove(&uri);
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
                self.reserved_urls.remove(&uri);
                ctx.notes.insert(
                    gid.to_string(),
                    ModuleNote {
                        module: self.name().to_string(),
                        note: format!("Sign-in retry failed: {e}"),
                        replaces: None,
                        url: None,
                    },
                );
                let _ = ctx.persist();
            }
            Err(CallError::Uncertain(_)) => {
                ctx.notes.insert(
                    gid.to_string(),
                    ModuleNote {
                        module: self.name().to_string(),
                        note: UNKNOWN_NOTE.to_string(),
                        replaces: None,
                        url: Some(uri),
                    },
                );
                let _ = ctx.persist();
            }
        }
    }
}

#[async_trait]
impl DownloadModule for SiteAuthModule {
    fn name(&self) -> &'static str {
        "site_auth"
    }

    fn restore(&mut self, notes: &BTreeMap<String, ModuleNote>) {
        // After a service restart, an unfinished "Signed in" download comes back without its
        // password (DL-22), so it must NOT be placed in `retried_gids`: it gets the password again.
        for (gid, note) in notes {
            if note.module != self.name() {
                continue;
            }
            if note.note == RESERVED_NOTE || note.note == UNKNOWN_NOTE {
                if let Some(url) = &note.url {
                    self.reserved_urls.insert(url.clone());
                }
                self.handled_gids.insert(gid.clone());
            } else if note.note == REFUSED_NOTE {
                self.handled_gids.insert(gid.clone());
            } else if let Some(old) = &note.replaces {
                self.handled_gids.insert(old.clone());
            }
        }
    }

    async fn poll(&mut self, ctx: &mut ModuleContext<'_>) {
        if ctx.settings.sites.is_empty() {
            return;
        }
        let Ok(stopped) = ctx
            .rpc
            .tell_stopped_all_keys(&["gid", "status", "errorCode", "errorMessage", "dir", "pathweftFiles"])
            .await
        else {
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
    fn extract_uri_reads_pathweft_files_summary() {
        let row = serde_json::json!({
            "gid": "1",
            "pathweftFiles": {
                "count": 1,
                "selectedCount": 1,
                "first": { "index": "1", "path": "D:/Out/a.bin", "length": "10", "completedLength": "0", "uris": [{ "uri": "https://site.test/file.zip", "status": "used" }] }
            }
        });
        assert_eq!(
            SiteAuthModule::extract_uri(&row).as_deref(),
            Some("https://site.test/file.zip")
        );
    }

    #[test]
    fn detects_scheme_specific_auth_failures_only() {
        assert!(is_auth_failure("https", "HTTP error: 401"));
        assert!(is_auth_failure("http", "Recoverable error: HTTP authentication failed: Authentication failed: HTTP 401"));
        assert!(!is_auth_failure("https", "HTTP error: 403"));
        assert!(!is_auth_failure("https", "530 Login incorrect"));
        assert!(is_auth_failure("ftp", "FTP error: 530 Login incorrect"));
        assert!(!is_auth_failure("ftp", "transferred 1530 bytes"));
        assert!(is_auth_failure("sftp", "Authentication failed (password)"));
        assert!(!is_auth_failure("https", "Authentication failed (password)"));
    }

    /// #501: the service stopped after the reservation and the open move were written, and before the note of the outcome was.
    #[test]
    fn a_reservation_of_a_move_the_list_answers_for_does_not_hold_up_the_next_refusal() {
        let dir = std::env::temp_dir().join(format!("pathweft-auth-{}", hex::encode(rand::random::<[u8; 6]>())));
        std::fs::create_dir_all(&dir).unwrap();
        let reserved = |url: &str| ModuleNote { module: "site_auth".into(), note: RESERVED_NOTE.into(), replaces: None, url: Some(url.into()) };
        let notes = BTreeMap::from([("moved".to_string(), reserved("https://a.example/f")), ("other".to_string(), reserved("https://b.example/f")), ("byparrs".to_string(), ModuleNote { module: "byparr".into(), ..reserved("https://c.example/f") })]);
        super::super::write_json_atomic(&dir.join("modules.json"), &notes).unwrap();
        assert_eq!(super::super::open_sign_ins(&dir), ["moved", "other"]);
        super::super::drop_answered(&dir, &HashSet::from(["moved".to_string(), "byparrs".to_string()]));
        assert!(super::super::load_notes(&dir.join("modules.json")).contains_key("byparrs"), "Byparr tries a link once (#503)");
        let mut m = SiteAuthModule::new();
        m.restore(&super::super::load_notes(&dir.join("modules.json")));
        assert!(!m.reserved_urls.contains("https://a.example/f") && !m.handled_gids.contains("moved"));
        assert!(m.reserved_urls.contains("https://b.example/f") && m.handled_gids.contains("other"));
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[test]
    fn restore_allows_signed_in_downloads_to_reauthenticate_after_restart() {
        let mut m = SiteAuthModule::new();
        let mut notes = BTreeMap::new();
        notes.insert(
            "gid2".into(),
            ModuleNote {
                module: "site_auth".into(),
                note: "Signed in".into(),
                replaces: Some("gid1".into()),
                url: None,
            },
        );
        m.restore(&notes);
        assert!(m.handled_gids.contains("gid1"));
        assert!(!m.retried_gids.contains("gid2"));
        assert!(!m.handled_gids.contains("gid2"));
    }
}
