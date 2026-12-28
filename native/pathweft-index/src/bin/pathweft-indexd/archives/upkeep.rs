//! Changes to the listings that searches read (SPEC IDX-25, IDX-26): how one is
//! published, search images, and what becomes of damaged listings.

use super::blocks::set_number;
use super::checks;
use super::entries::Item;
use super::memory::{build, Mem};
use super::search::{items, key, DAMAGED};
use super::{db, lock, ArchiveStore, PENDING};
use crate::log::{info, warning};
use pathweft_index::query::ImageAt;
use rusqlite::{params, Connection, OptionalExtension, Row, Transaction};
use std::sync::PoisonError;
use std::time::Instant;

/// The image of a row with its columns `image_at`, `image_names`, `image_entries`
/// and `indexed` from the one numbered `i`; the first is the archive's id.
pub(super) fn image_at(r: &Row, i: usize) -> rusqlite::Result<ImageAt> {
    let at = r.get::<_, i64>(i)?;
    Ok(ImageAt { at: at.max(0) as u64, names: r.get(i + 1)?, entries: r.get(i + 2)?, key: key(r.get(0)?, r.get(i + 3)?) })
}

impl ArchiveStore {
    /// Makes a change that searches see: `work` in the database and `show` in
    /// memory. A search holds `mem` throughout, so the change is committed when
    /// none runs, and each search sees all of it or nothing (issue 508). Only
    /// the commit itself keeps searches waiting.
    pub(super) fn publish<T>(&self, conn: &mut Connection, work: impl FnOnce(&Transaction) -> Result<T, String>, show: impl FnOnce(&mut Mem, &T)) -> Result<T, String> {
        // Writing the log back into the database can take long and is left to
        // the small change after it, for which no search has to wait.
        conn.execute_batch("PRAGMA wal_autocheckpoint=0;").map_err(db)?;
        let done = (|| {
            let tx = conn.transaction().map_err(db)?;
            let t = work(&tx)?;
            let mut m = self.mem.write().unwrap_or_else(PoisonError::into_inner);
            tx.commit().map_err(db)?;
            show(&mut m, &t);
            Ok(t)
        })();
        // SQLite does not write a value that stays the same.
        if let Err(e) = conn.execute_batch("PRAGMA wal_autocheckpoint=1000; UPDATE meta SET value = value + 1 WHERE key = 'published';") {
            warning!("{}", db(e));
        }
        done
    }

    /// Makes the image of a listing. It counts once `point` has written down
    /// where it is; without one, searches read the packed entries.
    fn add_image(&self, id: i64, indexed: i64, items: Vec<Item>) -> Result<(ImageAt, u64), String> {
        let key = key(id, indexed);
        let store = build(&items);
        drop(items);
        let image = store.image(key);
        drop(store);
        let at = self.images.add(&image.names, &image.entries, key).map_err(|e| format!("archive {id}: its search image cannot be written: {e}"))?;
        Ok((at, image.bytes))
    }

    pub(super) fn put_image(&self, tx: &Transaction, id: i64, indexed: i64, items: Vec<Item>) -> Result<(ImageAt, u64), String> {
        let made = self.add_image(id, indexed, items)?;
        Self::point(tx, id, made)?;
        Ok(made)
    }

    fn point(tx: &Transaction, id: i64, (at, bytes): (ImageAt, u64)) -> Result<(), String> {
        tx.prepare("UPDATE archives SET image_at = ?2, image_names = ?3, image_entries = ?4, image_bytes = ?5 WHERE id = ?1")
            .and_then(|mut s| s.execute(params![id, at.at as i64, at.names, at.entries, bytes as i64]))
            .map(|_| ())
            .map_err(db)
    }

