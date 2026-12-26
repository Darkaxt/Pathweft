//! A stopped engine row has one replacement owner until the queue is durable.

use super::{Handed, Job, Links, Store};

pub(super) struct Replacement<'a> {
    links: &'a Links,
    gid: &'a str,
}

impl Drop for Replacement<'_> {
    fn drop(&mut self) {
        self.links.again.lock().unwrap_or_else(|e| e.into_inner()).remove(self.gid);
    }
}

impl Links {
    pub(super) fn reserve_replacement<'a>(&'a self, gid: &'a str) -> Option<Replacement<'a>> {
        if !self.again.lock().unwrap_or_else(|e| e.into_inner()).insert(gid.to_string()) {
            return None;
        }
        Some(Replacement { links: self, gid })
    }
}

impl Store {
    pub(super) fn replace_handed(&mut self, gid: &str, make: impl FnOnce(Handed) -> Job, save: impl FnOnce(&Self) -> Result<(), String>) -> Result<(), String> {
        let old = self.downloads.remove(gid).ok_or("This download is no longer waiting for a replacement")?;
        self.jobs.push(make(old.clone()));
        if let Err(e) = save(self) {
            self.jobs.pop();
            self.downloads.insert(gid.to_string(), old);
            return Err(e);
        }
        Ok(())
    }
}
