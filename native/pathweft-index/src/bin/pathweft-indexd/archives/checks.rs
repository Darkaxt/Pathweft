//! Check values of the packed rows (SPEC IDX-25). They are written together
//! with the image, from the same rows, so rows that pass are those the image was
//! made of, and nothing in them has to be compared with it (issues 510, 609).
//!
//! `archives.checks` holds the time of the listing they are for, then for each
//! row its first entry and its check value.

use super::db;
use super::search::key;
use pathweft_index::store::image;
use rusqlite::{params, Connection, OptionalExtension};
use std::collections::HashMap;

pub(super) struct Checks {
    key: u64,
    indexed: i64,
    /// `None`: of a listing from before there were any, or by an older version.
    /// `make_images` adds them.
    rows: Option<HashMap<i64, u64>>,
}

impl Checks {
    pub(super) fn load(conn: &Connection, id: i64) -> Result<Checks, String> {
        let mut st = conn.prepare("SELECT indexed, checks FROM archives WHERE id = ?1").map_err(db)?;
        let found = st.query_row([id], |r| Ok((r.get(0)?, r.get_ref(1)?.as_blob().map(<[u8]>::to_vec).ok()))).optional().map_err(db)?;
        let (indexed, data): (i64, _) = found.unwrap_or_default();
        let rows = data.as_deref().and_then(|d| d.split_first_chunk()).filter(|(of, _)| i64::from_le_bytes(**of) == indexed).map(|(_, d)| {
            let row = |r: &[u8]| Some((u32::from_le_bytes(*r.first_chunk()?) as i64, u64::from_le_bytes(*r.last_chunk()?)));
            d.chunks_exact(12).filter_map(row).collect()
        });
        Ok(Checks { key: key(id, indexed), indexed, rows })
    }

    fn value(&self, first: i64, data: &[u8]) -> u64 {
        image::check(self.key ^ first as u64, data)
    }

    /// Whether the row is as it was written, as far as is known.
    pub(super) fn hold(&self, first: i64, data: &[u8]) -> bool {
        self.rows.as_ref().map_or(true, |r| r.get(&first) == Some(&self.value(first, data)))
    }

    pub(super) fn known(&self) -> bool {
        self.rows.is_some()
    }

    /// The column for a listing of no rows yet.
    pub(super) fn start(&self) -> Vec<u8> {
        self.indexed.to_le_bytes().to_vec()
    }

    pub(super) fn add(&self, to: &mut Vec<u8>, first: i64, data: &[u8]) {
        to.extend_from_slice(&(first as u32).to_le_bytes());
        to.extend_from_slice(&self.value(first, data).to_le_bytes());
    }
}

pub(super) fn save(conn: &Connection, id: i64, checks: &[u8]) -> Result<(), String> {
    conn.execute("UPDATE archives SET checks = ?2 WHERE id = ?1", params![id, checks]).map(|_| ()).map_err(db)
}
