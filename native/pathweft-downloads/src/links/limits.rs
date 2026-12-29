//! What Mega's transfer limit holds back (HOST-17, MEGA-R1, MEGA-R9). It is looked at where an address is asked for, so nothing on the way
//! there, a Resume, a restart or a mirror, asks Mega before the time is over.

use super::engine::NotGiven;
use super::{Job, Links, Source, Store, Work, now};
use crate::mega;
use crate::mega::link::{FolderLink, MegaLink};
use serde::{Deserialize, Serialize};

pub(super) const MEGA: &str = "mega";
/// Mega gives no larger file to somebody without a paid account in one go: 5 GiB.
const LARGE: u64 = 5 * 1024 * 1024 * 1024;

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub(super) struct Limit {
    /// Stable non-secret file identity (`file:<id>` or `folder:<folder>/<node>`).
    page: String,
    /// The account it was asked for with; empty without one.
    #[serde(default, skip_serializing_if = "String::is_empty")]
    user: String,
    until: u64,
}

/// Stable identity of a Mega file without its share key (#722).
pub(super) fn file_id_of(page: &str) -> Option<String> {
    if page.starts_with("file:") || page.starts_with("folder:") {
        return Some(page.to_string());
    }
    match mega::link::parse(page)? {
        MegaLink::File(link) => Some(match link.folder {
            Some(folder) => format!("folder:{folder}/{}", link.id),
            None => format!("file:{}", link.id),
        }),
        MegaLink::Folder(FolderLink { id, node: Some(node), .. }) => Some(format!("folder:{id}/{node}")),
        _ => None,
    }
}

fn id_of(source: &Source) -> Option<String> {
    match source {
        Source::Host { host, page, .. } if host == MEGA => file_id_of(page),
        _ => None,
    }
}

impl Store {
    /// Converts older full-URL holds on disk to non-secret file identities and drops anything unrecognized (#722).
    pub(super) fn migrate_limits(&mut self) -> bool {
        let mut changed = false;
        let mut kept = Vec::with_capacity(self.limits.len());
        for mut l in std::mem::take(&mut self.limits) {
            if l.page.starts_with("file:") || l.page.starts_with("folder:") {
                kept.push(l);
            } else if let Some(id) = file_id_of(&l.page) {
                l.page = id;
                kept.push(l);
                changed = true;
            } else {
                changed = true;
            }
        }
        self.limits = kept;
        changed
    }

    /// The time a limit met with `id` ends at. A shorter one does not take the place of a longer.
    fn limit_met(&mut self, id: &str, user: &str, until: u64, now: u64) {
        self.limits.retain(|l| l.until > now && !(l.page == id && l.user == user && l.until <= until));
        self.limits.push(Limit { page: id.into(), user: user.into(), until });
    }

    /// When Mega may be asked for this file again: its own limit, that of the account it would be asked for with, and with `all` any.
    fn limited_until(&self, id: &str, user: &str, all: bool, now: u64) -> Option<u64> {
        let holds = |l: &&Limit| l.until > now && (all || l.page == id || !user.is_empty() && l.user.eq_ignore_ascii_case(user));
        self.limits.iter().filter(holds).map(|l| l.until).max()
    }
}

impl Links {
    /// The account Mega's files are asked for with at the moment; empty when they go without one.
    fn mega_user(&self) -> String {
        self.signed_in(MEGA).filter(|s| s.account.trouble().is_none()).map(|s| s.user).unwrap_or_default()
    }

    /// Mega said how long its limit lasts for `user` (the account the request/transfer actually used; empty for anonymous).
    pub(super) fn limit_met(&self, source: &Source, user: &str, seconds: u64) {
        self.limit_until(source, user, now() + seconds);
    }

    /// Records a durable limit deadline `until` (Unix seconds) for `source` and `user`.
    pub(super) fn limit_until(&self, source: &Source, user: &str, until: u64) {
        let Some(id) = id_of(source) else { return };
        let at = now();
        if until <= at {
            return;
        }
        self.store().limit_met(&id, user, until, at);
        let _ = self.save();
    }

    /// Why Mega is not asked for this file now.
    pub(super) fn held_by_limit(&self, source: &Source) -> Option<NotGiven> {
        let id = id_of(source)?;
        let until = self.store().limited_until(&id, &self.mega_user(), self.settings().mega.all_wait, now())?;
        let seconds = until.saturating_sub(now()).max(1);
        Some(NotGiven { message: format!("Mega: {}", mega::MegaError::Limit { seconds }), retry: Some(seconds), ..Default::default() })
    }

