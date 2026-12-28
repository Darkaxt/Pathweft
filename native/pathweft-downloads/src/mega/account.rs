//! Signing in to MEGA, after JDownloader's MegaConz plugin (apiLogin, fetchAccountInfo): the password only makes a proof and
//! opens the account's private key, which opens the session MEGA sends.

use super::MegaError;
use super::api::{self, Http, Trouble, number};
use super::crypt::{block_cipher, decode, decrypt, encode};
use aes::cipher::BlockCipherEncrypt;
use num_bigint::BigUint;
use serde_json::{Value, json};
use std::fmt;

/// The answer to a sign-in holds the account's keys.
const ANSWER: usize = crate::resolver::web::MAX_PAGE;
const SESSION_BYTES: usize = 43;

/// What stands for the signed-in account in later questions. Secret: for protected storage only.
#[derive(Clone, PartialEq, Eq)]
pub struct Session(String);

impl Session {
    /// One kept before; None when the text cannot be one.
    pub fn kept(text: &str) -> Option<Self> {
        let text = text.trim();
        decode(text).filter(|b| b.len() == SESSION_BYTES).map(|b| Self(encode(&b)))
    }

    pub fn secret(&self) -> &str {
        &self.0
    }
}

impl fmt::Debug for Session {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        f.write_str("Session(hidden)")
    }
}

/// Why a sign-in gave no session. No text in here holds the address, the password or the code.
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum SignInError {
    /// MEGA knows no account with this address and password.
    Wrong,
    /// The account has a second factor: the code of now is needed. `refused`: one was sent and is not right.
    Code { refused: bool },
    Blocked,
    /// All its traffic is given to others, so none is for downloads.
    GivesAll,
    /// The sign-in was changed or removed while MEGA was asked.
    Changed,
    Mega(MegaError),
}

impl fmt::Display for SignInError {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        match self {
            Self::Wrong => f.write_str("Mega does not know this e-mail address and password"),
            Self::Code { refused: false } => f.write_str("Mega asks for the account's code"),
            Self::Code { refused: true } => f.write_str("Mega did not take the code"),
            Self::Blocked => f.write_str("Mega has blocked this account"),
            Self::GivesAll => f.write_str("This account gives all its traffic to others, so downloads cannot use it; that is changed in the account at Mega"),
            Self::Changed => f.write_str("The sign-in was changed meanwhile"),
            Self::Mega(e) => e.fmt(f),
        }
    }
}

/// What the password makes: the key that opens the account's own, and the proof MEGA compares.
#[derive(PartialEq, Eq)]
pub(super) struct Proof {
    pub key: [u8; 16],
    pub hash: String,
}

/// Accounts from before 2019.
pub(super) fn old_proof(email: &str, password: &str) -> Proof {
    let mut key = [0x93, 0xC4, 0x67, 0xE3, 0x7D, 0xB0, 0xC7, 0xA4, 0xD1, 0xBE, 0x3F, 0x81, 0x01, 0x52, 0xCB, 0x56];
    let parts: Vec<_> = password.as_bytes().chunks(16).map(|part| block_cipher(&filled(part))).collect();
    for _ in 0..0x10000 {
        for part in &parts {
            key = encrypt(part, key);
        }
    }
    let mut hash = [0u8; 16];
    for (i, b) in email.bytes().enumerate() {
        hash[i % 16] ^= b;
    }
    let aes = block_cipher(&key);
    for _ in 0..0x4000 {
        hash = encrypt(&aes, hash);
    }
    let sent: Vec<u8> = hash[..4].iter().chain(&hash[8..12]).copied().collect();
    Proof { key, hash: encode(&sent) }
}

pub(super) fn new_proof(password: &str, salt: &[u8]) -> Proof {
    let made = pbkdf2::pbkdf2_hmac_array::<sha2::Sha512, 32>(password.as_bytes(), salt, 100_000);
    Proof { key: std::array::from_fn(|i| made[i]), hash: encode(&made[16..]) }
}

fn filled(part: &[u8]) -> [u8; 16] {
    std::array::from_fn(|i| part.get(i).copied().unwrap_or(0))
}

fn encrypt(aes: &aes::Aes128, block: [u8; 16]) -> [u8; 16] {
    let mut block = block.into();
    aes.encrypt_block(&mut block);
    block.into()
}

/// The account's keys are encrypted block by block.
fn open(key: &[u8; 16], coded: &str) -> Option<Vec<u8>> {
    let coded = decode(coded).filter(|c| !c.is_empty())?;
    let aes = block_cipher(key);
    Some(coded.chunks(16).flat_map(|part| decrypt(&aes, filled(part))).collect())
}

