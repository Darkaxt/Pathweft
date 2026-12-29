//! Accounts at sites with a sign-in of their own (MEGA-R1): Mega's. The other site sign-ins are in modules/site_auth.rs.

use super::Links;
use crate::mega::account::{SignInError, Standing};
use crate::mega::signed::{Account, Kept, Revision, Saved};
use crate::resolver::hosts::mega::Api;
use crate::resolver::web::RealWeb;
use crate::settings::{Settings, SiteSignIn};
use crate::testing::OVERRIDES;
use serde::Deserialize;
use serde_json::{Value, json};
use std::path::{Path, PathBuf};
use std::sync::{Arc, RwLock};

const MEGA: &str = "mega.nz";

#[derive(Deserialize)]
struct SavedSites {
    #[serde(default)]
    sites: Vec<SiteSignIn>,
}

/// Reads only the saved `sites` array from settings.json without normalizing or validating unrelated engine options (#725).
fn load_sites(path: &Path) -> Result<Vec<SiteSignIn>, ()> {
    let raw = match std::fs::read_to_string(path) {
        Ok(raw) => raw,
        Err(e) if e.kind() == std::io::ErrorKind::NotFound => return Ok(Vec::new()),
        Err(_) => return Err(()),
    };
    serde_json::from_str::<SavedSites>(&raw).map(|s| s.sites).map_err(|_| ())
}

/// Reads the saved Mega `(user, revision)` from settings.json on disk when present.
/// An unreadable or damaged settings.json is `Saved::Unreadable`, never a removal (I1, I2).
fn read_saved_mega(dir: &Path, settings: &RwLock<Settings>) -> Saved {
    let path = dir.join("settings.json");
    if path.exists() {
        return match load_sites(&path) {
            Ok(sites) => match sites.into_iter().find(|s| s.host.trim().eq_ignore_ascii_case(MEGA)) {
                Some(entry) => Saved::Present(entry.user, entry.revision),
                None => Saved::Absent,
            },
            Err(()) => Saved::Unreadable,
        };
    }
    match settings.read().ok().and_then(|s| s.sites.iter().find(|e| e.host.trim().eq_ignore_ascii_case(MEGA)).cloned()) {
        Some(entry) => Saved::Present(entry.user, entry.revision),
        None => Saved::Absent,
    }
}

/// For starting a request: falls back to in-memory settings when settings.json is momentarily unreadable.
fn saved_mega_or_memory(dir: &Path, settings: &RwLock<Settings>) -> Option<(String, String)> {
    match read_saved_mega(dir, settings) {
        Saved::Present(u, r) => Some((u, r)),
        Saved::Absent => None,
        Saved::Unreadable | Saved::Untracked => settings
            .read()
            .ok()
            .and_then(|s| s.sites.iter().find(|e| e.host.trim().eq_ignore_ascii_case(MEGA)).map(|e| (e.user.clone(), e.revision.clone()))),
    }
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
    fn saved(&self) -> Saved {
        read_saved_mega(&self.dir, &self.settings)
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

/// The account a file's address is asked for with, carrying the single identity snapshot for the whole request.
pub struct SignedIn<'a> {
    pub account: &'a Account,
    pub user: String,
    pub revision: String,
    pub identity: Revision,
}

impl Links {
    /// None: the host has no sign-in of its own, or the user has none there.
    pub(super) fn signed_in(&self, host: &str) -> Option<SignedIn<'_>> {
        (host == "mega").then_some(())?;
        let (user, revision) = saved_mega_or_memory(&self.accounts.dir, &self.accounts.settings)?;
        let identity = self.accounts.mega.revision_for(&user, &revision);
        Some(SignedIn { account: &self.accounts.mega, user, revision, identity })
    }

    /// The sign-ins as they are saved now. A changed settings file is taken every 2 s only, and a check right after Save, or a file added
    /// then, must not ask with the former user or with none.
    fn read_sign_ins(&self) {
        if let Ok(sites) = load_sites(&self.dir.join("settings.json"))
            && let Ok(mut now) = self.settings.write()
        {
            now.sites = sites;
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
        self.check_account_with(&signed, code, &Api(&self.account_web())).await
    }

    pub(super) async fn check_account_with(&self, signed: &SignedIn<'_>, code: Option<&str>, http: &dyn crate::mega::api::Http) -> Result<Value, String> {
        let answer = signed.account.check_for(http, &signed.identity, &signed.user, code).await;
        if let Err(SignInError::Mega(crate::mega::MegaError::Limit { seconds })) = &answer {
            self.account_limit_met(&signed.user, *seconds);
        }
        Ok(told(answer, &signed.revision))
    }

    #[cfg(test)]
    pub(super) fn set_mega_kept(&mut self, kept: Box<dyn Kept>) {
        self.accounts.mega = Account::new(kept);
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

    #[test]
    fn read_saved_mega_reads_only_sites_and_treats_corrupt_as_unreadable() {
        let dir = std::env::temp_dir().join(format!("pw-sites-{}", std::process::id()));
        let _ = std::fs::remove_dir_all(&dir);
        std::fs::create_dir_all(&dir).unwrap();
        let path = dir.join("settings.json");
        let mem = RwLock::new(Settings {
            sites: vec![SiteSignIn { host: MEGA.into(), user: "mem@example.com".into(), revision: "r0".into() }],
            ..Default::default()
        });
        // Unrelated invalid engine field does not break sign-in identity reads (#725), while Settings::load still rejects it.
        std::fs::write(&path, r#"{"engine":"not-an-object","sites":[{"host":"mega.nz","user":"disk@example.com","revision":"r1"}]}"#).unwrap();
        assert_eq!(read_saved_mega(&dir, &mem), Saved::Present("disk@example.com".into(), "r1".into()));
        assert!(Settings::load(&path).is_err());
        // Corrupt settings.json is Unreadable, never Absent, and falls back to memory.
        std::fs::write(&path, b"{corrupt").unwrap();
        assert_eq!(read_saved_mega(&dir, &mem), Saved::Unreadable);
        assert_eq!(saved_mega_or_memory(&dir, &mem), Some(("mem@example.com".into(), "r0".into())));
        let _ = std::fs::remove_dir_all(&dir);
    }
}
