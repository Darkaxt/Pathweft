//! Searching inside archives (SPEC IDX-24): how an entry uses its record, the
//! terms that work differently there, and what a hit says about its archive.

use super::{eval, fold_path, path_term, Cand, Node, StoreRef, Top};
use crate::protocol::{ArchiveSum, Hit, Stamp};
use crate::store::ATTR_DIRECTORY;
use std::collections::{HashMap, HashSet};

/// Slot number of the archive store, which is no volume or folder root.
pub const ARCHIVE_SLOT: usize = u32::MAX as usize;

/// How an archive entry uses its record (SPEC IDX-24): `sec` is the archive's
/// position in `ArchiveView::list`, `ctime` holds the entry's number in the
/// listing (low half) and its CRC32 (high half), and these bits are in `attrs`.
pub mod entry {
    pub const ENCRYPTED: u32 = 1 << 16;
    pub const LINK: u32 = 1 << 17;
    pub const UNSAFE: u32 = 1 << 18;
    pub const DUPLICATE: u32 = 1 << 19;
    /// The stored time had no zone; `mtime` is converted from local time.
    pub const LOCAL: u32 = 1 << 20;
    pub const CRC: u32 = 1 << 21;
    /// A folder the archive does not list itself.
    pub const IMPLIED: u32 = 1 << 22;
    pub const FLAGS: [(u32, &str); 4] = [(ENCRYPTED, "encrypted"), (LINK, "link"), (UNSAFE, "unsafe"), (DUPLICATE, "duplicate")];
}

#[derive(Debug, Clone)]
pub struct ArchiveInfo {
    pub id: i64,
    pub path: String,
    /// The archive file when this listing was read, which may no longer be the
    /// file at `path`; none when it changed meanwhile.
    pub read: Option<Stamp>,
    /// The archive's own record, parent of its top entries; never a hit.
    pub rec: u32,
}

/// What an archive stores for one entry.
#[derive(Debug, Clone, Default)]
pub struct ArchiveDetail {
    pub path: String,
    pub stored: String,
    pub sum: Option<ArchiveSum>,
}

pub trait ArchiveDetails: Sync {
    /// Details of entries given as (archive id, entry number).
    fn details(&self, wanted: &[(i64, u32)]) -> Vec<Option<ArchiveDetail>>;
    /// Entries with this BLAKE2sp checksum, as (archive id, entry number).
    fn blake2sp(&self, value: &str) -> Result<Vec<(i64, u32)>, String>;
}

/// The archive store as one caller sees it.
pub struct ArchiveView<'a> {
    pub store: StoreRef,
    pub list: &'a [Option<ArchiveInfo>],
    /// Per position in `list`: whether the caller may read the archive.
    pub allowed: Vec<bool>,
    pub details: &'a dyn ArchiveDetails,
}

pub(super) fn uses_sums(n: &Node) -> bool {
    match n {
        Node::And(v) | Node::Or(v) => v.iter().any(uses_sums),
        Node::Not(x) => uses_sums(x),
        Node::Crc(_) | Node::Blake(_) => true,
        _ => false,
    }
}

/// Resolves a query for the archive store: folder paths may lie above an
/// archive, name it, or lie inside it, and terms about what a file holds or
/// when it was created never match an entry.
pub(super) fn resolve_archives(node: &mut Node, v: &ArchiveView) -> Result<(), String> {
    match node {
        Node::And(items) | Node::Or(items) => return items.iter_mut().try_for_each(|x| resolve_archives(x, v)),
        Node::Not(x) => return resolve_archives(x, v),
        _ => {}
    }
    let resolved = match &*node {
        Node::Content(_) | Node::Magic(_) | Node::Mismatch | Node::Date { created: true, .. } => Node::Never,
        Node::Blake(value) => {
            let at: HashMap<i64, u32> = v.list.iter().enumerate().filter_map(|(i, a)| Some((a.as_ref()?.id, i as u32))).collect();
            Node::Entries(v.details.blake2sp(value)?.into_iter().filter_map(|(id, i)| Some((*at.get(&id)?, i))).collect())
        }
        Node::Parent(p) => {
            let (_, own, inside) = archives_at(v, p, true);
            let parents: Vec<Node> = own.into_iter().chain(inside).map(|rec| Node::Children { slot: ARCHIVE_SLOT, rec }).collect();
            if parents.is_empty() { Node::Never } else { Node::Or(parents) }
        }
        Node::Text(t) => match path_term(t) {
            Some((p, true)) => {
                let (below, own, inside) = archives_at(v, &p, true);
                let mut any: Vec<Node> = own.into_iter().chain(inside).map(|rec| Node::Subtree { slot: ARCHIVE_SLOT, rec }).collect();
                if !below.is_empty() {
                    any.push(Node::InArchives(below));
                }
                if any.is_empty() { Node::Never } else { Node::Or(any) }
            }
            Some((p, false)) => Node::InSet(archives_at(v, &p, false).2.into_iter().map(|r| (ARCHIVE_SLOT, r)).collect()),
            None => return Ok(()),
        },
        _ => return Ok(()),
    };
    *node = resolved;
    Ok(())
}

