//! The user's MEGA account over the life of the service (MEGA-R1): its session is made once, kept in protected storage and renewed when MEGA
//! ends it. Whatever is wrong with the account, a file goes on without it.

use super::MegaError;
use super::account::{self, Session, SignInError, Standing};
use super::api::{self, Address, Http};
use super::link::FileLink;
use sha2::{Digest, Sha256};
use std::sync::Mutex as Shared;
use std::time::{Duration, Instant, SystemTime, UNIX_EPOCH};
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
    limited: Shared<Option<Instant>>,
}

impl Account {
    pub fn new(kept: Box<dyn Kept>) -> Self {
        Self { kept, state: Mutex::default(), trouble: Shared::default(), limited: Shared::default() }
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
        let password = self.kept.password().filter(|p| !p.is_empty()).ok_or(SignInError::Wrong)?;
        let owner = Owner::new(user, &password);
        if state.owner.as_ref() != Some(&owner) {
            *state = State { session: self.kept.session().and_then(|text| owner.read(&text)), owner: Some(owner.clone()), refused: false };
            *self.limited.lock().unwrap() = None;
        }
        if ended.is_some() && state.session.as_ref() == ended {
            state.session = None;
        }
        if let Some(session) = &state.session {
            return Ok(session.clone());
        }
        if state.refused && !again {
            return Err(SignInError::Wrong);
        }
        match account::sign_in(http, user, &password, code).await {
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

    /// The address of a file, with the account's traffic where it has any. `user`: the account in the settings.
    pub async fn address(&self, http: &dyn Http, user: &str, link: &FileLink) -> Result<Address, MegaError> {
        let limited = self.limited.lock().unwrap().is_some_and(|until| until > Instant::now());
        if limited {
            return self.without(http, link).await;
        }
        let mut ended = None;
        // A session that has ended is renewed once.
        for _ in 0..2 {
            let Ok(session) = self.session(http, user, None, ended.as_ref(), false).await else { break };
            match api::address(http, link, Some(&session)).await {
                Err(MegaError::SignedOut) => ended = Some(session),
                Err(MegaError::Limit { seconds }) => {
                    *self.limited.lock().unwrap() = Some(Instant::now() + Duration::from_secs(seconds));
                    return self.without(http, link).await;
                }
                // Also what MEGA says of a blocked account.
                Err(MegaError::Gone) => break,
                answer => return answer,
            }
        }
        api::address(http, link, None).await
    }

    /// While the account is at its limit. When this PC is at its own, too, the file waits for the earlier end.
    async fn without(&self, http: &dyn Http, link: &FileLink) -> Result<Address, MegaError> {
        let answer = api::address(http, link, None).await;
        let left = self.limited.lock().unwrap().map(|until| until.saturating_duration_since(Instant::now()).as_secs().max(1));
        match (answer, left) {
            (Err(MegaError::Limit { seconds }), Some(left)) => Err(MegaError::Limit { seconds: seconds.min(left) }),
            (answer, _) => answer,
        }
    }

    /// The user asks what the account has, or types its code.
    pub async fn check(&self, http: &dyn Http, user: &str, code: Option<&str>) -> Result<Standing, SignInError> {
        let mut ended = None;
        loop {
            let session = self.session(http, user, code, ended.as_ref(), true).await?;
            let now = SystemTime::now().duration_since(UNIX_EPOCH).map_or(0, |d| d.as_secs());
            match account::standing(http, &session, now).await {
                Err(SignInError::Mega(MegaError::SignedOut)) if ended.is_none() => ended = Some(session),
                answer => {
                    self.says(answer.as_ref().err().map(ToString::to_string));
                    if answer.is_ok() {
                        // The plan may have changed since the limit was met.
                        *self.limited.lock().unwrap() = None;
                    }
                    return answer;
                }
            }
        }
    }

    /// The user has removed the sign-in: MEGA ends the session, and nothing of it stays here, also when MEGA cannot be reached.
    pub async fn forget(&self, http: &dyn Http) -> Result<(), String> {
        let mut state = self.state.lock().await;
        let kept = self.kept.session().and_then(|text| Session::kept(text.split_once('\n')?.1));
        let session = state.session.take().or(kept);
        *state = State::default();
        *self.limited.lock().unwrap() = None;
        self.says(None);
        self.kept.keep(None)?;
        match session {
            Some(session) => account::sign_out(http, &session).await.map_err(|e| format!("Mega could not be told to end the session: {e}")),
            None => Ok(()),
        }
    }
}
