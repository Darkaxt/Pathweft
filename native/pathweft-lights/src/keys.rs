//! AMB-23: the pairing keys of network lights, protected for this Windows user and apart from the settings.
use std::{collections::BTreeMap, fmt, fs, io, path::Path, ptr::null, ptr::null_mut};
use windows_sys::Win32::{
    Foundation::LocalFree,
    Security::Cryptography::{CryptProtectData, CryptUnprotectData, CRYPTPROTECT_UI_FORBIDDEN, CRYPT_INTEGER_BLOB},
};

/// A pairing key. It never appears in a message of the program.
#[derive(Clone, PartialEq, Eq)]
pub struct Key(String);

impl Key {
    /// `None`: no such key. It becomes part of a web address, so other signs are not let through.
    pub fn new(text: &str) -> Option<Self> {
        let fine = (1..=128).contains(&text.len()) && text.bytes().all(|b| b.is_ascii_alphanumeric());
        fine.then(|| Self(text.to_owned()))
    }

    pub(crate) fn text(&self) -> &str {
        &self.0
    }
}

impl fmt::Debug for Key {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        f.write_str("Key(hidden)")
    }
}

/// The keys by the name the settings give a light.
pub type Keys = BTreeMap<String, Key>;

/// No file: no keys. A file that another user or PC has protected is an error and stays as it is.
pub fn load(path: &Path) -> io::Result<Keys> {
    let data = match fs::read(path) {
        Err(e) if e.kind() == io::ErrorKind::NotFound => return Ok(Keys::new()),
        other => other?,
    };
    let broken = || io::Error::new(io::ErrorKind::InvalidData, "the stored keys cannot be read");
    let all: BTreeMap<String, String> = serde_json::from_slice(&crypt(&data, false)?).map_err(|_| broken())?;
    all.into_iter().map(|(name, key)| Some((name, Key::new(&key)?))).collect::<Option<_>>().ok_or_else(broken)
}

pub fn save(path: &Path, keys: &Keys) -> io::Result<()> {
    let all: BTreeMap<&str, &str> = keys.iter().map(|(name, key)| (name.as_str(), key.text())).collect();
    let data = crypt(serde_json::to_string(&all)?.as_bytes(), true)?;
    crate::replace(path, &data)
}

fn crypt(data: &[u8], protect: bool) -> io::Result<Vec<u8>> {
    let size = u32::try_from(data.len()).map_err(|_| io::ErrorKind::InvalidInput)?;
    let input = CRYPT_INTEGER_BLOB { cbData: size, pbData: data.as_ptr().cast_mut() };
    let mut output = CRYPT_INTEGER_BLOB { cbData: 0, pbData: null_mut() };
    // SAFETY: the input is only read; the output is copied before it is given back
    unsafe {
        let fine = if protect {
            CryptProtectData(&input, null(), null(), null(), null(), CRYPTPROTECT_UI_FORBIDDEN, &mut output)
        } else {
            CryptUnprotectData(&input, null_mut(), null(), null(), null(), CRYPTPROTECT_UI_FORBIDDEN, &mut output)
        };
        if fine == 0 {
            return Err(io::Error::last_os_error());
        }
        let plain = std::slice::from_raw_parts(output.pbData, output.cbData as usize).to_vec();
        LocalFree(output.pbData.cast());
        Ok(plain)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn keys_come_back_and_are_not_readable_in_the_file() {
        let folder = std::env::temp_dir().join(format!("pathweft-lights-keys-{}", std::process::id()));
        fs::create_dir_all(&folder).unwrap();
        let path = folder.join("keys.bin");
        assert!(load(&path).unwrap().is_empty());
        let keys = Keys::from([("strip".to_owned(), Key::new("abcDEF123456").unwrap())]);
        save(&path, &keys).unwrap();
        save(&path, &keys).unwrap();
        assert!(load(&path).unwrap() == keys);
        let stored = fs::read(&path).unwrap();
        assert!(!stored.windows(6).any(|w| w == b"abcDEF" || w == b"strip\""));
        fs::write(&path, b"something else").unwrap();
        assert!(load(&path).is_err());
        assert_eq!(fs::read(&path).unwrap(), b"something else");
        fs::remove_dir_all(&folder).unwrap();
    }

    #[test]
    fn a_key_is_never_printed_and_never_leaves_its_place_in_an_address() {
        assert_eq!(format!("{:?}", Key::new("secret1")), "Some(Key(hidden))");
        for bad in ["", "a/b", "a b", "a\r\nHost: x"] {
            assert!(Key::new(bad).is_none());
        }
    }
}
