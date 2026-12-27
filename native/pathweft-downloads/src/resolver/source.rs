//! What a link of a check is known by outside of it (docs/DOWNLOADS-PARITY.md, "A repeated key"): a keyed hash of what was given - the link
//! as it was typed, or the bytes of the file - and of the place and name found inside it. It is the same in the next check and tells nothing
//! about the link; two different files never share one.

use super::{Found, Request, text};
use hmac::{Hmac, KeyInit, Mac};
use sha2::{Digest, Sha256};
use std::collections::HashMap;
use std::path::Path;

/// The secret the sources are made with. It stays in the service's folder.
pub fn secret(downloads_dir: &Path) -> Result<Vec<u8>, String> {
    let file = downloads_dir.join("sources.key");
    match std::fs::read(&file) {
        Ok(key) if key.len() == 32 => return Ok(key),
        // Any other error may pass, and a new secret would make every known link a new one.
        Err(e) if e.kind() != std::io::ErrorKind::NotFound => return Err(format!("sources.key cannot be read: {e}")),
        _ => {}
    }
    let key = rand::random::<[u8; 32]>();
    let new = file.with_extension("new");
    std::fs::write(&new, key).and_then(|()| std::fs::rename(&new, &file)).map_err(|e| format!("sources.key cannot be written: {e}"))?;
    Ok(key.to_vec())
}

/// The given links and files of a check, in the order the links found are counted from.
pub(super) struct Given {
    secret: Vec<u8>,
    parts: Vec<Vec<u8>>,
}

impl Given {
    pub(super) fn of(request: &Request) -> Self {
        let files = request.files.iter().map(|(_, bytes)| [b"file".as_slice(), Sha256::digest(bytes).as_slice()].concat());
        let links = text::links_in_text(&request.text).into_iter().map(|link| [b"link".as_slice(), link.as_bytes()].concat());
        Self { secret: request.secret.clone(), parts: files.chain(links).collect() }
    }

    /// One for each of these, in their order.
    pub(super) fn sources(&self, found: &[Found]) -> Vec<String> {
        let mut met: HashMap<Vec<u8>, u32> = HashMap::new();
        found.iter().map(|f| {
            let mut whole = Vec::new();
            let given = f.order.first().and_then(|n| self.parts.get(*n as usize)).map_or(&[][..], Vec::as_slice);
            let names = f.folder.iter().chain(&f.name).map(String::as_bytes);
            for part in std::iter::once(given).chain(names) {
                whole.extend((part.len() as u64).to_le_bytes());
                whole.extend(part);
            }
            // Two of one name in one place are told apart by their order there.
            let again = met.entry(whole.clone()).or_default();
            whole.extend(again.to_le_bytes());
            *again += 1;
            let mut hash = Hmac::<Sha256>::new_from_slice(&self.secret).expect("a key of any length");
            hash.update(&whole);
            hex::encode(&hash.finalize().into_bytes()[..16])
        }).collect()
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn request(text: &str, files: &[&[u8]]) -> Request {
        Request { text: text.into(), files: files.iter().map(|b| ("a.torrent".into(), b.to_vec())).collect(), secret: b"secret".to_vec(), ..Default::default() }
    }

    fn found(order: &[u32], folder: &[&str], name: &str) -> Found {
        Found { order: order.to_vec(), folder: folder.iter().map(|f| f.to_string()).collect(), name: Some(name.into()), ..Default::default() }
    }

    #[test]
    fn a_source_is_the_same_in_the_next_check_and_of_one_file_only() {
        let all = [found(&[0], &[], "t"), found(&[1], &[], "t"), found(&[2, 0], &["x"], "a"), found(&[2, 1], &["x"], "a"), found(&[2, 2], &[], "xa")];
        let one = Given::of(&request("https://a.example/s", &[b"one", b"two"])).sources(&all);
        assert_eq!(one, Given::of(&request("https://a.example/s", &[b"one", b"two"])).sources(&all));
        assert_eq!(one.iter().collect::<std::collections::HashSet<_>>().len(), all.len());
        // The place among the given ones does not matter, what was given does.
        let turned = Given::of(&request("https://a.example/s", &[b"two", b"one"])).sources(&all);
        assert_eq!((&turned[0], &turned[1]), (&one[1], &one[0]));
        let other = Given::of(&request("https://a.example/other", &[b"one", b"two"])).sources(&all);
        assert!(other[..2] == one[..2] && other[2..].iter().all(|s| !one.contains(s)));
        // Nobody without the secret can test a link against it.
        let mut r = request("https://a.example/s", &[b"one", b"two"]);
        r.secret = b"another".to_vec();
        assert!(Given::of(&r).sources(&all).iter().all(|s| !one.contains(s)));
    }
}
