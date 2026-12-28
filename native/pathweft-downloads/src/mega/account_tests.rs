//! A made-up account; its keys and answers come from another implementation (Python's hashlib and cryptography).

use super::MegaError;
use super::account::{Session, SignInError, Standing, Traffic, new_proof, old_proof, sign_in, sign_out, standing};
use super::api;
use super::tests::{a_file, asked, mega, says, then};
use serde_json::{Value, json};

pub(super) const EMAIL: &str = "someone@example.com";
pub(super) const PASSWORD: &str = "A made-up pass phrase, 34 bytes ok";
pub(super) const SALT: &str = "AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8";
const NEW_PROOF: &str = "xQesF_EGcpZE7vEFSA1_iw";
pub(super) const NEW_KEY: &str = "8bCq27szrZtTm3GUUu6pZw";
const OLD_PROOF: &str = "xOaJYHZiRzw";
const OLD_KEY: &str = "Sv_Gv8UlT3j8xOslpIG6jQ";
const PRIVATE: &str = "WJPvGiurBmAnwkZA37R8PT1CwS4o_mvh3yI4eSqYIEg9QsEuKP5r4d8iOHkqmCBIPULBLij-a-HfIjh5KpggSK6nf3hOy2HnZzykP55j6ts9QsEuKP5r4d8iOHkqmCBIPULBLij-a-HfIjh5KpggSD1CwS4o_mvh3yI4eSqYIEg9QsEuKP5r4d8iOHkqmCBICSihexzE8kqFiHqioY3F3nI8D87x3KTjpe07OIj7wxJyPA_O8dyk46XtOziI-8MScjwPzvHcpOOl7Ts4iPvDEuOOqtFoD5SEL1wvE6ht3zEX5EK1QKLOw3jOaySG9vA3F-RCtUCizsN4zmskhvbwNxfkQrVAos7DeM5rJIb28DcX5EK1QKLOw3jOaySG9vA33HJV9LwTP9bNgcLqFaBQWZWqve_gkDr7bNlsZNhbDTXEWu25y3ihiqWvy7LoXtGyrF_-9BFyx4p72M1K5N7Xqf_EDkCgdB1eZyGRzzJcRQI";
const SEALED: &str = "BGUTwwBz0bMDukNB4Gow_bZVZ7imeCknAB57qZj7zXmcfTkiBJMneCOR5wobasISgYq3rM6AUK8X703LXOLP7RcZkhcfSMJDxmkVIPeSSopMa5Fok4J4sgNe7W6b2lq6Mv1q3CDp2SRT_thPiBegcU-Hx55esCt7brLUx_4mdzN0r_r-mRMCDyBZu6epfR4";
pub(super) const SESSION: &str = "AQIDBAUGBwgJCgsMDQ4PEBESExQVFhcYGRobHB0eHyAhIiMkJSYnKCkqKw";

pub(super) fn keys(key: &str) -> Value {
    json!({ "k": key, "privk": PRIVATE, "csid": SEALED, "u": "AAAAAAAAAAA" })
}

fn session() -> Session {
    Session::kept(SESSION).unwrap()
}

#[test]
fn proofs_are_those_of_another_implementation() {
    assert_eq!(old_proof(EMAIL, PASSWORD).hash, OLD_PROOF);
    assert_eq!(new_proof(PASSWORD, &super::crypt::decode(SALT).unwrap()).hash, NEW_PROOF);
}

#[tokio::test]
async fn both_kinds_of_accounts_sign_in() {
    for (first, proof, key) in [(json!({ "v": 1 }), OLD_PROOF, OLD_KEY), (json!({ "v": 2, "s": SALT }), NEW_PROOF, NEW_KEY)] {
        let web = then(says(first), json!([keys(key)]).to_string());
        assert_eq!(sign_in(&web, " Someone@Example.com ", PASSWORD, None).await, Ok(session()));
        let asked = asked(&web);
        assert_eq!(asked[0].1, json!([{ "a": "us0", "user": EMAIL }]));
        assert_eq!(asked[1].1, json!([{ "a": "us", "user": EMAIL, "uh": proof }]));
        assert!(!asked.iter().any(|(url, body)| url.contains("sid=") || body.to_string().contains(PASSWORD)));
    }
}