/// A number as MEGA writes long ones: its length in bits in two bytes, then its bytes. Gives what follows it, too.
fn long_number(bytes: &[u8]) -> Option<(BigUint, &[u8])> {
    let bits = usize::from(u16::from_be_bytes([*bytes.first()?, *bytes.get(1)?]));
    let end = 2 + bits.div_ceil(8);
    (bits > 0).then_some(())?;
    Some((BigUint::from_bytes_be(bytes.get(2..end)?), &bytes[end..]))
}

/// The session in the answer to a sign-in: password key, account key, private key, session.
fn session(key: &[u8; 16], answer: &Value) -> Option<Session> {
    let account: [u8; 16] = open(key, answer["k"].as_str()?)?.try_into().ok()?;
    let private = open(&account, answer["privk"].as_str()?)?;
    let (p, rest) = long_number(&private)?;
    let (q, rest) = long_number(rest)?;
    let (d, _) = long_number(rest)?;
    let modulus = p * q;
    let sealed = decode(answer["csid"].as_str()?)?;
    let sealed = BigUint::from_bytes_be(sealed.get(2..)?);
    // A password that is not right gives numbers that are none of a key.
    if modulus.bits() < 8 * SESSION_BYTES as u64 || sealed >= modulus {
        return None;
    }
    let opened = sealed.modpow(&d, &modulus).to_bytes_be();
    let mut whole = vec![0; (modulus.bits().div_ceil(8) as usize).saturating_sub(opened.len())];
    whole.extend(opened);
    let from = usize::from(whole[0] == 0);
    whole.get(from..from + SESSION_BYTES).map(|s| Session(encode(s)))
}

/// `code`: of the second factor, when the user typed one. Without one a protected account ends in `SignInError::Code`.
pub async fn sign_in(http: &dyn Http, email: &str, password: &str, code: Option<&str>) -> Result<Session, SignInError> {
    let email = email.trim().to_lowercase();
    let unreadable = || SignInError::Mega(MegaError::Other("Mega's answer to the sign-in could not be read".into()));
    let first = asked(http, json!({ "a": "us0", "user": email }), false).await?;
    let password = password.to_string();
    let make: Box<dyn FnOnce() -> Proof + Send> = match number(&first["v"]) {
        Some(1) => {
            let email = email.clone();
            Box::new(move || old_proof(&email, &password))
        }
        Some(2) => {
            let salt = first["s"].as_str().and_then(decode).filter(|s| !s.is_empty()).ok_or_else(unreadable)?;
            Box::new(move || new_proof(&password, &salt))
        }
        _ => return Err(SignInError::Mega(MegaError::Other("Mega uses a kind of sign-in that Pathweft does not know".into()))),
    };
    // It is made slow on purpose.
    let proof = tokio::task::spawn_blocking(make).await.map_err(|_| unreadable())?;
    let mut command = json!({ "a": "us", "user": email, "uh": proof.hash });
    let code: Option<String> = code.map(|c| c.chars().filter(|c| !c.is_whitespace()).collect()).filter(|c: &String| !c.is_empty());
    if let Some(code) = &code {
        command["mfa"] = json!(code);
    }
    let answer = asked(http, command, code.is_some()).await?;
    session(&proof.key, &answer).ok_or_else(unreadable)
}

async fn asked(http: &dyn Http, command: Value, with_code: bool) -> Result<Value, SignInError> {
    match api::ask_with(http, None, None, command, ANSWER).await {
        Ok(answer) => Ok(answer.body),
        Err(Trouble::Code(-9, _)) => Err(SignInError::Wrong),
        Err(Trouble::Code(-16, _)) => Err(SignInError::Blocked),
        Err(Trouble::Code(-26, _)) => Err(SignInError::Code { refused: with_code }),
        // API_EFAILED: what MEGA says to a code that is not right.
        Err(Trouble::Code(-5, _)) if with_code => Err(SignInError::Code { refused: true }),
        Err(trouble) => Err(SignInError::Mega(trouble.into())),
    }
}

/// Ends the session at MEGA.
pub async fn sign_out(http: &dyn Http, session: &Session) -> Result<(), MegaError> {
    match api::ask_with(http, Some(session), None, json!({ "a": "sml" }), ANSWER).await {
        // It answers with the number 0; a session that has ended already is as good.
        Ok(_) | Err(Trouble::Code(0 | -15, _)) => Ok(()),
        Err(trouble) => Err(trouble.into()),
    }
}

