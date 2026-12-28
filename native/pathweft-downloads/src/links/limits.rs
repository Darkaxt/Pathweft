//! What Mega's transfer limit holds back (HOST-17, MEGA-R1, MEGA-R9). It is looked at where an address is asked for, so nothing on the way
//! there, a Resume, a restart or a mirror, asks Mega before the time is over.

use super::engine::NotGiven;
use super::{Job, Links, Source, Store, Work, now};
use crate::mega;
use serde::{Deserialize, Serialize};

pub(super) const MEGA: &str = "mega";
/// Mega gives no larger file to somebody without a paid account in one go: 5 GiB.
const LARGE: u64 = 5 * 1024 * 1024 * 1024;

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub(super) struct Limit {
    /// The file that met it.
    page: String,
    /// The account it was asked for with; empty without one.
    #[serde(default, skip_serializing_if = "String::is_empty")]
    user: String,
    until: u64,
}

fn page_of(source: &Source) -> Option<&str> {
    match source {
        Source::Host { host, page, .. } if host == MEGA => Some(page),
        _ => None,
    }
}

impl Store {
    /// The time a limit met with `page` ends at. A shorter one does not take the place of a longer.
    fn limit_met(&mut self, page: &str, user: &str, until: u64, now: u64) {
        self.limits.retain(|l| l.until > now && !(l.page == page && l.user == user && l.until <= until));
        self.limits.push(Limit { page: page.into(), user: user.into(), until });
    }

    /// When Mega may be asked for this file again: its own limit, that of the account it would be asked for with, and with `all` any.
    fn limited_until(&self, page: &str, user: &str, all: bool, now: u64) -> Option<u64> {
        let holds = |l: &&Limit| l.until > now && (all || l.page == page || !user.is_empty() && l.user.eq_ignore_ascii_case(user));
        self.limits.iter().filter(holds).map(|l| l.until).max()
    }
}

impl Links {
    /// The account Mega's files are asked for with at the moment; empty when they go without one.
    fn mega_user(&self) -> String {
        self.signed_in(MEGA).filter(|s| s.account.trouble().is_none()).map(|s| s.user).unwrap_or_default()
    }

    /// Mega said how long its limit lasts. Written down before the row waits, so that it holds after a restart.
    pub(super) fn limit_met(&self, source: &Source, seconds: u64) {
        let Some(page) = page_of(source) else { return };
        let user = self.mega_user();
        self.store().limit_met(page, &user, now() + seconds, now());
        let _ = self.save();
    }

    /// Why Mega is not asked for this file now.
    pub(super) fn held_by_limit(&self, source: &Source) -> Option<NotGiven> {
        let page = page_of(source)?;
        let until = self.store().limited_until(page, &self.mega_user(), self.settings().mega.all_wait, now())?;
        let seconds = until.saturating_sub(now()).max(1);
        Some(NotGiven { message: format!("Mega: {}", mega::MegaError::Limit { seconds }), retry: Some(seconds), ..Default::default() })
    }

    /// With the setting on, a file over 5 GiB waits for a paid account. Its size is the one of the list; the kind of the account is asked for once.
    pub(super) async fn too_large(&self, job: &Job) -> Option<NotGiven> {
        let Work::File { source } = &job.work else { return None };
        page_of(source).filter(|_| job.size > LARGE && self.settings().mega.large_need_paid)?;
        let paid = match self.signed_in(MEGA) {
            Some(own) => own.account.paid(&crate::resolver::hosts::mega::Api(&self.account_web()), &own.user).await,
            None => Ok(false),
        };
        match paid {
            Ok(true) => None,
            Ok(false) => Some("Mega: Over 5 GB, which waits for a paid account; Settings, Downloads, Mega has the switch".to_string().into()),
            Err(e) => Some(NotGiven { message: format!("Mega: {e}"), retry: Some(300), ..Default::default() }),
        }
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
}
