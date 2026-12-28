//! The questions to MEGA's API: what a file is, and where its encrypted form is for now.

use super::MegaError;
use super::account::Session;
use super::crypt::attributes;
use super::link::FileLink;
use crate::resolver::text::safe_name;
use aes::Aes128;
use async_trait::async_trait;
use serde_json::{Value, json};
use std::fmt;
use std::sync::LazyLock;
use std::sync::atomic::{AtomicU64, Ordering};
use std::time::{SystemTime, UNIX_EPOCH};

const API: &str = "https://g.api.mega.co.nz/cs";
/// What changed in a folder.
const CHANGES: &str = "https://g.api.mega.co.nz/sc";

/// So much of an answer about one file is read; the list of a folder is longer.
const ONE_FILE: usize = crate::resolver::web::MAX_PAGE;

/// What the module needs of the network.
#[async_trait]
pub trait Http: Send + Sync {
    /// Posts the JSON text (the reference sends it as `text/plain;charset=UTF-8`), nothing for Null. Gives the status, the seconds of
    /// `X-MEGA-Time-Left` if it was sent, and the body, also for a status that is an error. An answer longer than `most` is an error.
    async fn post(&self, url: &str, body: Value, most: usize) -> Result<(u16, Option<u64>, Vec<u8>), String>;
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct FileInfo {
    /// Already a name Windows takes.
    pub name: String,
    pub size: u64,
}

#[derive(Clone, PartialEq, Eq)]
pub struct Address {
    pub url: String,
    pub size: u64,
    /// Already a name Windows takes; None when MEGA did not send it.
    pub name: Option<String>,
}

impl fmt::Debug for Address {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        f.debug_struct("Address").field("size", &self.size).finish_non_exhaustive()
    }
}

/// The transfer limit, from the API or from the server of the file (HTTP 509): the time MEGA names, and at least
/// the 30 minutes the reference waits when it names none.
pub fn limit(time_left: Option<u64>) -> MegaError {
    MegaError::Limit { seconds: time_left.unwrap_or(0).max(1800) }
}

/// One question for a file with the keys it may have, the likeliest first: MEGA is not told which, so its answer is tried with each.
/// Gives the number of the key that opened it.
pub async fn file_info(http: &dyn Http, links: &[FileLink]) -> Result<(usize, FileInfo), MegaError> {
    let link = links.first().ok_or(MegaError::WrongKey)?;
    let answer = ask(http, link.folder.as_deref(), command(link, json!({ "a": "g" })), ONE_FILE).await?;
    let (Some(size), Some(coded)) = (number(&answer.body["s"]), answer.body["at"].as_str()) else {
        return Err(answer.lacks("Mega sent no size or name for the file"));
    };
    for (n, link) in links.iter().enumerate() {
        match name(coded, &link.key.cipher()) {
            Err(MegaError::WrongKey) => {}
            name => return Ok((n, FileInfo { name: name?, size })),
        }
    }
    Err(MegaError::WrongKey)
}

/// `session`: of the account whose traffic it is to use.
pub async fn address(http: &dyn Http, link: &FileLink, session: Option<&Session>) -> Result<Address, MegaError> {
    // ssl 2 is what the reference sends by default.
    let answer = ask_with(http, session, link.folder.as_deref(), command(link, json!({ "a": "g", "g": 1, "ssl": 2, "v": 1 })), ONE_FILE).await?;
    let url = match &answer.body["g"] {
        Value::String(url) => url,
        Value::Array(parts) => match parts.as_slice() {
            [Value::String(url)] => url,
            _ => return Err(MegaError::Other("Mega offers this file only in parts, which is not supported".into())),
        },
        _ => return Err(answer.lacks("Mega sent no address for the file")),
    };
    let size = number(&answer.body["s"]).ok_or_else(|| answer.lacks("Mega sent no size for the file"))?;
    // A wrong key shows here, before anything is downloaded.
    let name = answer.body["at"].as_str().map(|coded| name(coded, &link.key.cipher())).transpose()?;
    Ok(Address { url: url.clone(), size, name })
}

fn command(link: &FileLink, mut command: Value) -> Value {
    // A file of a shared folder is asked for by its node.
    command[if link.folder.is_some() { "n" } else { "p" }] = json!(link.id);
    command
}

/// The name in a file's or folder's attributes.
pub(super) fn name(coded: &str, aes: &Aes128) -> Result<String, MegaError> {
    let attributes = attributes(coded, aes).ok_or(MegaError::WrongKey)?;
    let name = attributes["n"].as_str().filter(|n| !n.is_empty());
    name.map(safe_name).ok_or_else(|| MegaError::Other("Mega sent no name for the file".into()))
}

