//! The user's MEGA account over the life of the service (MEGA-R1): its session is made once, kept in protected storage and renewed when MEGA
//! ends it. Whatever is wrong with the account, a file goes on without it.

use super::MegaError;
use super::account::{self, Session, SignInError, Standing};
use super::api::{self, Address, Http};
use super::link::FileLink;
use sha2::{Digest, Sha256};
use std::sync::Mutex as Shared;
use std::sync::atomic::{AtomicU64, Ordering};
use std::time::{SystemTime, UNIX_EPOCH};
use tokio::sync::Mutex;

/// Where the password comes from and the session stays: Credential Manager, or made up in checks.
pub trait Kept: Send + Sync {
    fn password(&self) -> Option<String>;
    fn session(&self) -> Option<String>;
    /// None forgets it.
    fn keep(&self, session: Option<&str>) -> Result<(), String>;
}

/// Whose session it is. The mark changes with the password, so that a changed one is tried and not hidden by an older session.
#[derive(Clone, PartialEq, Eq)]
struct Owner {
    user: String,
    mark: String,
}

impl Owner {
    fn new(user: &str, password: &str) -> Self {
        let user = user.trim().to_lowercase();
        let mark = hex::encode(Sha256::new().chain_update(&user).chain_update([0]).chain_update(password).finalize());
        Self { user, mark }
    }

    fn write(&self, session: &Session) -> String {
        format!("{}\n{}", self.mark, session.secret())
    }

    fn read(&self, text: &str) -> Option<Session> {
        let (mark, session) = text.split_once('\n')?;
        (mark == self.mark).then(|| Session::kept(session))?
    }
}

#[derive(Default)]
struct State {
    owner: Option<Owner>,
    session: Option<Session>,
    /// MEGA said no to exactly this sign-in; it is not asked again until the user changes or checks it.
    refused: bool,
}

pub struct Account {
    kept: Box<dyn Kept>,
    state: Mutex<State>,
    /// What is wrong with the account, for the page.
    trouble: Shared<Option<String>>,
    /// Whether the account is a paid one, once it was asked.
    paid: Shared<Option<bool>>,
    /// Goes up when the user changes or removes the sign-in: what was asked before that is thrown away.
    changes: AtomicU64,
}

impl Account {
    pub fn new(kept: Box<dyn Kept>) -> Self {
        Self { kept, state: Mutex::default(), trouble: Shared::default(), paid: Shared::default(), changes: AtomicU64::new(0) }
    }

    pub fn trouble(&self) -> Option<String> {
        self.trouble.lock().unwrap().clone()
    }

    fn says(&self, trouble: Option<String>) {
        *self.trouble.lock().unwrap() = trouble;
    }

    /// The session to use, signing in when there is none. One at a time: files that start together share one sign-in.
    /// `ended`: a session that MEGA no longer takes.
    async fn session(&self, http: &dyn Http, user: &str, code: Option<&str>, ended: Option<&Session>, again: bool) -> Result<Session, SignInError> {
        let mut state = self.state.lock().await;
        let before = self.changes.load(Ordering::SeqCst);
        let password = self.kept.password().filter(|p| !p.is_empty()).ok_or(SignInError::Wrong)?;
        let owner = Owner::new(user, &password);
        if state.owner.as_ref() != Some(&owner) {
            *state = State { session: self.kept.session().and_then(|text| owner.read(&text)), owner: Some(owner.clone()), refused: false };
            *self.paid.lock().unwrap() = None;
        }
        if ended.is_some() && state.session.as_ref() == ended {
            state.session = None;
        }
        if state.refused && !again {
            return Err(SignInError::Wrong);
        }
        if let Some(session) = &state.session {
            return Ok(session.clone());
        }
        match account::sign_in(http, user, &password, code).await {
            answer if self.changes.load(Ordering::SeqCst) != before || self.kept.password().as_ref() != Some(&password) => {
                *state = State::default();
                if let Ok(session) = answer {
                    let _ = account::sign_out(http, &session).await;
                }
                Err(SignInError::Changed)
            }
            Ok(session) => {
                state.refused = false;
                state.session = Some(session.clone());
                if let Err(e) = self.kept.keep(Some(&owner.write(&session))) {
                    tracing::warn!("Mega: the session could not be kept: {e}");
                }
                self.says(None);
                Ok(session)
            }
            Err(e) => {
                state.refused = !matches!(e, SignInError::Mega(_));
                self.says(Some(e.to_string()));
                Err(e)
            }
        }
    }

