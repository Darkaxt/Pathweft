//! MEGA's keys, the ciphers of its files, names and node keys, and the check of a finished file.

use aes::Aes128;
use aes::cipher::{BlockCipherDecrypt, BlockCipherEncrypt, KeyInit};
use base64::Engine;
use base64::alphabet::URL_SAFE;
use base64::engine::{DecodePaddingMode, GeneralPurpose, GeneralPurposeConfig};
use serde_json::Value;
use std::fmt;
use std::fs::{File, OpenOptions};
use std::io::{self, Read, Write};
use std::path::Path;

/// The largest piece of a file with a check value of its own, and so the size of the buffer.
const LARGEST: usize = 1024 * 1024;
const FIRST: usize = 128 * 1024;

const BASE64: GeneralPurpose = GeneralPurpose::new(
    &URL_SAFE,
    GeneralPurposeConfig::new().with_encode_padding(false).with_decode_allow_trailing_bits(true).with_decode_padding_mode(DecodePaddingMode::Indifferent),
);

/// Base64 as MEGA writes it, in either alphabet and with or without padding.
pub fn decode(text: &str) -> Option<Vec<u8>> {
    let clean: String = text.chars().filter(|c| *c != ',').map(|c| match c { '+' => '-', '/' => '_', c => c }).collect();
    BASE64.decode(clean).ok()
}

/// A file's key: the cipher's key mixed with the rest, the start of the counter, and the integrity value.
#[derive(Clone, PartialEq, Eq)]
pub struct FileKey([u8; 32]);

impl FileKey {
    pub fn parse(text: &str) -> Option<Self> {
        Self::from_bytes(&decode(text)?)
    }

    pub fn from_bytes(bytes: &[u8]) -> Option<Self> {
        bytes.try_into().ok().map(Self)
    }

    /// The key as a link has it, to keep it over a restart. Secret: for protected storage only.
    pub fn encode(&self) -> String {
        BASE64.encode(self.0)
    }

    pub fn cipher(&self) -> Aes128 {
        let key: [u8; 16] = std::array::from_fn(|i| self.0[i] ^ self.0[i + 16]);
        cipher(&key)
    }

    fn nonce(&self) -> [u8; 8] {
        std::array::from_fn(|i| self.0[i + 16])
    }

    fn check(&self) -> [u8; 8] {
        std::array::from_fn(|i| self.0[i + 24])
    }
}

impl fmt::Debug for FileKey {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        f.write_str("FileKey(hidden)")
    }
}

/// The key of a shared folder; it opens the keys of what is inside.
#[derive(Clone, PartialEq, Eq)]
pub struct FolderKey([u8; 16]);

impl FolderKey {
    pub fn parse(text: &str) -> Option<Self> {
        Self::from_bytes(&decode(text)?)
    }

    pub fn from_bytes(bytes: &[u8]) -> Option<Self> {
        bytes.try_into().ok().map(Self)
    }

    pub fn cipher(&self) -> Aes128 {
        cipher(&self.0)
    }

    /// The key of a file or folder inside, as the list has it.
    pub fn open(&self, coded: &str) -> Option<Vec<u8>> {
        let coded = decode(coded)?;
        if coded.is_empty() || coded.len() % 16 != 0 {
            return None;
        }
        let aes = self.cipher();
        Some(coded.chunks_exact(16).flat_map(|block| decrypt(&aes, xor([0; 16], block))).collect())
    }
}

impl fmt::Debug for FolderKey {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        f.write_str("FolderKey(hidden)")
    }
}

fn cipher(key: &[u8; 16]) -> Aes128 {
    Aes128::new_from_slice(key).expect("16 bytes")
}

pub(super) fn encrypt(aes: &Aes128, block: [u8; 16]) -> [u8; 16] {
    let mut block = block.into();
    aes.encrypt_block(&mut block);
    block.into()
}

pub(super) fn decrypt(aes: &Aes128, block: [u8; 16]) -> [u8; 16] {
    let mut block = block.into();
    aes.decrypt_block(&mut block);
    block.into()
}

/// A shorter second part counts as padded with zeros.
fn xor(mut a: [u8; 16], b: &[u8]) -> [u8; 16] {
    for (a, b) in a.iter_mut().zip(b) {
        *a ^= b;
    }
    a
}