/// MEGA writes numbers as numbers or as text.
pub(super) fn number(value: &Value) -> Option<u64> {
    value.as_u64().or_else(|| value.as_str()?.parse().ok())
}

pub(super) struct Answer {
    pub body: Value,
    time_left: Option<u64>,
}

impl Answer {
    /// Why something is not in the answer: the error it holds instead, or else the text.
    pub fn lacks(&self, text: &str) -> MegaError {
        match self.body["e"].as_i64() {
            Some(code) => refused(code, self.time_left),
            None => MegaError::Other(text.into()),
        }
    }
}

/// Why an answer is none: MEGA's number for it, which means different things to different questions, or something else.
pub(super) enum Trouble {
    Code(i64, Option<u64>),
    Mega(MegaError),
}

impl From<MegaError> for Trouble {
    fn from(e: MegaError) -> Self {
        Self::Mega(e)
    }
}

impl From<Trouble> for MegaError {
    fn from(trouble: Trouble) -> Self {
        match trouble {
            Trouble::Code(code, time_left) => refused(code, time_left),
            Trouble::Mega(e) => e,
        }
    }
}

pub(super) async fn ask(http: &dyn Http, folder: Option<&str>, command: Value, most: usize) -> Result<Answer, MegaError> {
    Ok(ask_with(http, None, folder, command, most).await?)
}

/// What changed in a folder since `from`; None when MEGA answers that there is nothing.
pub(super) async fn changes(http: &dyn Http, folder: &str, from: &str, most: usize) -> Result<Option<Value>, MegaError> {
    if !from.bytes().all(|b| b.is_ascii_alphanumeric() || b"-_".contains(&b)) {
        return Err(MegaError::Other("Mega's answer could not be read".into()));
    }
    match post(http, CHANGES, &format!("&n={folder}&sn={from}"), Value::Null, most).await {
        Ok(answer) => Ok(Some(answer.body)),
        Err(Trouble::Code(0, _)) => Ok(None),
        Err(e) => Err(e.into()),
    }
}

pub(super) async fn ask_with(http: &dyn Http, session: Option<&Session>, folder: Option<&str>, command: Value, most: usize) -> Result<Answer, Trouble> {
    let mut more = folder.map(|f| format!("&n={f}")).unwrap_or_default();
    if let Some(session) = session {
        more += &format!("&sid={}", session.secret());
    }
    post(http, API, &more, json!([command]), most).await
}

async fn post(http: &dyn Http, address: &str, more: &str, body: Value, most: usize) -> Result<Answer, Trouble> {
    // Each request has a number of its own; the clock keeps them apart over restarts.
    static NUMBER: LazyLock<AtomicU64> = LazyLock::new(|| AtomicU64::new(SystemTime::now().duration_since(UNIX_EPOCH).map_or(0, |d| d.as_millis() as u64)));
    let url = format!("{address}?id={}{more}", NUMBER.fetch_add(1, Ordering::Relaxed));
    let (status, time_left, bytes) = http
        .post(&url, body, most)
        .await
        .map_err(|e| MegaError::Other(e.replace(&url, "Mega's address")))?;
    match status {
        200 => {}
        509 => return Err(limit(time_left).into()),
        // "Server is Busy" in the reference.
        500 => return Err(MegaError::Again { seconds: 600 }.into()),
        _ => return Err(MegaError::Other(format!("Mega answered with HTTP {status}")).into()),
    }
    let unreadable = || MegaError::Other("Mega's answer could not be read".into());
    let mut body: Value = serde_json::from_slice(&bytes).map_err(|_| unreadable())?;
    if let Value::Array(list) = &mut body {
        if list.len() != 1 {
            return Err(unreadable().into());
        }
        body = list.remove(0);
    }
    match body {
        Value::Object(_) => Ok(Answer { body, time_left }),
        Value::Number(code) => Err(code.as_i64().map_or_else(|| unreadable().into(), |code| Trouble::Code(code, time_left))),
        _ => Err(unreadable().into()),
    }
}

fn refused(code: i64, time_left: Option<u64>) -> MegaError {
    match code {
        -9 | -16 => MegaError::Gone,
        -15 => MegaError::SignedOut,
        // The reference waits an hour after this one.
        -17 => limit(time_left.or(Some(3600))),
        -3 | -4 | -6 | -18 => MegaError::Again { seconds: 300 },
        _ => MegaError::Other(match code {
            -2 => "Mega answered with error -2 (invalid link)".into(),
            -7 => "Mega answered with error -7 (out of range)".into(),
            -8 => "Mega answered with error -8 (expired)".into(),
            -11 => "Mega answered with error -11 (access denied)".into(),
            _ => format!("Mega answered with error {code}"),
        }),
    }
}
