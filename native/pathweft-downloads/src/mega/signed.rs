//! The user's MEGA account over the life of the service (MEGA-R1): its session is made once, kept in protected storage and renewed when MEGA
//! ends it. Whatever is wrong with the account, a file goes on without it.

use super::MegaError;
use super::account::{self, Session, SignInError, Standing};
use super::api::{self, Address, Http};
use super::link::FileLink;
use sha2::{Digest, Sha256};
use std::sync::Mutex as Shared;
use std::time::{SystemTime, UNIX_EPOCH};
use tokio::sync::Mutex;

/// Result of reading the saved Mega sign-in from settings.json (I1, I2).
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum Saved {
    /// A saved sign-in `(user, revision)`.
    Present(String, String),
    /// Confirmed absent in settings.json (removed).
    Absent,
    /// settings.json exists but could not be read or parsed; not a removal.
    Unreadable,
    /// Mock does not track settings.json; fall back to caller's user and empty revision.
    Untracked,
}

/// Where the password comes from, the saved sign-in lives, and the session stays: Credential Manager + settings.json, or made up in checks.
pub trait Kept: Send + Sync {
    fn password(&self) -> Option<String>;
    fn session(&self) -> Option<String>;
    /// None forgets it.
    fn keep(&self, session: Option<&str>) -> Result<(), String>;
    /// The saved `(user, revision)` in settings.json.
    fn saved(&self) -> Saved {
        Saved::Untracked
    }
}

/// Durable refusal stored on line 3 of the kept record (I3, I6).
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum RefusalKind {
    Blocked,
    Shared,
    Wrong,
    Code,
}

impl RefusalKind {
    fn as_str(self) -> &'static str {
        match self {
            Self::Blocked => "blocked",
            Self::Shared => "shared",
            Self::Wrong => "wrong",
            Self::Code => "code",
        }
    }

    fn parse(s: &str) -> Option<Self> {
        match s.trim() {
            "blocked" => Some(Self::Blocked),
            "shared" => Some(Self::Shared),
            "wrong" => Some(Self::Wrong),
            "code" => Some(Self::Code),
            _ => None,
        }
    }

    fn from_error(e: &SignInError) -> Option<Self> {
        match e {
            SignInError::Blocked => Some(Self::Blocked),
            SignInError::GivesAll => Some(Self::Shared),
            SignInError::Wrong => Some(Self::Wrong),
            SignInError::Code { .. } => Some(Self::Code),
            SignInError::Changed | SignInError::Mega(_) => None,
        }
    }

    pub fn trouble(self) -> String {
        match self {
            Self::Blocked => SignInError::Blocked.to_string(),
            Self::Shared => SignInError::GivesAll.to_string(),
            Self::Wrong => SignInError::Wrong.to_string(),
            Self::Code => SignInError::Code { refused: false }.to_string(),
        }
    }
}

/// Whose session it is (I2). With an empty revision the mark is identical to the legacy 2-part hash.
#[derive(Clone, PartialEq, Eq)]
struct Owner {
    user: String,
    mark: String,
}

impl Owner {
    fn new(user: &str, password: &str, revision: &str) -> Self {
        let user = user.trim().to_lowercase();
        let mut h = Sha256::new();
        h.update(&user);
        h.update([0]);
        h.update(password);
        if !revision.is_empty() {
            h.update([0]);
            h.update(revision);
        }
        let mark = hex::encode(h.finalize());
        Self { user, mark }
    }

    fn write(&self, session: Option<&Session>, refusal: Option<RefusalKind>) -> String {
        let secret = session.map_or("", Session::secret);
        match refusal {
            Some(r) => format!("{}\n{}\n{}", self.mark, secret, r.as_str()),
            None => format!("{}\n{}", self.mark, secret),
        }
    }
}

/// Parses a 2-line or 3-line Credential Manager record (I3).
fn parse_record(text: &str) -> Option<(&str, Option<Session>, Option<RefusalKind>)> {
    let mut lines = text.lines();
    let mark = lines.next()?.trim();
    if mark.is_empty() {
        return None;
    }
    let session = lines.next().and_then(|s| (!s.trim().is_empty()).then(|| Session::kept(s)).flatten());
    let refusal = lines.next().and_then(RefusalKind::parse);
    Some((mark, session, refusal))
}

#[derive(Default)]
struct State {
    owner: Option<Owner>,
    session: Option<Session>,
    /// MEGA refused this exact sign-in; persisted in Credential Manager and cleared only on explicit Check or changed identity (I3, I6).
    refusal: Option<RefusalKind>,
}

