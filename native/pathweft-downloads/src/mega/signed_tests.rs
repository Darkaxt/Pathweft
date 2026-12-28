//! The account over several files, with a MEGA that remembers what it was asked. Made up; nothing reaches the network.

use super::MegaError;
use super::account::SignInError;
use super::account_tests::{EMAIL, NEW_KEY, PASSWORD, SALT, SESSION, keys};
use super::api::Http;
use super::signed::{Account, Kept};
use super::tests::a_file;
use async_trait::async_trait;
use serde_json::{Value, json};
use std::sync::{Arc, Mutex};

#[derive(Default)]
struct Store {
    password: Mutex<String>,
    session: Mutex<Option<String>>,
}

impl Kept for Arc<Store> {
    fn password(&self) -> Option<String> {
        Some(self.password.lock().unwrap().clone())
    }
    fn session(&self) -> Option<String> {
        self.session.lock().unwrap().clone()
    }
    fn keep(&self, session: Option<&str>) -> Result<(), String> {
        *self.session.lock().unwrap() = session.map(str::to_string);
        Ok(())
    }
}

/// `sign_in`, `with` and `without` are the answers to a sign-in and to an address with and without the account.
struct Mega {
    sign_in: Mutex<String>,
    standing: Mutex<String>,
    with: Mutex<Vec<&'static str>>,
    without: &'static str,
    asked: Mutex<Vec<&'static str>>,
}

const ADDRESS: &str = r#"[{"s":5,"g":"https://files.example/x"}]"#;