#[tokio::test]
async fn a_refused_sign_in_says_why() {
    for (answer, code, why) in [
        ("-9", None, SignInError::Wrong),
        ("[-9]", Some("123456"), SignInError::Wrong),
        ("-16", None, SignInError::Blocked),
        ("-26", None, SignInError::Code { refused: false }),
        ("-26", Some("123456"), SignInError::Code { refused: true }),
        ("-5", Some("123456"), SignInError::Code { refused: true }),
        ("-26", Some("  "), SignInError::Code { refused: false }),
        ("-4", None, SignInError::Mega(MegaError::Again { seconds: 300 })),
    ] {
        let web = then(says(json!({ "v": 2, "s": SALT })), answer.into());
        assert_eq!(sign_in(&web, EMAIL, PASSWORD, code).await, Err(why), "{answer} {code:?}");
    }
    assert_eq!(sign_in(&mega(200, None, "-9"), EMAIL, PASSWORD, None).await, Err(SignInError::Wrong));
    let web = then(says(json!({ "v": 2, "s": SALT })), json!([keys(NEW_KEY)]).to_string());
    assert!(sign_in(&web, EMAIL, PASSWORD, Some("123 456")).await.is_ok());
    assert_eq!(asked(&web)[1].1[0]["mfa"], "123456");
}

/// Whatever comes instead of keys ends in words, not in a fault.
#[tokio::test]
async fn answers_that_are_no_keys_are_refused() {
    let without = |name: &str, value: Value| {
        let mut keys = keys(NEW_KEY);
        keys[name] = value;
        keys
    };
    for body in [
        json!({}),
        keys(OLD_KEY),
        without("k", json!("AAAA")),
        without("k", json!("")),
        without("privk", json!("")),
        without("privk", json!("AAAAAAAAAAAAAAAAAAAAAA")),
        without("privk", json!(&PRIVATE[..200])),
        without("csid", json!("AA")),
        without("csid", json!(PRIVATE)),
        without("csid", Value::Null),
    ] {
        let web = then(says(json!({ "v": 2, "s": SALT })), json!([body]).to_string());
        assert!(matches!(sign_in(&web, EMAIL, PASSWORD, None).await, Err(SignInError::Mega(MegaError::Other(_)))));
    }
    for first in [json!({ "v": 3 }), json!({}), json!({ "v": 2 }), json!({ "v": 2, "s": "" })] {
        assert!(matches!(sign_in(&says(first), EMAIL, PASSWORD, None).await, Err(SignInError::Mega(MegaError::Other(_)))));
    }
}

#[test]
fn a_kept_session_is_taken_only_whole() {
    assert_eq!(Session::kept(&format!(" {SESSION}\n")).unwrap().secret(), SESSION);
    assert!([ "", "AAAA", &SESSION[1..], &format!("{SESSION}AAAA"), "&a=1"].iter().all(|text| Session::kept(text).is_none()));
    assert_eq!(format!("{:?}", session()), "Session(hidden)");
}