/// What the account is and has left.
#[derive(Debug, Clone, Default, PartialEq)]
pub struct Standing {
    pub kind: String,
    pub paid: bool,
    /// Seconds since 1970.
    pub until: Option<u64>,
    pub expired: bool,
    /// "M", "Y" …, as MEGA has it, of a subscription.
    pub cycle: Option<String>,
    pub traffic: Option<Traffic>,
    /// Per cent of the traffic that the account gives to others, and what of it is reserved now.
    pub shared: Option<(f64, Option<u64>)>,
}

impl Standing {
    /// Traffic may be left and still not be for the account's own downloads.
    pub fn gives_all(&self) -> bool {
        self.shared.is_some_and(|(percent, _)| percent >= 100.0)
    }

    /// Whether this account is a paid one that can be used for downloads at `now` (seconds since 1970).
    pub fn usable_paid(&self, now: u64) -> bool {
        self.paid && !self.expired && !self.gives_all() && self.until.is_none_or(|u| u > now)
    }
}

#[derive(Debug, Clone, Copy, Default, PartialEq, Eq)]
pub struct Traffic {
    pub most: u64,
    pub used: Option<u64>,
    /// By transfers that are running.
    pub reserved: Option<u64>,
}

impl Traffic {
    pub fn left(&self) -> Option<u64> {
        self.used.map(|used| self.most.saturating_sub(used))
    }

    /// What a new download can use.
    pub fn usable(&self) -> Option<u64> {
        Some(self.left()?.saturating_sub(self.reserved?))
    }
}

/// `now`: seconds since 1970.
pub async fn standing(http: &dyn Http, session: &Session, now: u64) -> Result<Standing, SignInError> {
    let body = match api::ask_with(http, Some(session), None, json!({ "a": "uq", "xfer": 1, "pro": 1 }), ANSWER).await {
        Ok(answer) => answer.body,
        Err(Trouble::Code(-16, _)) => return Err(SignInError::Blocked),
        Err(trouble) => return Err(SignInError::Mega(trouble.into())),
    };
    let kind = body["utype"].as_i64().or_else(|| body["utype"].as_str()?.parse().ok());
    let kind = kind.ok_or_else(|| SignInError::Mega(MegaError::Other("Mega did not say what kind of account this is".into())))?;
    let (name, mut paid) = match kind {
        0 => ("Free account".to_string(), false),
        1 => ("Pro I".into(), true),
        2 => ("Pro II".into(), true),
        3 => ("Pro III".into(), true),
        4 => ("Pro Lite".into(), true),
        11 => ("Starter".into(), true),
        12 => ("Basic".into(), true),
        13 => ("Essential".into(), true),
        100 => ("Business".into(), true),
        101 => ("Pro Flexi".into(), true),
        _ => (format!("Unknown kind of account ({kind})"), false),
    };
    let ratio = body["srvratio"].as_f64().or_else(|| body["srvratio"].as_str()?.parse().ok()).unwrap_or(0.0);
    let sharing = ratio > 0.0;
    let until = number(&body["suntil"]).filter(|_| paid);
    let expired = until.is_some_and(|u| u <= now);
    paid &= !expired;
    // `used` needs caxfer (+ csxfer when sharing); `reserved` needs ruo (+ rua when sharing). tuo/tua count when sent.
    let used = number(&body["caxfer"]).and_then(|ca| {
        let cs = if sharing { number(&body["csxfer"])? } else { number(&body["csxfer"]).unwrap_or(0) };
        Some(ca.saturating_add(cs).saturating_add(number(&body["tuo"]).unwrap_or(0)).saturating_add(number(&body["tua"]).unwrap_or(0)))
    });
    let reserved = number(&body["ruo"]).and_then(|ruo| {
        let rua = if sharing { number(&body["rua"])? } else { number(&body["rua"]).unwrap_or(0) };
        Some(ruo.saturating_add(rua))
    });
    let traffic = number(&body["mxfer"]).map(|most| Traffic { most, used, reserved });
    // As the reference has it: traffic that is left counts, whatever the kind says.
    paid |= traffic.is_some_and(|t| t.left().is_some_and(|l| l > 0));
    let shared = sharing.then(|| (ratio, number(&body["rua"])));
    if shared.is_some_and(|(percent, _)| percent >= 100.0) {
        paid = false;
    }
    let cycle = body["scycle"].as_str().filter(|c| !c.is_empty() && kind != 0).map(str::to_string);
    Ok(Standing { kind: name, paid, until, expired, cycle, traffic, shared })
}