/// Saved identity of the sign-in (I2).
#[derive(Clone, PartialEq, Eq)]
pub struct Revision {
    owner: Option<Owner>,
}

#[derive(Clone, Copy)]
struct PaidCache {
    paid: bool,
    until: Option<u64>,
}

impl PaidCache {
    fn valid_at(self, now: u64) -> bool {
        !self.paid || self.until.is_none_or(|u| u > now)
    }
}

pub struct Account {
    kept: Box<dyn Kept>,
    state: Mutex<State>,
    /// What is wrong with the account, bound to its owner, for the page.
    trouble: Shared<Option<(Owner, String)>>,
    /// Whether the account is a paid one, once it was asked, with its known end date.
    paid: Shared<Option<(Owner, PaidCache)>>,
}

impl Account {
    pub fn new(kept: Box<dyn Kept>) -> Self {
        Self { kept, state: Mutex::default(), trouble: Shared::default(), paid: Shared::default() }
    }

    fn current_owner(&self, fallback_user: &str) -> Result<Option<Owner>, ()> {
        let (user, revision) = match self.kept.saved() {
            Saved::Present(u, r) => (u, r),
            Saved::Absent => return Ok(None),
            Saved::Unreadable => return Err(()),
            Saved::Untracked => (fallback_user.to_string(), String::new()),
        };
        let password = match self.kept.password().filter(|p| !p.is_empty()) {
            Some(p) => p,
            None => return Ok(None),
        };
        Ok(Some(Owner::new(&user, &password, &revision)))
    }

    /// Snapshot of a specific `(user, revision)` paired with the current password (one identity per request).
    pub fn revision_for(&self, user: &str, revision: &str) -> Revision {
        let owner = self.kept.password().filter(|p| !p.is_empty()).map(|p| Owner::new(user, &p, revision));
        Revision { owner }
    }

    /// Snapshot of the saved sign-in identity for `user` (I2).
    pub fn revision(&self, user: &str) -> Revision {
        Revision { owner: self.current_owner(user).ok().flatten() }
    }

    /// True if the saved sign-in identity has not changed since `before` (I2).
    /// An unreadable settings.json is not a removal or change.
    pub fn unchanged(&self, before: &Revision, user: &str) -> bool {
        match self.current_owner(user) {
            Ok(now) => now == before.owner,
            Err(()) => before.owner.is_some(),
        }
    }

    /// Whether the saved sign-in has a durable refusal (I3, I6). Never looks at passing trouble text.
    pub fn is_refused(&self, user: &str) -> bool {
        let Ok(Some(owner)) = self.current_owner(user) else { return false };
        self.is_refused_owner(&owner)
    }

    /// Whether the snapshotted sign-in identity has a durable refusal (I3, I6), without re-reading settings.json (#725).
    pub fn is_refused_for(&self, before: &Revision) -> bool {
        before.owner.as_ref().is_some_and(|owner| self.is_refused_owner(owner))
    }

    fn is_refused_owner(&self, owner: &Owner) -> bool {
        if let Ok(st) = self.state.try_lock()
            && st.owner.as_ref() == Some(owner)
        {
            return st.refusal.is_some();
        }
        self.kept.session().and_then(|t| parse_record(&t).filter(|(m, _, _)| *m == owner.mark).and_then(|(_, _, r)| r)).is_some()
    }

    pub fn trouble(&self) -> Option<String> {
        let current = match self.kept.saved() {
            Saved::Present(u, r) => self.kept.password().filter(|p| !p.is_empty()).map(|p| Owner::new(&u, &p, &r)),
            Saved::Absent => return None,
            Saved::Unreadable | Saved::Untracked => None,
        };
        if let Some(ref owner) = current {
            if let Some((o, msg)) = self.trouble.lock().unwrap().as_ref()
                && o == owner
            {
                return Some(msg.clone());
            }
            return self.kept.session().and_then(|t| parse_record(&t).filter(|(m, _, _)| *m == owner.mark).and_then(|(_, _, r)| r.map(RefusalKind::trouble)));
        }
        if let Some((_, msg)) = self.trouble.lock().unwrap().as_ref() {
            return Some(msg.clone());
        }
        self.kept.session().and_then(|t| parse_record(&t).and_then(|(_, _, r)| r.map(RefusalKind::trouble)))
    }

    fn says(&self, owner: &Owner, trouble: Option<String>) {
        *self.trouble.lock().unwrap() = trouble.map(|t| (owner.clone(), t));
    }