#[tokio::test]
async fn what_the_account_has_is_told() {
    let said = |body: Value| async move { standing(&says(body), &session(), 1000).await };
    assert_eq!(said(json!({ "utype": 0 })).await.unwrap(), Standing { kind: "Free account".into(), ..Default::default() });
    let pro = json!({ "utype": 1, "suntil": 2000, "scycle": "1 M", "mxfer": 100, "caxfer": 20, "tuo": "5", "csxfer": 4, "tua": 1, "ruo": 7, "rua": 2, "srvratio": 25.5 });
    let traffic = Traffic { most: 100, used: Some(30), reserved: Some(9) };
    assert_eq!((traffic.left(), traffic.usable()), (Some(70), Some(61)));
    let expected = Standing { kind: "Pro I".into(), paid: true, until: Some(2000), expired: false, cycle: Some("1 M".into()), traffic: Some(traffic), shared: Some((25.5, Some(2))) };
    assert_eq!(said(pro).await.unwrap(), expected);
    // Missing usage or reservation stays unknown, never 0; sharing accounts also need csxfer and rua.
    let partial = said(json!({ "utype": 1, "mxfer": 100, "srvratio": 25 })).await.unwrap();
    assert_eq!(partial.traffic, Some(Traffic { most: 100, used: None, reserved: None }));
    assert_eq!((partial.traffic.unwrap().left(), partial.traffic.unwrap().usable()), (None, None));
    assert_eq!(partial.shared, Some((25.0, None)));
    let sharing_partial = said(json!({ "utype": 1, "mxfer": 100, "caxfer": 20, "ruo": 5, "srvratio": 25 })).await.unwrap();
    assert_eq!(sharing_partial.traffic, Some(Traffic { most: 100, used: None, reserved: None }));
    let sharing_used_only = said(json!({ "utype": 1, "mxfer": 100, "caxfer": 20, "csxfer": 5, "ruo": 5, "srvratio": 25 })).await.unwrap();
    assert_eq!(sharing_used_only.traffic, Some(Traffic { most: 100, used: Some(25), reserved: None }));
    let tuo_only = said(json!({ "utype": 1, "mxfer": 100, "tuo": 5 })).await.unwrap();
    assert_eq!(tuo_only.traffic, Some(Traffic { most: 100, used: None, reserved: None }));
    let over = said(json!({ "utype": 4, "suntil": 1000, "mxfer": 10, "caxfer": 50 })).await.unwrap();
    assert!(over.expired && !over.paid && over.traffic.unwrap().left() == Some(0) && over.traffic.unwrap().usable().is_none());
    let gives = said(json!({ "utype": 1, "mxfer": 100, "caxfer": 0, "csxfer": 0, "ruo": 0, "rua": 0, "srvratio": 100 })).await.unwrap();
    assert!(gives.gives_all() && !gives.paid && !gives.usable_paid(1000) && gives.traffic.unwrap().usable() == Some(100));
    // Traffic that is left counts, whatever the kind says, when usage is known.
    assert!(said(json!({ "utype": 0, "mxfer": 10, "caxfer": 0 })).await.unwrap().paid);
    assert!(!said(json!({ "utype": 0, "mxfer": 10 })).await.unwrap().paid);
    assert_eq!(said(json!({ "utype": 77 })).await.unwrap().kind, "Unknown kind of account (77)");
    assert!(said(json!({})).await.is_err());
    assert_eq!(standing(&mega(200, None, "-15"), &session(), 0).await, Err(SignInError::Mega(MegaError::SignedOut)));
    assert_eq!(standing(&mega(200, None, "-16"), &session(), 0).await, Err(SignInError::Blocked));
}

#[tokio::test]
async fn the_session_goes_with_the_question_for_the_address_only() {
    let web = says(json!({ "s": 5, "g": "https://files.example/x" }));
    api::address(&web, &a_file(Some("FFFFffff")), Some(&session())).await.unwrap();
    assert!(asked(&web)[0].0.ends_with(&format!("&n=FFFFffff&sid={SESSION}")));
    let ended = api::address(&mega(200, None, "-15"), &a_file(None), Some(&session())).await;
    assert_eq!(ended, Err(MegaError::SignedOut));
    let web = says(json!({ "s": 5 }));
    let _ = api::file_info(&web, &[a_file(None)]).await;
    assert!(!asked(&web)[0].0.contains("sid="));
}

#[tokio::test]
async fn signing_out_ends_the_session() {
    for answer in ["0", "[0]", "-15"] {
        let web = mega(200, None, answer);
        assert_eq!(sign_out(&web, &session()).await, Ok(()));
        assert_eq!(asked(&web)[0].1, json!([{ "a": "sml" }]));
    }
    assert!(sign_out(&mega(200, None, "-3"), &session()).await.is_err());
}
