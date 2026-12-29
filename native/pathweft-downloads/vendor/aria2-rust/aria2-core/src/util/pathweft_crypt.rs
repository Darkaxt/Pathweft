//! Pathweft HOST-17: files a site keeps encrypted (Mega) are decrypted while they are written.
//!
//! The service runs in this process and puts a download's cipher into this table by its id, so the key is in no option, answer, saved
//! session or log. The option `pathweft-encrypted` marks such a download: without its cipher here it fails before it writes anything.
//! After JDownloader's MegaConz plugin (https://svn.jdownloader.org/projects/jd).

use std::collections::HashMap;
use std::fmt;
use std::fs::File;
use std::io::Read;
use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicU64, Ordering};
use std::sync::{Arc, LazyLock, Mutex, MutexGuard, RwLock};

use aes_gcm::aes::Aes128;
use aes_gcm::aes::cipher::{BlockCipherEncrypt, KeyInit};
use async_trait::async_trait;

use crate::checksum::check_integrity::man::{self, CheckIntegrityTask};
use crate::error::{Aria2Error, FatalError, RecoverableError, Result};
use crate::request::request_group::RequestGroup;
use crate::util::rwlock_ext::RwLockRecover;

/// The pieces with a check value of their own grow by the first one's size up to the largest.
const FIRST: usize = 128 * 1024;
const LARGEST: usize = 1024 * 1024;

/// AES-128 in counter mode, and the value the whole plain file is checked against.
pub struct Cipher {
    aes: Aes128,
    nonce: [u8; 8],
    check: [u8; 8],
    /// The file's size as the site told it before the download; None when nobody did. Zero is a size.
    size: Option<u64>,
}

impl fmt::Debug for Cipher {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        f.write_str("Cipher(hidden)")
    }
}

impl Cipher {
    /// `nonce` is the upper half of the counter; the lower half is the number of the block.
    pub fn new(key: &[u8; 16], nonce: [u8; 8], check: [u8; 8], size: Option<u64>) -> Self {
        Self { aes: Aes128::new_from_slice(key).expect("16 bytes"), nonce, check, size }
    }

    pub(crate) fn size(&self) -> Option<u64> {
        self.size
    }

    /// Only an empty file has zeros as its check value: a size that says otherwise belongs to another file.
    fn fits(&self) -> bool {
        self.size.is_none_or(|size| (size == 0) == (self.check == [0; 8]))
    }

    fn encrypt(&self, block: [u8; 16]) -> [u8; 16] {
        let mut block = block.into();
        self.aes.encrypt_block(&mut block);
        block.into()
    }

    /// Decrypts bytes of the file that begin at `offset`, which may lie inside a block. Encrypting is the same.
    pub fn apply(&self, offset: u64, data: &mut [u8]) {
        let mut number = offset / 16;
        let mut skip = (offset % 16) as usize;
        let mut rest = data;
        while !rest.is_empty() {
            let mut counter = [0u8; 16];
            counter[..8].copy_from_slice(&self.nonce);
            counter[8..].copy_from_slice(&number.to_be_bytes());
            let mask = self.encrypt(counter);
            let length = rest.len().min(16 - skip);
            let (part, next) = std::mem::take(&mut rest).split_at_mut(length);
            for (byte, mask) in part.iter_mut().zip(&mask[skip..]) {
                *byte ^= mask;
            }
            rest = next;
            number = number.wrapping_add(1);
            skip = 0;
        }
    }

    /// The plain form of bytes that begin at `offset`.
    pub(crate) fn decrypted(&self, offset: u64, data: &[u8]) -> bytes::Bytes {
        let mut plain = data.to_vec();
        self.apply(offset, &mut plain);
        plain.into()
    }

    /// The check value of one piece of the plain file.
    fn piece(&self, plain: &[u8]) -> [u8; 16] {
        let start = std::array::from_fn(|i| self.nonce[i % 8]);
        plain.chunks(16).fold(start, |mac, part| self.encrypt(xor(mac, part)))
    }
}

/// A shorter second part counts as padded with zeros.
fn xor(mut a: [u8; 16], b: &[u8]) -> [u8; 16] {
    for (a, b) in a.iter_mut().zip(b) {
        *a ^= b;
    }
    a
}

static TABLE: LazyLock<Mutex<HashMap<u64, Arc<Cipher>>>> = LazyLock::new(Mutex::default);

fn table() -> MutexGuard<'static, HashMap<u64, Arc<Cipher>>> {
    TABLE.lock().unwrap_or_else(std::sync::PoisonError::into_inner)
}

/// Gives the download with this id its cipher.
pub fn set(gid: u64, cipher: Arc<Cipher>) {
    table().insert(gid, cipher);
}

pub fn get(gid: u64) -> Option<Arc<Cipher>> {
    table().get(&gid).cloned()
}

pub fn forget(gid: u64) {
    table().remove(&gid);
    wrongs().remove(&gid);
}