    /// Makes the images still missing, with the check values of their rows: of
    /// listings from before there were any, and those found damaged. A listing that cannot be read is asked for again.
    pub fn make_images(&self, stopping: impl Fn() -> bool) -> Result<(), String> {
        let ids: Vec<i64> = {
            let conn = lock(&self.conn);
            for id in std::mem::take(&mut *lock(&self.spoiled)) {
                conn.execute("UPDATE archives SET image_at = 0 WHERE id = ?1", [id]).map_err(db)?;
            }
            let mut st = conn.prepare("SELECT id FROM archives WHERE entries > 0 AND image_at = 0 ORDER BY id").map_err(db)?;
            let v = st.query_map([], |r| r.get(0)).map_err(db)?.collect::<Result<_, _>>().map_err(db)?;
            v
        };
        let t = Instant::now();
        for part in ids.chunks(50) {
            let _c = lock(&self.changes);
            // Only where the images are waits for the others: an unpacked
            // listing can take over a hundred megabytes (issue 592).
            let (mut made, mut end) = (Vec::new(), None);
            for &id in part {
                if stopping() {
                    end = Some(Ok(()));
                    break;
                }
                // On its own, as `list_again` needs `conn` too (issue 507).
                let read = {
                    let conn = lock(&self.conn);
                    // It may have been listed anew or be gone by now.
                    let now: Option<(i64, i64)> = conn.query_row("SELECT entries, indexed FROM archives WHERE id = ?1 AND entries > 0 AND image_at = 0", [id], |r| Ok((r.get(0)?, r.get(1)?))).optional().map_err(db)?;
                    let Some((count, indexed)) = now else { continue };
                    items(&conn, id, count as u64).map(|(v, sums)| (indexed, v, sums))
                };
                let done = match read {
                    Ok((indexed, v, sums)) => self.add_image(id, indexed, v).map(|image| made.push((id, image, sums))),
                    Err(e) if e == DAMAGED => {
                        warning!("archive {id}: {e}; it will be listed again");
                        self.list_again(id)
                    }
                    Err(e) => Err(e),
                };
                if done.is_err() {
                    end = Some(done);
                    break;
                }
            }
            // Those made before a stop or an error count too.
            let point = |tx: &Transaction| {
                made.iter().try_for_each(|(id, image, sums)| {
                    checks::save(tx, *id, sums)?;
                    Self::point(tx, *id, *image)
                })
            };
            self.publish(&mut lock(&self.conn), point, |m, ()| made.iter().for_each(|&(id, (at, bytes), _)| m.imaged(id, at, Some(bytes))))?;
            if let Some(end) = end {
                return end;
            }
        }
        if ids.len() > 1 {
            info!("archives: prepared {} listing(s) for searching in {} ms", ids.len(), t.elapsed().as_millis());
        }
        self.tidy_images()
    }

    /// Writes the file of the images anew once most of it is out of date.
    fn tidy_images(&self) -> Result<(), String> {
        let _c = lock(&self.changes);
        let mut conn = lock(&self.conn);
        let live: Vec<(i64, ImageAt)> = {
            let live: i64 = conn.query_row("SELECT COALESCE(SUM(image_names + image_entries), 0) FROM archives WHERE image_at > 0", [], |r| r.get(0)).map_err(db)?;
            if !self.images.wasteful(live as u64) {
                return Ok(());
            }
            let mut st = conn.prepare("SELECT id, image_at, image_names, image_entries, indexed FROM archives WHERE image_at > 0 ORDER BY id").map_err(db)?;
            let v = st.query_map([], |r| Ok((r.get(0)?, image_at(r, 1)?))).map_err(db)?.collect::<Result<_, _>>().map_err(db)?;
            v
        };
        let (before, copied) = (self.images.len(), self.images.copy(&live).map_err(|e| format!("the search images cannot be written anew: {e}"))?);
        let (number, places) = (copied.number(), copied.places.clone());
        let point = |tx: &Transaction| {
            set_number(tx, number)?;
            tx.execute("UPDATE archives SET image_at = 0", []).map_err(db)?;
            let mut to = tx.prepare("UPDATE archives SET image_at = ?2 WHERE id = ?1").map_err(db)?;
            places.iter().try_for_each(|(id, a)| to.execute(params![id, a.at as i64]).map(|_| ())).map_err(db)
        };
        self.publish(&mut conn, point, |m, ()| {
            places.iter().for_each(|&(id, a)| m.imaged(id, a, None));
            self.images.switch(copied);
        })?;
        info!("archives: search images written anew, {} MB, before {} MB", self.images.len() >> 20, before >> 20);
        Ok(())
    }

    /// Forgets the damaged listing of an archive, so the worker is handed it.
    fn list_again(&self, id: i64) -> Result<(), String> {
        self.publish(
            &mut lock(&self.conn),
            |tx| tx.execute("UPDATE archives SET outcome = NULL, entries = 0, image_at = 0, state = ?2 WHERE id = ?1 AND entries > 0", params![id, PENDING]).map_err(db),
            |m, _| m.remove(id),
        )
        .map(|_| ())
    }

    /// Listings a search found damaged are asked for again.
    pub(super) fn repair(&self) -> Result<(), String> {
        let _c = lock(&self.changes);
        let ids = std::mem::take(&mut *lock(&self.damaged));
        ids.into_iter().try_for_each(|id| self.list_again(id))
    }
}
