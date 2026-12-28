//! MEGA's keys and the ciphers of its names and node keys. A file itself is decrypted and checked by the engine while it downloads.

use aes::{Aes128, Aes256};
use aes::cipher::{BlockCipherDecrypt, KeyInit};
use base64::Engine;
use base64::alphabet::URL_SAFE;
use base64::engine::{DecodePaddingMode, GeneralPurpose, GeneralPurposeConfig};
use serde_json::Value;
use std::fmt;

const BASE64: GeneralPurpose = GeneralPurpose::new(
    &URL_SAFE,
    GeneralPurposeConfig::new().with_encode_padding(false).with_decode_allow_trailing_bits(true).with_decode_padding_mode(DecodePaddingMode::Indifferent),
);

/// Base64 as MEGA writes it, in either alphabet and with or without padding.
pub fn decode(text: &str) -> Option<Vec<u8>> {
    let clean: String = text.chars().filter(|c| *c != ',').map(|c| match c { '+' => '-', '/' => '_', c => c }).collect();
    BASE64.decode(clean).ok()
}

pub(super) fn encode(bytes: &[u8]) -> String {
    BASE64.encode(bytes)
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
        block_cipher(&self.parts().0)
    }

    /// The cipher's key, the upper half of its counter, and the value the finished file is checked against.
    pub fn parts(&self) -> ([u8; 16], [u8; 8], [u8; 8]) {
        (std::array::from_fn(|i| self.0[i] ^ self.0[i + 16]), std::array::from_fn(|i| self.0[i + 16]), std::array::from_fn(|i| self.0[i + 24]))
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

    /// The key as a link has it.
    pub fn encode(&self) -> String {
        BASE64.encode(self.0)
    }

    pub fn cipher(&self) -> Aes128 {
        block_cipher(&self.0)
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

pub(super) fn block_cipher(key: &[u8; 16]) -> Aes128 {
    Aes128::new_from_slice(key).expect("16 bytes")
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

/// A link written unreadably: AES-256 in chained blocks, the end filled up as PKCS #7 has it.
pub(super) fn open_link(coded: &str, key: &[u8; 32]) -> Option<String> {
    let coded = decode(coded).filter(|c| !c.is_empty() && c.len() % 16 == 0)?;
    let aes = Aes256::new_from_slice(key).expect("32 bytes");
    let mut last = [0x79, 0xF1, 0x0A, 0x01, 0x84, 0x4A, 0x0B, 0x27, 0xFF, 0x5B, 0x2D, 0x4E, 0x0E, 0xD3, 0x16, 0x3E];
    let mut plain = Vec::new();
    for part in coded.chunks_exact(16) {
        let part = xor([0; 16], part);
        let mut block = part.into();
        aes.decrypt_block(&mut block);
        plain.extend_from_slice(&xor(block.into(), &last));
        last = part;
    }
    let filled = *plain.last()? as usize;
    if filled == 0 || filled > 16 || !plain.ends_with(&vec![filled as u8; filled]) {
        return None;
    }
    plain.truncate(plain.len() - filled);
    String::from_utf8(plain).ok()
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
