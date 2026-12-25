//! AMB-11: everything that is set, in one file. Each part has a revision, so a page that shows an older state cannot overwrite a
//! newer one, and a file that was changed by hand is never overwritten without a word.
use crate::config::refused;
use serde_json::{Map, Value};
use std::{collections::BTreeMap, fs, io, path::PathBuf};

pub struct Store {
    path: PathBuf,
    all: Map<String, Value>,
    /// The file as we know it. `None`: there was none.
    disk: Option<Vec<u8>>,
    revisions: BTreeMap<&'static str, u64>,
}

fn read(path: &std::path::Path) -> io::Result<Option<Vec<u8>>> {
    match fs::read(path) {
        Err(e) if e.kind() == io::ErrorKind::NotFound => Ok(None),
        other => other.map(Some),
    }
}

impl Store {
    /// A file that is not readable is an error, and stays as it is.
    pub fn open(path: PathBuf) -> io::Result<Self> {
        let disk = read(&path)?;
        let all = match &disk {
            None => Map::new(),
            Some(data) => serde_json::from_slice(data).map_err(|_| refused("the settings file is not readable"))?,
        };
        Ok(Self { path, all, disk, revisions: BTreeMap::new() })
    }

    pub fn get(&self, part: &str) -> Option<&Value> {
        self.all.get(part)
    }

    pub fn revision(&self, part: &'static str) -> u64 {
        self.revisions.get(part).copied().unwrap_or(1)
    }

    /// Either all of it is on the disk, or nothing has changed.
    pub fn set(&mut self, part: &'static str, value: Value) -> io::Result<()> {
        if self.all.get(part) == Some(&value) {
            return Ok(());
        }
        if read(&self.path)? != self.disk {
            return Err(refused("the settings file was changed by another program; start the ambient lights again to use it"));
        }
        let mut next = self.all.clone();
        next.insert(part.to_owned(), value);
        let data = serde_json::to_vec_pretty(&next)?;
        if let Some(folder) = self.path.parent() {
            fs::create_dir_all(folder)?;
        }
        crate::replace(&self.path, &data)?;
        (self.all, self.disk) = (next, Some(data));
        *self.revisions.entry(part).or_insert(1) += 1;
        Ok(())
    }
}

/// A folder of a test that is gone afterwards.
#[cfg(test)]
pub(crate) struct Scratch(pub PathBuf);

#[cfg(test)]
impl Scratch {
    pub(crate) fn new(name: &str) -> Self {
        let folder = std::env::temp_dir().join(format!("pathweft-lights-{name}-{}", std::process::id()));
        fs::create_dir_all(&folder).unwrap();
        Self(folder)
    }
    pub(crate) fn store(&self) -> Store {
        Store::open(self.0.join("lights.json")).unwrap()
    }
}

#[cfg(test)]
impl Drop for Scratch {
    fn drop(&mut self) {
        let _ = fs::remove_dir_all(&self.0);
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::json;

    #[test]
    fn parts_are_kept_apart_and_counted() {
        let scratch = Scratch::new("store-parts");
        let mut store = scratch.store();
        assert!(store.get("awake").is_none());
        store.set("awake", json!({"mode": "off"})).unwrap();
        store.set("awake", json!({"mode": "off"})).unwrap();
        store.set("screen", json!({"managed": true})).unwrap();
        assert_eq!((store.revision("awake"), store.revision("screen"), store.revision("lights")), (2, 2, 1));
        let again = scratch.store();
        assert_eq!((again.get("awake"), again.get("screen")), (Some(&json!({"mode": "off"})), Some(&json!({"managed": true}))));
    }

    #[test]
    fn a_file_changed_by_hand_is_not_overwritten() {
        let scratch = Scratch::new("store-hand");
        let mut store = scratch.store();
        store.set("awake", json!(1)).unwrap();
        fs::write(scratch.0.join("lights.json"), b"{\"awake\": 7}").unwrap();
        assert!(store.set("awake", json!(2)).is_err());
        assert_eq!((store.get("awake"), store.revision("awake")), (Some(&json!(1)), 2));
        assert_eq!(scratch.store().get("awake"), Some(&json!(7)));
        fs::write(scratch.0.join("lights.json"), b"{broken").unwrap();
        assert!(Store::open(scratch.0.join("lights.json")).is_err());
        assert_eq!(fs::read(scratch.0.join("lights.json")).unwrap(), b"{broken");
    }
}