    fn keep_record(&self, owner: &Owner, session: Option<&Session>, refusal: Option<RefusalKind>) {
        if session.is_none() && refusal.is_none() {
            return;
        }
        if let Err(e) = self.kept.keep(Some(&owner.write(session, refusal))) {
            tracing::warn!("Mega: the session could not be kept: {e}");
        }
    }

    /// Loads state for `owner` from the kept record, returning any stale session from another owner that must be ended at Mega (I5).
    fn load_for(&self, state: &mut State, owner: &Owner) -> Option<Session> {
        if state.owner.as_ref() == Some(owner) {
            return None;
        }
        let mut stale = state.session.take();
        let (session, refusal) = match self.kept.session() {
            Some(text) => match parse_record(&text) {
                Some((mark, sess, ref_kind)) if mark == owner.mark => (sess, ref_kind),
                Some((_, sess, _)) => {
                    if stale.is_none() {
                        stale = sess;
                    }
                    (None, None)
                }
                None => (None, None),
            },
            None => (None, None),
        };
        *state = State { owner: Some(owner.clone()), session, refusal };
        *self.paid.lock().unwrap() = refusal.map(|_| (owner.clone(), PaidCache { paid: false, until: None }));
        self.says(owner, refusal.map(RefusalKind::trouble));
        stale
    }

    /// One eligibility and trouble rule for both Check and the paid look-up.
    /// A passing error leaves `refusal` and the cached paid state as they were, and sets trouble only on Check.
    fn apply_standing(&self, state: &mut State, owner: &Owner, answer: &Result<Standing, SignInError>, now: u64, from_check: bool) -> bool {
        match answer {
            Ok(s) => {
                let refusal = s.gives_all().then_some(RefusalKind::Shared);
                state.refusal = refusal;
                let paid = s.usable_paid(now);
                *self.paid.lock().unwrap() = Some((owner.clone(), PaidCache { paid, until: s.until }));
                self.says(owner, refusal.map(RefusalKind::trouble));
                self.keep_record(owner, state.session.as_ref(), refusal);
                paid
            }
            Err(SignInError::Mega(e)) => {
                if from_check {
                    self.says(owner, Some(e.to_string()));
                }
                false
            }
            Err(e) => {
                let refusal = RefusalKind::from_error(e);
                state.refusal = refusal;
                *self.paid.lock().unwrap() = Some((owner.clone(), PaidCache { paid: false, until: None }));
                self.says(owner, Some(e.to_string()));
                self.keep_record(owner, state.session.as_ref(), refusal);
                false
            }
        }
    }

    /// The session to use, signing in when there is none. One at a time: files that start together share one sign-in.
    /// `expected`: the identity snapshotted at the start of the request; returns `Changed` immediately if the saved sign-in no longer matches.
    async fn session(&self, http: &dyn Http, expected: &Revision, user: &str, code: Option<&str>, ended: Option<&Session>, again: bool) -> Result<Session, SignInError> {
        let mut state = self.state.lock().await;
        let Some(owner) = expected.owner.clone() else {
            return Err(if self.unchanged(expected, user) { SignInError::Wrong } else { SignInError::Changed });
        };
        if !self.unchanged(expected, user) {
            return Err(SignInError::Changed);
        }
        let stale = self.load_for(&mut state, &owner);
        if ended.is_some() && state.session.as_ref() == ended {
            state.session = None;
        }
        if state.refusal.is_some() && !again {
            return Err(SignInError::Wrong);
        }
        if let Some(session) = &state.session {
            return Ok(session.clone());
        }
        if let Some(old) = stale {
            let _ = account::sign_out(http, &old).await;
        }
        let password = self.kept.password().filter(|p| !p.is_empty()).ok_or(SignInError::Changed)?;
        if !self.unchanged(expected, user) {
            return Err(SignInError::Changed);
        }
        let answer = account::sign_in(http, &owner.user, &password, code).await;
        // A transfer limit met during sign-in is never turned into a 5 s retry (S2).
        if let Err(SignInError::Mega(MegaError::Limit { seconds })) = answer {
            if !self.unchanged(expected, user) {
                *state = State::default();
            }
            return Err(SignInError::Mega(MegaError::Limit { seconds }));
        }
        if !self.unchanged(expected, user) {
            *state = State::default();
            if let Ok(session) = answer {
                let _ = account::sign_out(http, &session).await;
            }
            return Err(SignInError::Changed);
        }
        match answer {
            Ok(session) => {
                state.refusal = None;
                state.session = Some(session.clone());
                self.keep_record(&owner, Some(&session), None);
                self.says(&owner, None);
                Ok(session)
            }
            Err(e) => {
                let refusal = RefusalKind::from_error(&e);
                state.refusal = refusal;
                if refusal.is_some() {
                    self.keep_record(&owner, None, refusal);
                }
                self.says(&owner, Some(e.to_string()));
                Err(e)
            }
        }
    }