/// The identity of a file on disk, taken from the very handle that was checked.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct FileIdentity {
    pub volume_serial: u32,
    pub file_index: u64,
    pub length: u64,
    pub modified: u64,
}

/// Reads the identity of an open regular file handle; None on non-Windows, on a reparse point or directory, or on error.
#[cfg(windows)]
pub fn file_identity(file: &File) -> Option<FileIdentity> {
    use std::os::windows::io::AsRawHandle;
    use windows_sys::Win32::Storage::FileSystem::{
        BY_HANDLE_FILE_INFORMATION, FILE_ATTRIBUTE_DIRECTORY, FILE_ATTRIBUTE_REPARSE_POINT, GetFileInformationByHandle,
    };
    let mut info: BY_HANDLE_FILE_INFORMATION = unsafe { std::mem::zeroed() };
    let ok = unsafe { GetFileInformationByHandle(file.as_raw_handle() as _, &mut info) };
    if ok == 0 || (info.dwFileAttributes & (FILE_ATTRIBUTE_REPARSE_POINT | FILE_ATTRIBUTE_DIRECTORY)) != 0 {
        return None;
    }
    Some(FileIdentity {
        volume_serial: info.dwVolumeSerialNumber,
        file_index: ((info.nFileIndexHigh as u64) << 32) | (info.nFileIndexLow as u64),
        length: ((info.nFileSizeHigh as u64) << 32) | (info.nFileSizeLow as u64),
        modified: ((info.ftLastWriteTime.dwHighDateTime as u64) << 32) | (info.ftLastWriteTime.dwLowDateTime as u64),
    })
}

#[cfg(not(windows))]
pub fn file_identity(_file: &File) -> Option<FileIdentity> {
    None
}

/// A finished file that did not match its key: the value it has instead, and the file as it was when it was checked.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Wrong {
    pub value: [u8; 8],
    pub path: PathBuf,
    pub identity: Option<FileIdentity>,
}

static WRONG: LazyLock<Mutex<HashMap<u64, Wrong>>> = LazyLock::new(Mutex::default);

fn wrongs() -> MutexGuard<'static, HashMap<u64, Wrong>> {
    WRONG.lock().unwrap_or_else(std::sync::PoisonError::into_inner)
}

/// What was wrong with the file of the download with this id; None when it was not checked in this run.
pub fn wrong(gid: u64) -> Option<Wrong> {
    wrongs().get(&gid).cloned()
}

/// When Mega's limit on transfers ends, in seconds since 1970. It holds for the whole connection to the internet, not for one file.
static LIMIT_ENDS: AtomicU64 = AtomicU64::new(0);

fn now() -> u64 {
    std::time::SystemTime::now().duration_since(std::time::UNIX_EPOCH).map_or(0, |d| d.as_secs())
}

/// Keeps the time a refusal of Mega's file servers names. Answers for other downloads do not count, and of several times the longest does.
pub(crate) fn note_limit(response: &reqwest::Response, encrypted: bool) {
    let left = response.headers().get("x-mega-time-left").filter(|_| encrypted && response.status().as_u16() == 509);
    if let Some(left) = left.and_then(|v| v.to_str().ok()?.trim().parse::<u64>().ok()) {
        LIMIT_ENDS.fetch_max(now().saturating_add(left), Ordering::Relaxed);
    }
}

/// The seconds until Mega gives files again, as it said itself; 0 when it named no time or the time is over.
pub fn limit_left() -> u64 {
    LIMIT_ENDS.load(Ordering::Relaxed).saturating_sub(now())
}

/// What a download's bytes go through on their way to the disk: None for one that is not marked, an error for one whose key is missing.
pub fn of(group: &RwLock<RequestGroup>) -> Result<Option<Arc<Cipher>>> {
    let group = group.recover();
    if !group.options().pathweft_encrypted {
        return Ok(None);
    }
    let wrong = |why: &str| Err(Aria2Error::Fatal(FatalError::Config(why.into())));
    match get(group.gid().value()) {
        None => wrong("The file is encrypted and its key is missing"),
        Some(cipher) if !cipher.fits() => wrong("The file's size does not fit the key in its link"),
        cipher => Ok(cipher),
    }
}