/// The attributes of a file or folder (its name is "n"); None when the key does not fit.
pub fn attributes(coded: &str, aes: &Aes128) -> Option<Value> {
    let mut last = [0u8; 16];
    let mut plain = Vec::new();
    for part in decode(coded)?.chunks(16) {
        let block = xor([0; 16], part);
        plain.extend_from_slice(&xor(decrypt(aes, block), &last));
        last = block;
    }
    let json = plain.strip_prefix(b"MEGA")?;
    // Zeros fill the last block.
    let end = json.iter().rposition(|b| *b == b'}')?;
    serde_json::from_slice(&json[..=end]).ok().filter(Value::is_object)
}

#[derive(Debug)]
pub enum DecryptError {
    /// The file is not the one its key belongs to, or it is damaged.
    Mismatch,
    Cancelled,
    Io(io::Error),
}

impl fmt::Display for DecryptError {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        match self {
            Self::Mismatch => f.write_str("The finished file does not match the check value in its key"),
            Self::Cancelled => f.write_str("Decryption was stopped"),
            Self::Io(e) => write!(f, "The file could not be decrypted: {e}"),
        }
    }
}

impl std::error::Error for DecryptError {}

impl From<io::Error> for DecryptError {
    fn from(e: io::Error) -> Self {
        Self::Io(e)
    }
}

/// Decrypts a finished file into a new one and checks it; `progress` gets the bytes done so far. `source` is only read, and
/// `target` stays only when all went well. An empty file has nothing to check, so compare the size of `source` with the
/// one MEGA named first.
pub fn decrypt_file(source: &Path, target: &Path, key: &FileKey, cancelled: &dyn Fn() -> bool, progress: &dyn Fn(u64)) -> Result<(), DecryptError> {
    let input = File::open(source)?;
    // A target that is already there is not ours to remove.
    let output = OpenOptions::new().write(true).create_new(true).open(target)?;
    let result = decrypt_stream(input, output, key, cancelled, progress);
    if result.is_err() {
        // Both files are closed by now, as Windows needs it. The first error says more than one from here.
        let _ = std::fs::remove_file(target);
    }
    result
}

fn decrypt_stream(mut input: File, mut output: File, key: &FileKey, cancelled: &dyn Fn() -> bool, progress: &dyn Fn(u64)) -> Result<(), DecryptError> {
    let aes = key.cipher();
    let nonce = key.nonce();
    let start: [u8; 16] = std::array::from_fn(|i| nonce[i % 8]);
    let mut pad = [0u8; 16];
    pad[..8].copy_from_slice(&nonce);
    let mut counter = 0u64;
    let mut whole = [0u8; 16];
    let mut done = 0u64;
    let mut buffer = vec![0u8; LARGEST];
    // The pieces grow by 128 KiB up to 1 MiB; each read is one piece.
    let mut size = FIRST;
    loop {
        if cancelled() {
            return Err(DecryptError::Cancelled);
        }
        let read = fill(&mut input, &mut buffer[..size])?;
        if read == 0 {
            break;
        }
        let piece = &mut buffer[..read];
        let mut mac = start;
        for part in piece.chunks_mut(16) {
            pad[8..].copy_from_slice(&counter.to_be_bytes());
            counter += 1;
            for (byte, mask) in part.iter_mut().zip(encrypt(&aes, pad)) {
                *byte ^= mask;
            }
            mac = encrypt(&aes, xor(mac, part));
        }
        whole = encrypt(&aes, xor(whole, &mac));
        output.write_all(piece)?;
        done += read as u64;
        progress(done);
        size = (size + FIRST).min(LARGEST);
    }
    let check: [u8; 8] = std::array::from_fn(|i| if i < 4 { whole[i] ^ whole[i + 4] } else { whole[i + 4] ^ whole[i + 8] });
    if done > 0 && check != key.check() {
        return Err(DecryptError::Mismatch);
    }
    output.sync_all()?;
    Ok(())
}

/// Reads until the buffer is full or the file ends: a short read in between must not shift the pieces.
fn fill(input: &mut File, buffer: &mut [u8]) -> io::Result<usize> {
    let mut have = 0;
    while have < buffer.len() {
        match input.read(&mut buffer[have..]) {
            Ok(0) => break,
            Ok(n) => have += n,
            Err(e) if e.kind() == io::ErrorKind::Interrupted => {}
            Err(e) => return Err(e),
        }
    }
    Ok(have)
}
