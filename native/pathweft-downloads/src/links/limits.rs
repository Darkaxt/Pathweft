//! What Mega's transfer limit holds back (HOST-17, MEGA-R1, MEGA-R9). It is looked at where an address is asked for, so nothing on the way
//! there, a Resume, a restart or a mirror, asks Mega before the time is over.

use super::accounts::SignedIn;
use super::engine::NotGiven;
use super::{Links, Source, Store, now};
use crate::mega;
use crate::mega::link::{FolderLink, MegaLink};
use crate::resolver::hosts::Direct;
use serde::{Deserialize, Serialize};

pub(super) const MEGA: &str = "mega";
/// Mega gives no larger file to somebody without a paid account in one go: 5 GiB.
const LARGE: u64 = 5 * 1024 * 1024 * 1024;
const LARGE_MSG: &str = "Mega: Over 5 GB, which waits for a paid account; Settings, Downloads, Mega has the switch";

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub(super) struct Limit {
    /// Stable non-secret file identity (`file:<id>` or `folder:<folder>/<node>`), or empty for an account-only limit (#707).
    #[serde(default, skip_serializing_if = "String::is_empty")]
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
            if l.page.starts_with("file:") || l.page.starts_with("folder:") || (l.page.is_empty() && !l.user.is_empty()) {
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
        self.limits.retain(|l| l.until > now && !(l.page == id && l.user.eq_ignore_ascii_case(user) && l.until <= until));
        self.limits.push(Limit { page: id.into(), user: user.into(), until });
    }

    /// When Mega may be asked for this file again: its own limit, that of the account it would be asked for with, and with `all` any.
    fn limited_until(&self, id: &str, user: &str, all: bool, now: u64) -> Option<u64> {
        let holds = |l: &&Limit| l.until > now && (all || l.page == id || !user.is_empty() && l.user.eq_ignore_ascii_case(user));
        self.limits.iter().filter(holds).map(|l| l.until).max()
    }
}

impl Links {
    /// The account Mega's files are asked for with at the moment; empty when none or refused (I6, never looks at trouble text).
    fn mega_user_of<'a>(account: Option<&'a SignedIn<'_>>) -> &'a str {
        account.filter(|s| !s.account.is_refused_for(&s.identity)).map(|s| s.user.as_str()).unwrap_or("")
    }