    /// With the setting on, a file over 5 GiB waits for a paid account. Its size is the one of the list; the kind of the account is asked for once.
    pub(super) async fn too_large(&self, job: &Job) -> Option<NotGiven> {
        self.too_large_with(job, &crate::resolver::hosts::mega::Api(&self.account_web())).await
    }

    async fn too_large_with(&self, job: &Job, http: &dyn mega::api::Http) -> Option<NotGiven> {
        let Work::File { source } = &job.work else { return None };
        id_of(source).filter(|_| job.size > LARGE && self.settings().mega.large_need_paid)?;
        let paid = match self.signed_in(MEGA) {
            Some(own) => own.account.paid(http, &own.user).await,
            None => Ok(false),
        };
        too_large_result(paid)
    }
}

fn too_large_result(paid: Result<bool, mega::MegaError>) -> Option<NotGiven> {
    match paid {
        Ok(true) => None,
        Ok(false) => Some("Mega: Over 5 GB, which waits for a paid account; Settings, Downloads, Mega has the switch".to_string().into()),
        Err(mega::MegaError::Again { seconds }) => Some(NotGiven { message: format!("Mega: {}", mega::MegaError::Again { seconds }), retry: Some(seconds), ..Default::default() }),
        Err(e) => Some(NotGiven { message: format!("Mega: {e}"), retry: Some(300), ..Default::default() }),
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_limit_holds_its_file_and_its_account_until_it_ends() {
        let mut s = Store::default();
        s.limit_met("a", "", 200, 100);
        assert_eq!((s.limited_until("a", "", false, 100), s.limited_until("b", "", false, 100), s.limited_until("b", "", true, 100)), (Some(200), None, Some(200)));
        s.limit_met("c", "Me", 300, 100);
        // The account's holds every file asked for with it, another account or none only the file that met it.
        assert_eq!((s.limited_until("b", "me", false, 100), s.limited_until("b", "you", false, 100), s.limited_until("c", "", false, 100)), (Some(300), None, Some(300)));
        assert_eq!((s.limited_until("a", "", true, 299), s.limited_until("c", "me", true, 300)), (Some(300), None));
        s.limit_met("a", "", 150, 100);
        assert_eq!(s.limited_until("a", "", false, 100), Some(200));
        // What has ended goes.
        s.limit_met("d", "", 900, 400);
        assert_eq!(s.limits.len(), 1);
    }

    #[test]
    fn limits_store_nonsecret_ids_and_migrate_old_share_links() {
        let key = "0123456789abcdef0123456789abcdef0123456789a";
        let file_url = format!("https://mega.nz/file/AAAAbbbb#{key}");
        let folder_url = format!("https://mega.nz/folder/FFFFgggg#0123456789abcdef012345/file/NNNNmmmm");
        assert_eq!(file_id_of(&file_url).as_deref(), Some("file:AAAAbbbb"));
        assert_eq!(file_id_of(&folder_url).as_deref(), Some("folder:FFFFgggg/NNNNmmmm"));
        let mut s = Store {
            limits: vec![
                Limit { page: file_url, user: String::new(), until: 900 },
                Limit { page: folder_url, user: "me".into(), until: 900 },
                Limit { page: "https://mega.nz/not-a-link".into(), user: String::new(), until: 900 },
            ],
            ..Default::default()
        };
        assert!(s.migrate_limits());
        assert_eq!(s.limits.len(), 2);
        let serialized = serde_json::to_string(&s).unwrap();
        assert!(!serialized.contains(key) && !serialized.contains("0123456789abcdef012345"), "{serialized}");
        assert_eq!(s.limited_until("file:AAAAbbbb", "", false, 100), Some(900));
        assert_eq!(s.limited_until("folder:FFFFgggg/NNNNmmmm", "me", false, 100), Some(900));
    }

    #[tokio::test]
    async fn address_discards_answer_when_sign_in_changes_in_flight_and_reports_account_usage() {
        use crate::mega::api::Http;
        use crate::mega::crypt::FileKey;
        use crate::mega::link::FileLink;
        use crate::mega::signed::{Account, Kept};
        use async_trait::async_trait;
        use serde_json::Value;
        use std::sync::{Arc, Mutex};

        struct MemKept(Mutex<(Option<String>, Option<String>)>);
        impl Kept for MemKept {
            fn password(&self) -> Option<String> { self.0.lock().unwrap().0.clone() }
            fn session(&self) -> Option<String> { self.0.lock().unwrap().1.clone() }
            fn keep(&self, session: Option<&str>) -> Result<(), String> {
                self.0.lock().unwrap().1 = session.map(str::to_string);
                Ok(())
            }
        }
        impl Kept for Arc<MemKept> {
            fn password(&self) -> Option<String> { (**self).password() }
            fn session(&self) -> Option<String> { (**self).session() }
            fn keep(&self, session: Option<&str>) -> Result<(), String> { (**self).keep(session) }
        }

        struct MutatingHttp {
            kept: Arc<MemKept>,
            mutate_on_g: bool,
        }
        #[async_trait]
        impl Http for MutatingHttp {
            async fn post(&self, _url: &str, body: Value, _most: usize) -> Result<(u16, Option<u64>, Vec<u8>), String> {
                if self.mutate_on_g && body[0]["a"] == "g" {
                    // Simulate sign-in password change while the address request is in flight (#709).
                    self.kept.0.lock().unwrap().0 = Some("new-password".into());
                    return Ok((200, Some(3600), b"[-17]".to_vec()));
                }
                Ok((200, None, br#"[{"g":"https://g.example/f","s":10}]"#.to_vec()))
            }
        }

        let key = FileKey::parse("0123456789abcdef0123456789abcdef0123456789a").unwrap();
        let link = FileLink { id: "AAAAbbbb".into(), key, folder: None };
        let kept = Arc::new(MemKept(Mutex::new((None, None))));
        let account = Account::new(Box::new(Arc::clone(&kept)));
        // Anonymous fallback reports with_account == false (#718).
        let (addr, used) = account.address(&MutatingHttp { kept: Arc::clone(&kept), mutate_on_g: false }, "me@example.com", &link).await.unwrap();
        assert_eq!((addr.url.as_str(), used), ("https://g.example/f", false));
        // Sign-in change during in-flight address request discards the stale limit and asks again without failing (#709).
        let err = account.address_used(&MutatingHttp { kept: Arc::clone(&kept), mutate_on_g: true }, "me@example.com", &link).await.unwrap_err();
        assert!(matches!(err, (mega::MegaError::Again { seconds: 5 }, false)), "{err:?}");

        // #707(b): anonymous fallback hitting a limit reports used=false so the account is not held.
        struct AnonLimitHttp;
        #[async_trait]
        impl Http for AnonLimitHttp {
            async fn post(&self, _url: &str, _body: Value, _most: usize) -> Result<(u16, Option<u64>, Vec<u8>), String> {
                Ok((200, Some(3600), b"[-17]".to_vec()))
            }
        }
        let err = account.address_used(&AnonLimitHttp, "me@example.com", &link).await.unwrap_err();
        assert!(matches!(err, (mega::MegaError::Limit { seconds: 3600 }, false)), "{err:?}");
    }

    #[tokio::test]
    async fn limit_holds_track_actual_account_across_switch_509_and_restart() {
        use super::super::replacement::tests::{mock_rpc, test_links};
        use crate::links::Handed;
        use serde_json::json;

        let key = "0123456789abcdef0123456789abcdef0123456789a";
        let src_a = Source::Host { host: MEGA.into(), page: format!("https://mega.nz/file/AAAAbbbb#{key}"), key: None };
        let src_b = Source::Host { host: MEGA.into(), page: format!("https://mega.nz/file/CCCCdddd#{key}"), key: None };

        let (links, dir) = test_links(mock_rpc(|_, _| json!({ "jsonrpc": "2.0", "id": "pathweft", "result": "OK" })).await);
        // (a) Limit with account A holds another file when signed in as A, not as B.
        links.limit_met(&src_a, "a@example.com", 3600);
        assert!(links.store().limited_until("file:CCCCdddd", "a@example.com", false, now()).is_some());
        assert!(links.store().limited_until("file:CCCCdddd", "b@example.com", false, now()).is_none());

        // (b) Limit on anonymous fallback holds only that file, not another file of account B.
        links.store().limits.clear();
        links.limit_met(&src_a, "", 3600);
        assert!(links.store().limited_until("file:AAAAbbbb", "b@example.com", false, now()).is_some());
        assert!(links.store().limited_until("file:CCCCdddd", "b@example.com", false, now()).is_none());

        // (c) Running transfer started with A gets a 509 after sign-in switched to B: hold is A's, not B's.
        links.store().limits.clear();
        let mut h: Handed = serde_json::from_value(json!({
            "source": { "kind": "host", "host": "mega", "page": format!("https://mega.nz/file/AAAAbbbb#{key}") },
            "account_user": "a@example.com"
        })).unwrap();
        h.key = "k".into();
        links.store().downloads.insert("g1".into(), h);
        links.save().unwrap();
        // (d) Reload after a restart: Handed.account_user is still A.
        let reloaded = Links::new(
            mock_rpc(|_, _| json!({ "jsonrpc": "2.0", "id": "pathweft", "result": "OK" })).await,
            std::sync::Arc::new(std::sync::RwLock::new(crate::resolver::web::Clients::new(Default::default()).unwrap())),
            std::sync::Arc::new(std::sync::RwLock::new(crate::settings::Settings::default())),
            Default::default(),
            &dir,
            Default::default(),
        ).unwrap();
        assert_eq!(reloaded.store().downloads["g1"].account_user, "a@example.com");
        // Switch current sign-in in settings to B, then simulate 509 on running transfer g1.
        reloaded.settings.write().unwrap().sites.push(crate::settings::SiteSignIn { host: "mega.nz".into(), user: "b@example.com".into() });
        let row = json!({
            "gid": "g1", "status": "error", "errorCode": "22",
            "errorMessage": "Recoverable error: Server returned error: 509",
            "completedLength": "0",
            "files": [{ "path": "D:/Out/f.bin", "uris": [{ "uri": "https://g.example/f" }] }]
        });
        assert!(reloaded.wait_again(&row, serde_json::Map::new()).await);
        assert!(reloaded.store().limited_until("file:CCCCdddd", "a@example.com", false, now()).is_some());
        assert!(reloaded.store().limited_until("file:CCCCdddd", "b@example.com", false, now()).is_none());
        assert!(reloaded.held_by_limit(&src_b).is_none());
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[tokio::test]
    async fn too_large_retries_in_5_seconds_when_sign_in_changes_during_paid_inquiry() {
        use super::super::replacement::tests::{mock_rpc, test_links};
        use crate::mega::api::Http;
        use async_trait::async_trait;
        use serde_json::{Value, json};

        let (links, dir) = test_links(mock_rpc(|_, _| json!({ "jsonrpc": "2.0", "id": "pathweft", "result": "OK" })).await);
        {
            let mut s = links.settings.write().unwrap();
            s.mega.large_need_paid = true;
            s.sites.push(crate::settings::SiteSignIn { host: "mega.nz".into(), user: "a@example.com".into() });
        }
        // Http that returns a transient network error vs Again: test real too_large_with path.
        struct ChangedHttp;
        #[async_trait]
        impl Http for ChangedHttp {
            async fn post(&self, _url: &str, _body: Value, _most: usize) -> Result<(u16, Option<u64>, Vec<u8>), String> {
                Ok((200, None, b"[-3]".to_vec()))
            }
        }
        let key = "0123456789abcdef0123456789abcdef0123456789a";
        let job: Job = serde_json::from_value(json!({
            "id": "job-big",
            "work": { "kind": "file", "source": { "kind": "host", "host": "mega", "page": format!("https://mega.nz/file/AAAAbbbb#{key}") } },
            "name": "big.bin",
            "size": LARGE + 1,
            "dir": "D:\\Out"
        })).unwrap();
        // With no password stored in Credential Manager, paid() returns Ok(false) (waits for paid account).
        let res = links.too_large_with(&job, &ChangedHttp).await.unwrap();
        assert!(res.retry.is_none() && res.message.contains("Over 5 GB"));
        // Sign-in change during paid inquiry produces Again { seconds: 5 }, which too_large turns into a 5s retry (other errors stay 300s).
        assert_eq!(too_large_result(Err(mega::MegaError::Again { seconds: 5 })).and_then(|n| n.retry), Some(5));
        assert_eq!(too_large_result(Err(mega::MegaError::Other("network".into()))).and_then(|n| n.retry), Some(300));
        let _ = std::fs::remove_dir_all(&dir);
    }
}
