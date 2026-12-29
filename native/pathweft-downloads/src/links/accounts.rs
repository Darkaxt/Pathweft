//! Accounts at sites with a sign-in of their own (MEGA-R1): Mega's. The other site sign-ins are in modules/site_auth.rs.

use super::Links;
use crate::mega::account::{SignInError, Standing};
use crate::mega::signed::{Account, Kept};
use crate::resolver::hosts::mega::Api;
use crate::resolver::web::RealWeb;
use crate::settings::Settings;
use crate::testing::OVERRIDES;
use serde_json::{Value, json};
use std::path::{Path, PathBuf};
use std::sync::{Arc, RwLock};

const MEGA: &str = "mega.nz";

/// Reads the saved Mega `(user, revision)` from settings.json on disk when present, else from in-memory settings (I1, I2).
fn saved_mega(dir: &Path, settings: &RwLock<Settings>) -> Option<(String, String)> {
    let path = dir.join("settings.json");
    let sites = if path.exists() {
        Settings::load(&path).ok().map(|(s, _)| s.sites).unwrap_or_default()
    } else {
        settings.read().map(|s| s.sites.clone()).unwrap_or_default()
    };
    sites.into_iter().find(|s| s.host.trim().eq_ignore_ascii_case(MEGA)).map(|s| (s.user, s.revision))
}

/// Credential Manager + settings.json: the password, saved identity and session.
struct Secrets {
    dir: PathBuf,
    settings: Arc<RwLock<Settings>>,
}

fn session_target() -> Option<String> {
    OVERRIDES.site_credential(&format!("{MEGA}/session"))
}

impl Kept for Secrets {
    fn password(&self) -> Option<String> {
        crate::win::read_credential(&OVERRIDES.site_credential(MEGA)?)
    }
    fn session(&self) -> Option<String> {
        crate::win::read_credential(&session_target()?)
    }
    fn keep(&self, session: Option<&str>) -> Result<(), String> {
        crate::win::write_credential(&session_target().ok_or("no place for it")?, "Mega", session)
    }
    fn saved(&self) -> Option<Option<(String, String)>> {
        Some(saved_mega(&self.dir, &self.settings))
    }
}

pub(super) struct Accounts {
    mega: Account,
    dir: PathBuf,
    settings: Arc<RwLock<Settings>>,
}

impl Accounts {
    pub(super) fn new(dir: &Path, settings: Arc<RwLock<Settings>>) -> Self {
        let kept = Secrets { dir: dir.to_path_buf(), settings: Arc::clone(&settings) };
        Self { mega: Account::new(Box::new(kept)), dir: dir.to_path_buf(), settings }
    }
}

/// The account a file's address is asked for with.
pub struct SignedIn<'a> {
    pub account: &'a Account,
    pub user: String,
    pub revision: String,
}

impl Links {
    /// None: the host has no sign-in of its own, or the user has none there.
    pub(super) fn signed_in(&self, host: &str) -> Option<SignedIn<'_>> {
        (host == "mega").then_some(())?;
        let (user, revision) = saved_mega(&self.accounts.dir, &self.accounts.settings)?;
        Some(SignedIn { account: &self.accounts.mega, user, revision })
    }

    /// The sign-ins as they are saved now. A changed settings file is taken every 2 s only, and a check right after Save, or a file added
    /// then, must not ask with the former user or with none.
    fn read_sign_ins(&self) {
        if let Ok((saved, _)) = Settings::load(&self.dir.join("settings.json"))
            && let Ok(mut now) = self.settings.write()
        {
            now.sites = saved.sites;
        }
    }

    /// Never through Byparr, which would see the session.
    pub(super) fn account_web(&self) -> RealWeb {
        RealWeb::new(self.clients(), None).public()
    }

    /// What is wrong with an account that files go on without, by site.
    pub fn account_troubles(&self) -> Value {
        match self.signed_in("mega").and_then(|s| s.account.trouble()) {
            Some(trouble) => json!({ MEGA: trouble }),
            None => json!({}),
        }
    }

    /// `code`: of the second factor. Only this asks for one; a download never does.
    pub async fn check_account(&self, site: &str, code: Option<&str>) -> Result<Value, String> {
        (site == MEGA).then_some(()).ok_or("This site has no account that can be checked")?;
        self.read_sign_ins();
        let signed = self.signed_in("mega").ok_or("There is no sign-in for Mega")?;
        let answer = signed.account.check(&Api(&self.account_web()), &signed.user, code).await;
        Ok(told(answer, &signed.revision))
    }

    pub async fn forget_account(&self, site: &str) -> Result<(), String> {
        (site == MEGA).then_some(()).ok_or("This site has no account that can be checked")?;
        self.read_sign_ins();
        self.accounts.mega.forget(&Api(&self.account_web())).await
    }
}

fn told(answer: Result<Standing, SignInError>, revision: &str) -> Value {
    let gives_all = answer.as_ref().is_ok_and(Standing::gives_all);
    match answer {
        Ok(s) => json!({
            "ok": true, "revision": revision, "message": gives_all.then(|| SignInError::GivesAll.to_string()), "kind": s.kind, "paid": s.paid, "until": s.until, "expired": s.expired, "cycle": s.cycle,
            "traffic": s.traffic.map(|t| json!({ "most": t.most, "left": t.left(), "used": t.used, "reserved": t.reserved, "usable": if gives_all { Some(0) } else { t.usable() } })),
            "shared": s.shared.map(|(percent, reserved)| json!({ "percent": percent, "reserved": reserved })),
        }),
        Err(e) => json!({ "ok": false, "revision": revision, "code": matches!(e, SignInError::Code { .. }), "message": e.to_string() }),
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::mega::account::Traffic;

    #[test]
    fn the_answer_says_what_the_page_shows() {
        let standing = Standing { kind: "Pro I".into(), paid: true, until: Some(5), traffic: Some(Traffic { most: 10, used: Some(4), reserved: Some(1) }), shared: Some((25.0, Some(1))), ..Default::default() };
        let v = told(Ok(standing), "rev1");
        assert_eq!(v["traffic"], json!({ "most": 10, "left": 6, "used": 4, "reserved": 1, "usable": 5 }));
        assert_eq!((&v["ok"], &v["revision"], &v["kind"], &v["until"]), (&json!(true), &json!("rev1"), &json!("Pro I"), &json!(5)));
        // Missing figures stay null, never 0.
        let partial = Standing { kind: "Pro I".into(), paid: true, traffic: Some(Traffic { most: 10, used: None, reserved: None }), shared: Some((25.0, None)), ..Default::default() };
        let pv = told(Ok(partial), "");
        assert_eq!(pv["traffic"], json!({ "most": 10, "left": null, "used": null, "reserved": null, "usable": null }));
        assert_eq!(pv["shared"], json!({ "percent": 25.0, "reserved": null }));
        assert_eq!(pv["revision"], json!(""));
        assert_eq!(told(Err(SignInError::Code { refused: false }), "rev2")["code"], true);
        assert_eq!(told(Err(SignInError::Code { refused: false }), "rev2")["revision"], json!("rev2"));
        assert_eq!(told(Err(SignInError::Wrong), "")["code"], false);
    }
}