    /// Records a durable limit deadline for `user` without a specific file, e.g. from Check (#707).
    pub(super) fn account_limit_met(&self, user: &str, seconds: u64) {
        if user.is_empty() || seconds == 0 {
            return;
        }
        let at = now();
        self.store().limit_met("", user, at + seconds, at);
        let _ = self.save();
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

    /// Why Mega is not asked for this file now, using the caller's snapshotted account outside the store lock (#725).
    pub(super) fn held_by_limit(&self, source: &Source, account: Option<&SignedIn<'_>>) -> Option<NotGiven> {
        let id = id_of(source)?;
        let user = Self::mega_user_of(account);
        let all = self.settings().mega.all_wait;
        let at = now();
        let until = self.store().limited_until(&id, user, all, at)?;
        let seconds = until.saturating_sub(at).max(1);
        Some(NotGiven { message: format!("Mega: {}", mega::MegaError::Limit { seconds }), retry: Some(seconds), ..Default::default() })
    }

    /// Pre-address gate for MEGA-R9 / #724: when the switch is on and size > 5 GiB, ensures `account` is an eligible paid sign-in under its snapshotted identity.
    pub(super) async fn large_file_gate_before(&self, source: &Source, size: u64, account: Option<&SignedIn<'_>>) -> Result<bool, NotGiven> {
        self.large_file_gate_before_with(source, size, account, &crate::resolver::hosts::mega::Api(&self.account_web())).await
    }

    async fn large_file_gate_before_with(&self, source: &Source, size: u64, account: Option<&SignedIn<'_>>, http: &dyn mega::api::Http) -> Result<bool, NotGiven> {
        if id_of(source).is_none() || size <= LARGE || !self.settings().mega.large_need_paid {
            return Ok(false);
        }
        let Some(own) = account else {
            return Err(LARGE_MSG.to_string().into());
        };
        match own.account.paid_for(http, &own.identity, &own.user).await {
            Ok(true) => {
                if !own.account.unchanged(&own.identity, &own.user) {
                    return Err(NotGiven { message: "Mega: The sign-in changed while checking the account".into(), retry: Some(5), ..Default::default() });
                }
                Ok(true)
            }
            Ok(false) => Err(LARGE_MSG.to_string().into()),
            Err(mega::MegaError::Limit { seconds }) => {
                self.limit_met(source, &own.user, seconds);
                Err(NotGiven { message: format!("Mega: {}", mega::MegaError::Limit { seconds }), retry: Some(seconds), ..Default::default() })
            }
            Err(mega::MegaError::Again { seconds }) => Err(NotGiven { message: format!("Mega: {}", mega::MegaError::Again { seconds }), retry: Some(seconds), ..Default::default() }),
            Err(e) => Err(NotGiven { message: format!("Mega: {e}"), retry: Some(300), ..Default::default() }),
        }
    }

    /// Post-address gate for MEGA-R9 / #724: ensures a > 5 GiB address actually came from the eligible paid account under the same identity,
    /// including when the size only became known from the address itself.
    pub(super) async fn large_file_gate_after(
        &self,
        source: &Source,
        known_size: u64,
        direct: &Direct,
        account: Option<&SignedIn<'_>>,
        paid_checked: bool,
    ) -> Result<(), NotGiven> {
        self.large_file_gate_after_with(source, known_size, direct, account, paid_checked, &crate::resolver::hosts::mega::Api(&self.account_web())).await
    }

    async fn large_file_gate_after_with(
        &self,
        source: &Source,
        known_size: u64,
        direct: &Direct,
        account: Option<&SignedIn<'_>>,
        paid_checked: bool,
        http: &dyn mega::api::Http,
    ) -> Result<(), NotGiven> {
        let actual_size = direct.size.unwrap_or(known_size).max(known_size);
        if id_of(source).is_none() || actual_size <= LARGE || !self.settings().mega.large_need_paid {
            return Ok(());
        }
        if !direct.with_account {
            return Err(LARGE_MSG.to_string().into());
        }
        if !paid_checked {
            self.large_file_gate_before_with(source, actual_size, account, http).await?;
        }
        let still_same = account.is_some_and(|own| own.account.unchanged(&own.identity, &own.user));
        if !still_same {
            return Err(NotGiven { message: "Mega: The sign-in changed while checking the account".into(), retry: Some(5), ..Default::default() });
        }
        Ok(())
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
        // #707(a) / S2: 3,600 s limit while sign-in changes stays 3,600 s (NEVER becomes 5 s!) and carries the old user.
        struct LimitAndSwitchHttp {
            kept: Arc<MemKept>,
            answer: &'static [u8],
            time_left: Option<u64>,
        }
        #[async_trait]
        impl Http for LimitAndSwitchHttp {
            async fn post(&self, _url: &str, body: Value, _most: usize) -> Result<(u16, Option<u64>, Vec<u8>), String> {
                if body[0]["a"] == "g" {
                    self.kept.0.lock().unwrap().0 = Some("new-password".into());
                    return Ok((200, self.time_left, self.answer.to_vec()));
                }
                Ok((200, None, br#"[{"g":"https://g.example/f","s":10}]"#.to_vec()))
            }
        }
        let err = account.address_used(&LimitAndSwitchHttp { kept: Arc::clone(&kept), answer: b"[-17]", time_left: Some(3600) }, "me@example.com", &link).await.unwrap_err();
        assert_eq!(err, (mega::MegaError::Limit { seconds: 3600 }, None));
        // A stale SUCCESS (not a limit) during sign-in change becomes Again { seconds: 5 }.
        kept.0.lock().unwrap().0 = None;
        let err = account.address_used(&LimitAndSwitchHttp { kept: Arc::clone(&kept), answer: br#"[{"g":"https://g.example/f","s":10}]"#, time_left: None }, "me@example.com", &link).await.unwrap_err();
        assert_eq!(err, (mega::MegaError::Again { seconds: 5 }, None));

        // #707(b): anonymous fallback hitting a limit reports user=None so the account is not held.
        kept.0.lock().unwrap().0 = None;
        struct AnonLimitHttp;
        #[async_trait]
        impl Http for AnonLimitHttp {
            async fn post(&self, _url: &str, _body: Value, _most: usize) -> Result<(u16, Option<u64>, Vec<u8>), String> {
                Ok((200, Some(3600), b"[-17]".to_vec()))
            }
        }
        let err = account.address_used(&AnonLimitHttp, "me@example.com", &link).await.unwrap_err();
        assert_eq!(err, (mega::MegaError::Limit { seconds: 3600 }, None));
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
        reloaded.settings.write().unwrap().sites.push(crate::settings::SiteSignIn { host: "mega.nz".into(), user: "b@example.com".into(), revision: "rev-b".into() });
        let row = json!({
            "gid": "g1", "status": "error", "errorCode": "22",
            "errorMessage": "Recoverable error: Server returned error: 509",
            "completedLength": "0",
            "files": [{ "path": "D:/Out/f.bin", "uris": [{ "uri": "https://g.example/f" }] }]
        });
        assert!(reloaded.wait_again(&row, serde_json::Map::new()).await);
        assert!(reloaded.store().limited_until("file:CCCCdddd", "a@example.com", false, now()).is_some());
        assert!(reloaded.store().limited_until("file:CCCCdddd", "b@example.com", false, now()).is_none());
        assert!(reloaded.held_by_limit(&src_b, reloaded.signed_in(MEGA).as_ref()).is_none());
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[tokio::test]
    async fn large_file_gate_enforces_paid_account_and_size_from_address_and_passing_trouble_keeps_attribution() {
        use super::super::replacement::tests::{mock_rpc, test_links};
        use crate::mega::api::Http;
        use async_trait::async_trait;
        use serde_json::{Value, json};
        use std::sync::atomic::{AtomicUsize, Ordering};

        let (links, dir) = test_links(mock_rpc(|_, _| json!({ "jsonrpc": "2.0", "id": "pathweft", "result": "OK" })).await);
        {
            let mut s = links.settings.write().unwrap();
            s.mega.large_need_paid = true;
            s.sites.push(crate::settings::SiteSignIn { host: "mega.nz".into(), user: "a@example.com".into(), revision: "rev-1".into() });
        }
        let key = "0123456789abcdef0123456789abcdef0123456789a";
        let source = Source::Host { host: MEGA.into(), page: format!("https://mega.nz/file/AAAAbbbb#{key}"), key: None };

        // I6: a passing trouble text does NOT erase mega_user_of attribution (only durable refusal does).
        assert_eq!(Links::mega_user_of(links.signed_in(MEGA).as_ref()), "a@example.com");

        // #724: anonymous Direct over 5 GiB is rejected by post-gate even if pre-gate was bypassed (e.g. renewal or late size).
        let anon_big = Direct { url: "https://g.example/f".into(), size: Some(LARGE + 1), with_account: false, ..Default::default() };
        let err = links.large_file_gate_after(&source, 0, &anon_big, None, false).await.unwrap_err();
        assert!(err.retry.is_none() && err.message.contains("Over 5 GB"));

        // #724: when size was 0 and becomes > 5 GiB from the address, and account is removed or free, post-gate rejects it.
        let calls = AtomicUsize::new(0);
        struct CountHttp<'a>(&'a AtomicUsize);
        #[async_trait]
        impl Http for CountHttp<'_> {
            async fn post(&self, _url: &str, _body: Value, _most: usize) -> Result<(u16, Option<u64>, Vec<u8>), String> {
                self.0.fetch_add(1, Ordering::SeqCst);
                Ok((200, None, b"[-3]".to_vec()))
            }
        }
        let signed_big = Direct { url: "https://g.example/f".into(), size: Some(LARGE + 1), with_account: true, ..Default::default() };
        // Account removed before post-gate: rejected immediately without handing on the address.
        links.settings.write().unwrap().sites.clear();
        let err = links.large_file_gate_after_with(&source, 0, &signed_big, None, false, &CountHttp(&calls)).await.unwrap_err();
        assert!(err.retry.is_none() && err.message.contains("Over 5 GB"));
        assert_eq!(calls.load(Ordering::SeqCst), 0);

        // Switch off: no check, no extra request, anonymous big file allowed.
        links.settings.write().unwrap().mega.large_need_paid = false;
        assert!(matches!(links.large_file_gate_before_with(&source, LARGE + 1, None, &CountHttp(&calls)).await, Ok(false)));
        assert!(links.large_file_gate_after_with(&source, 0, &anon_big, None, false, &CountHttp(&calls)).await.is_ok());
        assert_eq!(calls.load(Ordering::SeqCst), 0);
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[tokio::test]
    async fn large_file_refresh_and_first_handover_never_replace_or_add_uri_without_paid_account() {
        use super::super::replacement::tests::{mock_rpc, test_links};
        use crate::links::{Handed, Job, Step};
        use serde_json::json;
        use std::sync::{Arc, Mutex};

        let methods: Arc<Mutex<Vec<String>>> = Arc::default();
        let kept_methods = Arc::clone(&methods);
        let rpc = mock_rpc(move |method, _| {
            kept_methods.lock().unwrap().push(method.to_string());
            match method {
                "aria2.getOption" | "aria2.getGlobalOption" => json!({ "jsonrpc": "2.0", "id": "pathweft", "result": {} }),
                _ => json!({ "jsonrpc": "2.0", "id": "pathweft", "result": "OK" }),
            }
        })
        .await;
        let (links, dir) = test_links(rpc);
        links.settings.write().unwrap().mega.large_need_paid = true;
        let key = "0123456789abcdef0123456789abcdef0123456789a";
        let page = format!("https://mega.nz/file/AAAAbbbb#{key}");

        // (a) Renewal (Links::refresh) over 5 GiB with account removed: no addUri/removeDownloadResult, partial Handed stays with reason.
        let mut h: Handed = serde_json::from_value(json!({
            "source": { "kind": "host", "host": "mega", "page": page },
            "size": LARGE + 1,
            "account_user": "a@example.com"
        }))
        .unwrap();
        h.key = "k".into();
        links.store().downloads.insert("g1".into(), h);
        let row = json!({
            "gid": "g1", "status": "error", "errorCode": "22",
            "errorMessage": "Recoverable error: Server returned error: 403",
            "completedLength": "1048576",
            "files": [{ "path": "D:/Out/big.bin", "uris": [{ "uri": "https://g.example/f" }] }]
        });
        links.refresh(&row).await;
        {
            let called = methods.lock().unwrap();
            assert!(!called.iter().any(|m| m == "aria2.addUri" || m == "aria2.removeDownloadResult"), "{called:?}");
        }
        {
            let st = links.store();
            let kept = &st.downloads["g1"];
            assert!(kept.note.contains("Over 5 GB"), "{}", kept.note);
            assert!(st.moving.is_empty());
        }

        // (b) First hand-over (Links::hand_over_one) over 5 GiB without paid account: no addUri, job fails with reason.
        methods.lock().unwrap().clear();
        let job: Job = serde_json::from_value(json!({
            "id": "job-big",
            "work": { "kind": "file", "source": { "kind": "host", "host": "mega", "page": page } },
            "name": "big.bin",
            "size": LARGE + 1,
            "dir": "D:\\Out"
        }))
        .unwrap();
        links.store().jobs.push(job.clone());
        let (_tx, rx) = tokio::sync::watch::channel(false);
        links.hand_over_one(job, rx).await;
        {
            let called = methods.lock().unwrap();
            assert!(!called.iter().any(|m| m == "aria2.addUri"), "{called:?}");
        }
        {
            let st = links.store();
            let j = st.jobs.iter().find(|j| j.id == "job-big").unwrap();
            assert_eq!(j.step, Step::Failed);
            assert!(j.note.contains("Over 5 GB"), "{}", j.note);
        }

        // (d) Unreadable settings.json on disk: signed_in falls back to in-memory settings (not treated as removal).
        links.settings.write().unwrap().sites.push(crate::settings::SiteSignIn { host: "mega.nz".into(), user: "a@example.com".into(), revision: "rev-1".into() });
        std::fs::write(dir.join("settings.json"), b"{corrupt json").unwrap();
        assert_eq!(links.signed_in("mega").map(|s| s.user), Some("a@example.com".into()));
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[tokio::test]
    async fn check_account_limit_holds_account_files_across_reload_and_not_other_accounts() {
        use super::super::replacement::tests::{mock_rpc, test_links};
        use crate::mega::api::Http;
        use crate::mega::signed::{Account, Kept, Saved};
        use async_trait::async_trait;
        use serde_json::{Value, json};
        use std::sync::Arc;

        struct MemKept;
        impl Kept for MemKept {
            fn password(&self) -> Option<String> { Some("pw".into()) }
            fn session(&self) -> Option<String> { None }
            fn keep(&self, _session: Option<&str>) -> Result<(), String> { Ok(()) }
            fn saved(&self) -> Saved { Saved::Present("a@example.com".into(), "rev-a".into()) }
        }
        struct LimitCheckHttp;
        #[async_trait]
        impl Http for LimitCheckHttp {
            async fn post(&self, _url: &str, _body: Value, _most: usize) -> Result<(u16, Option<u64>, Vec<u8>), String> {
                Ok((200, Some(3600), b"[-17]".to_vec()))
            }
        }

        let (links, dir) = test_links(mock_rpc(|_, _| json!({ "jsonrpc": "2.0", "id": "pathweft", "result": "OK" })).await);
        links.settings.write().unwrap().sites.push(crate::settings::SiteSignIn { host: "mega.nz".into(), user: "a@example.com".into(), revision: "rev-a".into() });

        let acc = Account::new(Box::new(MemKept));
        let signed = SignedIn { account: &acc, user: "a@example.com".into(), revision: "rev-a".into(), identity: acc.revision_for("a@example.com", "rev-a") };
        let out = links.check_account_with(&signed, None, &LimitCheckHttp).await.unwrap();
        assert_eq!(out["ok"], false);

        let key = "0123456789abcdef0123456789abcdef0123456789a";
        let src = Source::Host { host: MEGA.into(), page: format!("https://mega.nz/file/AAAAbbbb#{key}"), key: None };
        let why = links.held_by_limit(&src, links.signed_in(MEGA).as_ref()).expect("file of checked account must be held");
        assert!(why.retry.is_some_and(|s| s > 3500), "{:?} {}", why.retry, why.message);

        // Reload store from disk: account-only limit survives restart.
        let reloaded = Links::new(
            mock_rpc(|_, _| json!({ "jsonrpc": "2.0", "id": "pathweft", "result": "OK" })).await,
            Arc::new(std::sync::RwLock::new(crate::resolver::web::Clients::new(Default::default()).unwrap())),
            Arc::new(std::sync::RwLock::new(crate::settings::Settings::default())),
            Default::default(),
            &dir,
            Default::default(),
        )
        .unwrap();
        reloaded.settings.write().unwrap().sites.push(crate::settings::SiteSignIn { host: "mega.nz".into(), user: "a@example.com".into(), revision: "rev-a".into() });
        assert!(reloaded.held_by_limit(&src, reloaded.signed_in(MEGA).as_ref()).is_some());

        // Another account or removed sign-in is not held.
        reloaded.settings.write().unwrap().sites[0] = crate::settings::SiteSignIn { host: "mega.nz".into(), user: "b@example.com".into(), revision: "rev-b".into() };
        assert!(reloaded.held_by_limit(&src, reloaded.signed_in(MEGA).as_ref()).is_none());
        reloaded.settings.write().unwrap().sites.clear();
        assert!(reloaded.held_by_limit(&src, reloaded.signed_in(MEGA).as_ref()).is_none());
        let _ = std::fs::remove_dir_all(&dir);
    }

    /// #707: another sign-in is saved after Mega's answer to a Check, before the first look at that or between that and the lock.
    #[tokio::test]
    async fn a_limit_met_by_a_check_stays_with_its_account_when_another_sign_in_is_saved() {
        use super::super::replacement::tests::{mock_rpc, test_links};
        use crate::mega::api::Http;
        use crate::mega::signed::{Account, Kept, Saved};
        use async_trait::async_trait;
        use serde_json::{Value, json};
        use sha2::{Digest, Sha256};
        use std::sync::{Arc, Mutex};

        /// So many looks still find the first sign-in; None: Mega has not answered yet.
        type Left = Arc<Mutex<Option<usize>>>;
        struct Signed(Left);
        impl Kept for Signed {
            fn password(&self) -> Option<String> { Some("pw".into()) }
            /// A session of the first sign-in, made up.
            fn session(&self) -> Option<String> {
                let mark = hex::encode(Sha256::digest(b"a@example.com\0pw\0rev-a"));
                Some(format!("{mark}\nAQIDBAUGBwgJCgsMDQ4PEBESExQVFhcYGRobHB0eHyAhIiMkJSYnKCkqKw"))
            }
            fn keep(&self, _session: Option<&str>) -> Result<(), String> { panic!("nothing of the older sign-in is kept") }
            fn saved(&self) -> Saved {
                match self.0.lock().unwrap().as_mut() {
                    Some(0) => return Saved::Present("b@example.com".into(), "rev-b".into()),
                    Some(left) => *left -= 1,
                    None => {}
                }
                Saved::Present("a@example.com".into(), "rev-a".into())
            }
        }
        struct Limited(Left, usize, Mutex<Vec<String>>);
        #[async_trait]
        impl Http for Limited {
            async fn post(&self, _url: &str, body: Value, _most: usize) -> Result<(u16, Option<u64>, Vec<u8>), String> {
                self.2.lock().unwrap().push(body[0]["a"].as_str().unwrap_or("").to_string());
                *self.0.lock().unwrap() = Some(self.1);
                Ok((200, Some(3600), b"-17".to_vec()))
            }
        }

        for looks in [0, 1] {
            let (links, dir) = test_links(mock_rpc(|_, _| json!({ "jsonrpc": "2.0", "id": "pathweft", "result": "OK" })).await);
            let left = Left::default();
            let acc = Account::new(Box::new(Signed(Arc::clone(&left))));
            let signed = SignedIn { account: &acc, user: "a@example.com".into(), revision: "rev-a".into(), identity: acc.revision_for("a@example.com", "rev-a") };
            let http = Limited(left, looks, Mutex::default());
            let out = links.check_account_with(&signed, None, &http).await.unwrap();
            assert_eq!((&out["ok"], http.2.lock().unwrap().as_slice()), (&json!(false), &["uq".to_string()][..]), "the answer to the standing, no sign-in");
            assert_eq!(acc.trouble(), None, "the new sign-in has no trouble");

            let key = "0123456789abcdef0123456789abcdef0123456789a";
            let src = Source::Host { host: MEGA.into(), page: format!("https://mega.nz/file/AAAAbbbb#{key}"), key: None };
            for (user, held) in [("b@example.com", false), ("a@example.com", true)] {
                links.settings.write().unwrap().sites = vec![crate::settings::SiteSignIn { host: "mega.nz".into(), user: user.into(), revision: "rev".into() }];
                let why = links.held_by_limit(&src, links.signed_in(MEGA).as_ref());
                assert_eq!(why.is_some_and(|w| w.retry.is_some_and(|s| s > 3500)), held, "{looks} {user}");
            }
            let _ = std::fs::remove_dir_all(&dir);
        }
    }
}