impl Mega {
    /// The answers with the account come in order, the last one again and again.
    fn new(with: &[&'static str], without: &'static str) -> Self {
        Self { sign_in: Mutex::new(json!([keys(NEW_KEY)]).to_string()), standing: Mutex::new(r#"[{"utype":1}]"#.into()), with: Mutex::new(with.to_vec()), without, asked: Mutex::default() }
    }
    fn asked(&self) -> Vec<&'static str> {
        std::mem::take(&mut *self.asked.lock().unwrap())
    }
}

#[async_trait]
impl Http for Mega {
    async fn post(&self, url: &str, body: Value, _: usize) -> Result<(u16, Option<u64>, Vec<u8>), String> {
        let with = url.contains(&format!("&sid={SESSION}"));
        let (what, answer) = match body[0]["a"].as_str().unwrap() {
            "us0" => ("us0", json!([{ "v": 2, "s": SALT }]).to_string()),
            "us" => ("us", self.sign_in.lock().unwrap().clone()),
            "uq" => ("uq", if with { self.standing.lock().unwrap().clone() } else { "-15".into() }),
            "sml" => ("sml", "0".into()),
            _ if with => {
                let mut answers = self.with.lock().unwrap();
                ("with", if answers.len() > 1 { answers.remove(0) } else { answers[0] }.into())
            }
            _ => ("without", self.without.into()),
        };
        self.asked.lock().unwrap().push(what);
        Ok((200, None, answer.into_bytes()))
    }
}

fn account() -> (Account, Arc<Store>) {
    let store = Arc::new(Store { password: Mutex::new(PASSWORD.into()), ..Default::default() });
    (Account::new(Box::new(Arc::clone(&store))), store)
}

#[tokio::test]
async fn files_share_one_session_also_after_a_restart() {
    let (account, store) = account();
    let mega = Mega::new(&[ADDRESS], "-9");
    let (link, other) = (a_file(None), a_file(Some("FFFFffff")));
    let (a, b) = tokio::join!(account.address(&mega, EMAIL, &link), account.address(&mega, EMAIL, &other));
    assert!(a.is_ok() && b.is_ok());
    assert_eq!(mega.asked().iter().filter(|a| **a == "us").count(), 1);
    let kept = store.session.lock().unwrap().clone().unwrap();
    assert!(kept.contains(SESSION) && !kept.contains(PASSWORD) && !kept.contains(EMAIL));
    let again = Account::new(Box::new(Arc::clone(&store)));
    assert!(again.address(&mega, EMAIL, &link).await.is_ok());
    assert_eq!(mega.asked(), ["with"]);
    // Another password is tried, not hidden by the older session.
    *store.password.lock().unwrap() = "another".into();
    *mega.sign_in.lock().unwrap() = "-9".into();
    assert_eq!(again.check(&mega, EMAIL, None).await, Err(SignInError::Wrong));
}

#[tokio::test]
async fn an_ended_session_is_renewed_once() {
    let (account, _) = account();
    let mega = Mega::new(&["-15", ADDRESS], ADDRESS);
    assert!(account.address(&mega, EMAIL, &a_file(None)).await.is_ok());
    assert_eq!(mega.asked(), ["us0", "us", "with", "us0", "us", "with"]);
    let mega = Mega::new(&["-15"], ADDRESS);
    assert!(account.address(&mega, EMAIL, &a_file(None)).await.is_ok());
    assert_eq!(mega.asked(), ["with", "us0", "us", "with", "without"]);
}

#[tokio::test]
async fn a_refused_account_stops_no_file_and_is_asked_once() {
    for (answer, text) in [("-9", "does not know"), ("-16", "blocked"), ("-26", "code")] {
        let (account, _) = account();
        let mega = Mega::new(&[ADDRESS], ADDRESS);
        *mega.sign_in.lock().unwrap() = answer.into();
        for expected in [&["us0", "us", "without"][..], &["without"]] {
            assert!(account.address(&mega, EMAIL, &a_file(None)).await.is_ok());
            assert_eq!(mega.asked(), expected);
            assert!(account.trouble().unwrap().contains(text));
        }
        // The user checks it again, here with the code.
        *mega.sign_in.lock().unwrap() = json!([keys(NEW_KEY)]).to_string();
        assert_eq!(account.check(&mega, EMAIL, Some("123456")).await.unwrap().kind, "Pro I");
        assert_eq!(account.trouble(), None);
        mega.asked();
        assert!(account.address(&mega, EMAIL, &a_file(None)).await.is_ok());
        assert_eq!(mega.asked(), ["with"]);
    }
}

#[tokio::test]
async fn a_busy_sign_in_is_tried_again_with_the_next_file() {
    let (account, _) = account();
    let mega = Mega::new(&[ADDRESS], ADDRESS);
    *mega.sign_in.lock().unwrap() = "-3".into();
    assert!(account.address(&mega, EMAIL, &a_file(None)).await.is_ok());
    *mega.sign_in.lock().unwrap() = json!([keys(NEW_KEY)]).to_string();
    mega.asked();
    assert!(account.address(&mega, EMAIL, &a_file(None)).await.is_ok());
    assert_eq!(mega.asked(), ["us0", "us", "with"]);
}

/// Its times are kept by links/limits.rs.
#[tokio::test]
async fn at_its_limit_the_account_is_not_left_for_none() {
    let (account, _) = account();
    let mega = Mega::new(&["-17"], ADDRESS);
    assert!(matches!(account.address(&mega, EMAIL, &a_file(None)).await, Err(MegaError::Limit { seconds: 3600 })));
    assert_eq!(mega.asked(), ["us0", "us", "with"]);
}

/// The newest change of the user wins over an answer that comes later.
#[tokio::test]
async fn a_sign_in_removed_meanwhile_does_not_come_back() {
    let (account, store) = account();
    let mega = Mega::new(&[ADDRESS], ADDRESS);
    let (checked, _) = tokio::join!(account.check(&mega, EMAIL, None), async {
        tokio::task::yield_now().await;
        store.password.lock().unwrap().clear();
        account.forget(&mega).await.unwrap();
    });
    assert_eq!(checked, Err(SignInError::Changed));
    assert_eq!((store.session.lock().unwrap().clone(), account.trouble()), (None, None));
    assert_eq!(mega.asked().last(), Some(&"sml"));
}

#[tokio::test]
async fn a_removed_sign_in_leaves_nothing() {
    let (account, store) = account();
    let mega = Mega::new(&[ADDRESS], ADDRESS);
    account.check(&mega, EMAIL, None).await.unwrap();
    // Also from the start of the service, before a file has used it.
    let fresh = Account::new(Box::new(Arc::clone(&store)));
    mega.asked();
    fresh.forget(&mega).await.unwrap();
    assert_eq!(mega.asked(), ["sml"]);
    assert_eq!(*store.session.lock().unwrap(), None);
    fresh.forget(&mega).await.unwrap();
    assert!(mega.asked().is_empty());
}

#[tokio::test]
async fn a_blocked_or_fully_shared_account_is_refused_for_the_next_file() {
    // Blocked on Check: next file does not reuse the session.
    let (acc, _) = account();
    let mega = Mega::new(&[ADDRESS], ADDRESS);
    *mega.standing.lock().unwrap() = "-16".into();
    assert_eq!(acc.check_at(&mega, EMAIL, None, 1000).await, Err(SignInError::Blocked));
    assert!(acc.trouble().unwrap().contains("blocked"));
    mega.asked();
    assert!(acc.address(&mega, EMAIL, &a_file(None)).await.is_ok());
    assert_eq!(mega.asked(), ["without"]);
    assert_eq!(acc.paid_at(&mega, EMAIL, 1000).await, Ok(false));
    assert!(mega.asked().is_empty());

    // Blocked on paid look-up: same refusal for the next file.
    let (acc, _) = account();
    let mega = Mega::new(&[ADDRESS], ADDRESS);
    *mega.standing.lock().unwrap() = "-16".into();
    assert_eq!(acc.paid_at(&mega, EMAIL, 1000).await, Ok(false));
    assert!(acc.trouble().unwrap().contains("blocked"));
    mega.asked();
    assert!(acc.address(&mega, EMAIL, &a_file(None)).await.is_ok());
    assert_eq!(mega.asked(), ["without"]);

    // Fully shared paid plan: not paid, refused for the next file.
    let (acc, _) = account();
    let mega = Mega::new(&[ADDRESS], ADDRESS);
    *mega.standing.lock().unwrap() = r#"[{"utype":1,"mxfer":100,"caxfer":0,"srvratio":100}]"#.into();
    assert_eq!(acc.paid_at(&mega, EMAIL, 1000).await, Ok(false));
    assert!(acc.trouble().unwrap().contains("all its traffic"));
    mega.asked();
    assert!(acc.address(&mega, EMAIL, &a_file(None)).await.is_ok());
    assert_eq!(mega.asked(), ["without"]);

    // Known end date: cached yes does not outlive it.
    let (acc, _) = account();
    let mega = Mega::new(&[ADDRESS], ADDRESS);
    *mega.standing.lock().unwrap() = r#"[{"utype":1,"suntil":2000}]"#.into();
    assert_eq!(acc.paid_at(&mega, EMAIL, 1000).await, Ok(true));
    mega.asked();
    assert_eq!(acc.paid_at(&mega, EMAIL, 1500).await, Ok(true));
    assert!(mega.asked().is_empty());
    *mega.standing.lock().unwrap() = r#"[{"utype":0}]"#.into();
    assert_eq!(acc.paid_at(&mega, EMAIL, 2000).await, Ok(false));
    assert_eq!(mega.asked(), ["uq"]);
    // Refused, then a Check with a passing error: the next file still goes without the account.
    let (acc, _) = account();
    let mega = Mega::new(&[ADDRESS], ADDRESS);
    *mega.standing.lock().unwrap() = "-16".into();
    assert_eq!(acc.check_at(&mega, EMAIL, None, 1000).await, Err(SignInError::Blocked));
    *mega.standing.lock().unwrap() = "-3".into();
    assert!(matches!(acc.check_at(&mega, EMAIL, None, 1000).await, Err(SignInError::Mega(MegaError::Again { .. }))));
    mega.asked();
    assert!(acc.address(&mega, EMAIL, &a_file(None)).await.is_ok());
    assert_eq!(mega.asked(), ["without"]);

    // Passing error in paid look-up sets no trouble.
    let (acc, _) = account();
    let mega = Mega::new(&[ADDRESS], ADDRESS);
    *mega.standing.lock().unwrap() = "-3".into();
    assert!(matches!(acc.paid_at(&mega, EMAIL, 1000).await, Err(MegaError::Again { .. })));
    assert_eq!(acc.trouble(), None);
}

#[tokio::test]
async fn a_delayed_paid_lookup_does_not_win_over_a_same_user_password_change() {
    let (account, store) = account();
    let mega = Mega::new(&[ADDRESS], ADDRESS);
    // Prime the session so paid_at goes straight to `uq`.
    account.check_at(&mega, EMAIL, None, 1000).await.unwrap();
    mega.asked();
    // Force a fresh `uq` by advancing past a known end date.
    *mega.standing.lock().unwrap() = r#"[{"utype":1,"suntil":1500}]"#.into();
    let before = account.revision(EMAIL);
    // Same user, new password -> revision changes.
    *store.password.lock().unwrap() = "other-password".into();
    assert!(!account.unchanged(&before, EMAIL));
    // And a delayed paid_at that started before a forget asks the caller to retry shortly and sets no trouble.
    *store.password.lock().unwrap() = PASSWORD.into();
    account.forget(&mega).await.unwrap();
    let (res, _) = tokio::join!(account.paid_at(&mega, EMAIL, 1000), async {
        tokio::task::yield_now().await;
        *store.password.lock().unwrap() = "second-password".into();
        account.forget(&mega).await.unwrap();
    });
    assert_eq!(res, Err(MegaError::Again { seconds: 5 }));
    assert_eq!(account.trouble(), None);
}