/// Reads the finished file once and compares it with the check value in its key, as a checksum is compared.
pub async fn verify(group: &Arc<RwLock<RequestGroup>>, path: PathBuf) -> Result<()> {
    let Some(cipher) = of(group)? else {
        return Ok(());
    };
    // What the site sent as the whole file is not always that: its size is known from elsewhere.
    let total = cipher.size().unwrap_or_else(|| group.recover().total_length());
    let there = match tokio::fs::metadata(&path).await {
        Ok(file) => Some(file.len()),
        Err(error) if error.kind() == std::io::ErrorKind::NotFound => None,
        Err(error) => return Err(unreadable(error)),
    };
    if cipher.size() == Some(0) && there.is_none() {
        // Nothing was written, so nothing made the file.
        tokio::fs::OpenOptions::new().write(true).create_new(true).open(&path).await.map_err(unreadable)?;
    } else if cipher.size() != Some(0) && there.is_none_or(|length| length == 0 || length < total) {
        let message = "The site sent less than the whole file".into();
        return Err(Aria2Error::Recoverable(RecoverableError::TemporaryNetworkFailure { message }));
    }
    let found = Arc::new(Mutex::new(None));
    let task = Box::new(FileCheck { found: Arc::clone(&found), ..FileCheck::new(cipher, path.clone(), total) });
    let outcome = man::enqueue_with_outcome_for_group(&man::shared(), Arc::clone(group), task).await?;
    if !outcome.verified {
        let found = *found.lock().unwrap_or_else(std::sync::PoisonError::into_inner);
        if let Some((value, identity)) = found {
            wrongs().insert(group.recover().gid().value(), Wrong { value, path, identity });
        }
        return Err(Aria2Error::Checksum("the finished file does not match the check value in its key".into()));
    }
    Ok(())
}

fn unreadable(error: std::io::Error) -> Aria2Error {
    Aria2Error::Io(format!("The finished file could not be checked: {error}"))
}

/// The state of the check between two pieces.
struct State {
    file: Option<File>,
    buffer: Vec<u8>,
    size: usize,
    whole: [u8; 16],
    done: u64,
    ended: bool,
    identity: Option<FileIdentity>,
}

struct FileCheck {
    cipher: Arc<Cipher>,
    path: PathBuf,
    total: u64,
    /// Away while a piece is read; an error in between ends the check.
    state: Option<State>,
    done: u64,
    finished: bool,
    passed: bool,
    /// The value and identity of the file, once it is read.
    found: Arc<Mutex<Option<([u8; 8], Option<FileIdentity>)>>>,
}

impl FileCheck {
    fn new(cipher: Arc<Cipher>, path: PathBuf, total: u64) -> Self {
        let state = State { file: None, buffer: Vec::new(), size: FIRST, whole: [0; 16], done: 0, ended: false, identity: None };
        Self { cipher, path, total, state: Some(state), done: 0, finished: false, passed: false, found: Arc::default() }
    }
}

/// One piece, on a thread that may wait for the disk.
fn next_piece(cipher: &Cipher, path: &Path, mut state: State) -> Result<State> {
    let mut file = match state.file.take() {
        Some(file) => file,
        None => File::open(path).map_err(unreadable)?,
    };
    state.buffer.resize(state.size, 0);
    // A short read in between must not shift the pieces.
    let mut have = 0;
    while have < state.size {
        match file.read(&mut state.buffer[have..]) {
            Ok(0) => break,
            Ok(n) => have += n,
            Err(error) if error.kind() == std::io::ErrorKind::Interrupted => {}
            Err(error) => return Err(unreadable(error)),
        }
    }
    if have > 0 {
        state.whole = cipher.encrypt(xor(state.whole, &cipher.piece(&state.buffer[..have])));
    }
    state.done += have as u64;
    state.ended = have < state.size;
    if state.ended {
        state.identity = file_identity(&file);
    }
    state.size = (state.size + FIRST).min(LARGEST);
    state.file = Some(file);
    Ok(state)
}

#[async_trait]
impl CheckIntegrityTask for FileCheck {
    fn total_length(&self) -> u64 {
        self.total
    }

    fn current_length(&self) -> u64 {
        self.done
    }

    fn is_finished(&self) -> bool {
        self.finished
    }

    async fn validate_chunk(&mut self) -> Result<()> {
        if self.finished {
            return Ok(());
        }
        let state = self.state.take().ok_or_else(|| Aria2Error::Io("The check of the finished file broke off".into()))?;
        let (cipher, path) = (Arc::clone(&self.cipher), self.path.clone());
        let state = crate::filesystem::disk_io_pool::shared()
            .run(move || next_piece(&cipher, &path, state), "encrypted file check")
            .await?;
        self.done = state.done;
        if state.ended {
            let w = &state.whole;
            let check: [u8; 8] = std::array::from_fn(|i| if i < 4 { w[i] ^ w[i + 4] } else { w[i + 4] ^ w[i + 8] });
            // A length nobody told is not compared.
            let whole = self.cipher.size.map_or(self.total == 0 || self.total == state.done, |size| size == state.done);
            self.passed = whole && check == self.cipher.check;
            self.finished = true;
            *self.found.lock().unwrap_or_else(std::sync::PoisonError::into_inner) = Some((check, state.identity));
        }
        self.state = Some(state);
        Ok(())
    }

    fn passed(&self) -> bool {
        self.finished && self.passed
    }
}

#[cfg(test)]
#[path = "pathweft_crypt_tests.rs"]
mod tests;