    /// The address of a file, with the account's traffic where it has any, and whether the account was used. `user`: the account in the settings.
    pub async fn address(&self, http: &dyn Http, user: &str, link: &FileLink) -> Result<(Address, bool), MegaError> {
        let mut ended = None;
        // A session that has ended is renewed once.
        for _ in 0..2 {
            let Ok(session) = self.session(http, user, None, ended.as_ref(), false).await else { break };
            match api::address(http, link, Some(&session)).await {
                Err(MegaError::SignedOut) => ended = Some(session),
                // Also what MEGA says of a blocked account.
                Err(MegaError::Gone) => break,
                answer => return answer.map(|a| (a, true)),
            }
        }
        api::address(http, link, None).await.map(|a| (a, false))
    }

    /// Whether files are asked for with a paid account. Asked once for a sign-in; one that does not work is none.
    pub async fn paid(&self, http: &dyn Http, user: &str) -> Result<bool, MegaError> {
        let mut ended = None;
        loop {
            let session = match self.session(http, user, None, ended.as_ref(), false).await {
                Ok(session) => session,
                Err(SignInError::Mega(e)) => return Err(e),
                Err(_) => return Ok(false),
            };
            if let Some(paid) = *self.paid.lock().unwrap() {
                return Ok(paid);
            }
            let before = self.changes.load(Ordering::SeqCst);
            let now = SystemTime::now().duration_since(UNIX_EPOCH).map_or(0, |d| d.as_secs());
            match account::standing(http, &session, now).await {
                Ok(s) => {
                    let paid = s.paid && !s.expired;
                    if self.changes.load(Ordering::SeqCst) == before {
                        *self.paid.lock().unwrap() = Some(paid);
                    }
                    return Ok(paid);
                }
                Err(SignInError::Mega(MegaError::SignedOut)) if ended.is_none() => ended = Some(session),
                Err(SignInError::Mega(e)) => return Err(e),
                Err(_) => return Ok(false),
            }
        }
    }

    /// The user asks what the account has, or types its code.
    pub async fn check(&self, http: &dyn Http, user: &str, code: Option<&str>) -> Result<Standing, SignInError> {
        let before = self.changes.load(Ordering::SeqCst);
        let mut ended = None;
        loop {
            let session = self.session(http, user, code, ended.as_ref(), true).await?;
            let now = SystemTime::now().duration_since(UNIX_EPOCH).map_or(0, |d| d.as_secs());
            match account::standing(http, &session, now).await {
                Err(SignInError::Mega(MegaError::SignedOut)) if ended.is_none() => ended = Some(session),
                answer => {
                    let mut state = self.state.lock().await;
                    if self.changes.load(Ordering::SeqCst) != before {
                        return Err(SignInError::Changed);
                    }
                    let gives_all = answer.as_ref().is_ok_and(Standing::gives_all);
                    // Files go on without an account that cannot serve them.
                    state.refused = gives_all;
                    *self.paid.lock().unwrap() = answer.as_ref().ok().map(|s| s.paid && !s.expired);
                    self.says(if gives_all { Some(SignInError::GivesAll.to_string()) } else { answer.as_ref().err().map(ToString::to_string) });
                    return answer;
                }
            }
        }
    }

    /// The user has removed the sign-in: MEGA ends the session, and nothing of it stays here, also when MEGA cannot be reached.
    pub async fn forget(&self, http: &dyn Http) -> Result<(), String> {
        self.changes.fetch_add(1, Ordering::SeqCst);
        let mut state = self.state.lock().await;
        let kept = self.kept.session().and_then(|text| Session::kept(text.split_once('\n')?.1));
        let session = state.session.take().or(kept);
        *state = State::default();
        *self.paid.lock().unwrap() = None;
        self.says(None);
        self.kept.keep(None)?;
        match session {
            Some(session) => account::sign_out(http, &session).await.map_err(|e| format!("Mega could not be told to end the session: {e}")),
            None => Ok(()),
        }
    }
}