/// Archives below folder `path` (positions in the list), the record of the
/// archive that is `path`, and the entries at `path` inside an archive.
fn archives_at(v: &ArchiveView, path: &str, dirs_only: bool) -> (HashSet<u32>, Option<u32>, Vec<u32>) {
    let target = fold_path(path);
    let (mut below, mut own, mut holder) = (HashSet::new(), None, None);
    for (i, a) in v.list.iter().enumerate() {
        let Some(a) = a else { continue };
        let p = fold_path(&a.path);
        let under = |p: &str, dir: &str| p.len() > dir.len() && p.starts_with(dir) && p.as_bytes()[dir.len()] == b'\\';
        if p == target {
            own = Some(a.rec);
        } else if under(&p, &target) {
            below.insert(i as u32);
        } else if under(&target, &p) {
            holder = Some((i as u32, a.rec));
        }
    }
    let mut inside = Vec::new();
    if let Some((i, rec)) = holder {
        let st = v.store.store.read().unwrap();
        let mut full = String::new();
        for (r, x) in st.recs.iter().enumerate() {
            let r = r as u32;
            if x.live() && x.sec == i && r != rec && r != st.root && (x.is_dir() || !dirs_only) && st.full_path(r, &mut full) && fold_path(&full) == target {
                inside.push(r);
            }
        }
    }
    (below, own, inside)
}

/// Fills in the hits of `page` that are archive entries.
pub(super) fn archive_page(page: &[&Top], v: &ArchiveView, node: &Node, hits: &mut [Option<Hit>]) {
    let mut wanted: Vec<(usize, (i64, u32))> = Vec::new();
    {
        let st = v.store.store.read().unwrap();
        let mut path = String::new();
        for (i, t) in page.iter().enumerate().filter(|(_, t)| t.slot as usize == ARCHIVE_SLOT) {
            let Some(rec) = st.get(t.r) else { continue };
            let Some(Some(a)) = v.list.get(rec.sec as usize) else { continue };
            let mut c = Cand { st: &st, slot: ARCHIVE_SLOT, r: t.r, rec, name: st.name(t.r), path: None };
            if !eval(node, &mut c) || !st.full_path(t.r, &mut path) {
                continue;
            }
            let flags: Vec<&str> = entry::FLAGS.iter().filter(|(bit, _)| rec.attrs & bit != 0).map(|(_, name)| *name).collect();
            let mut about = serde_json::json!({"id": a.id, "path": a.path, "zone": if rec.attrs & entry::LOCAL != 0 { "local" } else { "utc" }, "flags": flags});
            if let Some(read) = a.read {
                about["size"] = read.size.into();
                about["modified"] = read.modified.into();
            } else {
                about["unstable"] = true.into();
            }
            if rec.attrs & entry::IMPLIED == 0 {
                about["index"] = (rec.ctime as u32).into();
                wanted.push((i, (a.id, rec.ctime as u32)));
            }
            hits[i] = Some(Hit {
                visible: true,
                path: path.clone(),
                folder: rec.is_dir(),
                size: rec.size as i64,
                modified: rec.mtime,
                created: 0,
                attributes: rec.attrs & ATTR_DIRECTORY,
                locations: None,
                archive: Some(about),
            });
        }
    }
    let keys: Vec<(i64, u32)> = wanted.iter().map(|w| w.1).collect();
    for ((i, _), d) in wanted.into_iter().zip(v.details.details(&keys)) {
        let (Some(Hit { path, archive: Some(about), .. }), Some(d)) = (&mut hits[i], d) else { continue };
        // Only when it still is the same entry: a new listing may have been
        // committed since the search.
        if about["path"].as_str().is_some_and(|a| path.len() == a.len() + 1 + d.path.len() && path.ends_with(&d.path)) {
            about["stored"] = d.stored.into();
            if let Some(s) = d.sum {
                about["sum"] = serde_json::json!({"algo": s.algo, "value": s.value});
            }
        }
    }
}