    /// The address of a file, with the account's traffic where it has any, and whether the account was used. `user`: the account in the settings.
    pub async fn address(&self, http: &dyn Http, user: &str, link: &FileLink) -> Result<(Address, bool), MegaError> {
        self.address_used(http, user, link).await.map(|(a, u)| (a, u.is_some())).map_err(|(e, _)| e)
    }

    /// Same as `address`, returning the actual user whose session made the request (or `None` for anonymous) on both success and error (S2, S3).
    pub async fn address_used(&self, http: &dyn Http, user: &str, link: &FileLink) -> Result<(Address, Option<String>), (MegaError, Option<String>)> {
        let before = self.revision(user);
        self.address_for(http, &before, user, link).await
    }

    /// Same as `address_used`, bound to a `before` identity snapshotted once by the caller (one identity per request).
    pub async fn address_for(&self, http: &dyn Http, before: &Revision, user: &str, link: &FileLink) -> Result<(Address, Option<String>), (MegaError, Option<String>)> {
        let owner_user = before.owner.as_ref().map(|o| o.user.clone()).unwrap_or_else(|| user.trim().to_lowercase());
        let mut ended = None;
        // A session that has ended is renewed once.
        for _ in 0..2 {
            let session = match self.session(http, before, user, None, ended.as_ref(), false).await {
                Ok(session) => session,
                // Limit during sign-in must be booked on that account and must not fall back to anonymous (S2).
                Err(SignInError::Mega(MegaError::Limit { seconds })) => return Err((MegaError::Limit { seconds }, Some(owner_user))),
                Err(SignInError::Changed) => return Err((MegaError::Again { seconds: 5 }, None)),
                Err(_) => {
                    if !self.unchanged(before, user) {
                        return Err((MegaError::Again { seconds: 5 }, None));
                    }
                    break;
                }
            };
            let answer = api::address(http, link, Some(&session)).await;
            // Book a limit BEFORE discarding on sign-in change (S2).
            if let Err(MegaError::Limit { seconds }) = answer {
                return Err((MegaError::Limit { seconds }, Some(owner_user)));
            }
            // Check unchanged BEFORE renewing a late SignedOut (S3).
            if !self.unchanged(before, user) {
                return Err((MegaError::Again { seconds: 5 }, None));
            }
            match answer {
                Err(MegaError::SignedOut) => ended = Some(session),
                // Also what MEGA says of a blocked account.
                Err(MegaError::Gone) => break,
                Ok(a) => return Ok((a, Some(owner_user))),
                Err(e) => return Err((e, Some(owner_user))),
            }
        }
        let answer = api::address(http, link, None).await;
        if let Err(MegaError::Limit { seconds }) = answer {
            return Err((MegaError::Limit { seconds }, None));
        }
        if !self.unchanged(before, user) {
            return Err((MegaError::Again { seconds: 5 }, None));
        }
        answer.map(|a| (a, None)).map_err(|e| (e, None))
    }

    /// Whether files are asked for with a paid account, bound to `before`.
    pub async fn paid_for(&self, http: &dyn Http, before: &Revision, user: &str) -> Result<bool, MegaError> {
        let now = SystemTime::now().duration_since(UNIX_EPOCH).map_or(0, |d| d.as_secs());
        self.paid_for_at(http, before, user, now).await
    }

    pub(crate) async fn paid_at(&self, http: &dyn Http, user: &str, now: u64) -> Result<bool, MegaError> {
        let before = self.revision(user);
        self.paid_for_at(http, &before, user, now).await
    }

    async fn paid_for_at(&self, http: &dyn Http, before: &Revision, user: &str, now: u64) -> Result<bool, MegaError> {
        let mut ended = None;
        loop {
            let session = match self.session(http, before, user, None, ended.as_ref(), false).await {
                Ok(session) => session,
                Err(SignInError::Changed) => return Err(MegaError::Again { seconds: 5 }),
                Err(SignInError::Mega(e)) => return Err(e),
                Err(_) => return Ok(false),
            };
            if let Some((o, cached)) = self.paid.lock().unwrap().as_ref()
                && before.owner.as_ref() == Some(o)
                && cached.valid_at(now)
            {
                return Ok(cached.paid);
            }
            let answer = account::standing(http, &session, now).await;
            if let Err(SignInError::Mega(MegaError::Limit { seconds })) = answer {
                return Err(MegaError::Limit { seconds });
            }
            if !self.unchanged(before, user) {
                return Err(MegaError::Again { seconds: 5 });
            }
            if matches!(answer, Err(SignInError::Mega(MegaError::SignedOut))) && ended.is_none() {
                ended = Some(session);
                continue;
            }
            let mut state = self.state.lock().await;
            if !self.unchanged(before, user) {
                return Err(MegaError::Again { seconds: 5 });
            }
            let Some(owner) = before.owner.as_ref() else { return Ok(false) };
            let paid = self.apply_standing(&mut state, owner, &answer, now, false);
            return match answer {
                Err(SignInError::Mega(e)) => Err(e),
                _ => Ok(paid),
            };
        }
    }

    /// The user asks what the account has, or types its code, bound to `before`.
    pub async fn check_for(&self, http: &dyn Http, before: &Revision, user: &str, code: Option<&str>) -> Result<Standing, SignInError> {
        let now = SystemTime::now().duration_since(UNIX_EPOCH).map_or(0, |d| d.as_secs());
        self.check_for_at(http, before, user, code, now).await
    }

    /// The user asks what the account has, or types its code.
    pub async fn check(&self, http: &dyn Http, user: &str, code: Option<&str>) -> Result<Standing, SignInError> {
        let now = SystemTime::now().duration_since(UNIX_EPOCH).map_or(0, |d| d.as_secs());
        self.check_at(http, user, code, now).await
    }

    pub(crate) async fn check_at(&self, http: &dyn Http, user: &str, code: Option<&str>, now: u64) -> Result<Standing, SignInError> {
        let before = self.revision(user);
        self.check_for_at(http, &before, user, code, now).await
    }

    async fn check_for_at(&self, http: &dyn Http, before: &Revision, user: &str, code: Option<&str>, now: u64) -> Result<Standing, SignInError> {
        let mut ended = None;
        loop {
            let session = self.session(http, before, user, code, ended.as_ref(), true).await?;
            let answer = account::standing(http, &session, now).await;
            if let Err(SignInError::Mega(MegaError::Limit { seconds })) = answer {
                if !self.unchanged(before, user) {
                    return Err(SignInError::Mega(MegaError::Limit { seconds }));
                }
            }
            if !self.unchanged(before, user) {
                return Err(SignInError::Changed);
            }
            if matches!(answer, Err(SignInError::Mega(MegaError::SignedOut))) && ended.is_none() {
                ended = Some(session);
                continue;
            }
            let mut state = self.state.lock().await;
            if !self.unchanged(before, user) {
                return Err(SignInError::Changed);
            }
            let Some(owner) = before.owner.as_ref() else { return Err(SignInError::Changed) };
            self.apply_standing(&mut state, owner, &answer, now, true);
            return answer;
        }
    }

    /// Ends every session that does NOT belong to the currently saved sign-in, never touching the current one (I5).
    /// When settings.json cannot be read, ends nothing.
    pub async fn forget(&self, http: &dyn Http) -> Result<(), String> {
        let mut state = self.state.lock().await;
        let Ok(current) = self.current_owner("") else {
            return Ok(());
        };
        let mut to_end: Vec<Session> = Vec::new();
        if state.owner != current {
            if let Some(s) = state.session.take() {
                to_end.push(s);
            }
            *state = State::default();
            *self.paid.lock().unwrap() = None;
            *self.trouble.lock().unwrap() = None;
        }
        let mut clear_kept = false;
        if let Some(text) = self.kept.session() {
            match parse_record(&text) {
                Some((mark, _, _)) if current.as_ref().is_some_and(|c| c.mark == mark) => {}
                Some((_, sess, _)) => {
                    if let Some(s) = sess
                        && !to_end.contains(&s)
                    {
                        to_end.push(s);
                    }
                    clear_kept = true;
                }
                None => clear_kept = true,
            }
        }
        if clear_kept {
            self.kept.keep(None)?;
        }
        let mut err = None;
        for s in to_end {
            if let Err(e) = account::sign_out(http, &s).await {
                err = Some(format!("Mega could not be told to end the session: {e}"));
            }
        }
        match err {
            Some(e) => Err(e),
            None => Ok(()),
        }
    }
}
