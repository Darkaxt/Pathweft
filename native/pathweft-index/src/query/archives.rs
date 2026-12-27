//! Searching inside archives (SPEC IDX-24): how an entry uses its record, how a
//! query is narrowed to one archive, and what a hit says about its archive.
//!
//! Each archive's listing is a small store of its own, read from disk when a
//! query needs it (SPEC IDX-26). What the query says about paths is settled
//! per archive first, so archives outside the searched folder are not read; of
//! the others the names are read first, and the rest only if they can match.

use super::{eval, fold_path, path_term, simplify, Cand, Exec, Matcher, Node, Top, Worker};
use crate::protocol::{ArchiveSum, Hit, Stamp};
use crate::store::image::TOP;
use crate::store::{Store, ATTR_DIRECTORY};
use memchr::memmem::Finder;
use std::collections::{HashMap, HashSet};
use std::sync::atomic::{AtomicBool, AtomicUsize, Ordering};

/// Slot number of archive listings, which are no volume or folder root.
pub const ARCHIVE_SLOT: usize = u32::MAX as usize;

/// Archives a thread takes at a time: neighbours on disk are read together.
const TAKE: usize = 64;
/// Unpacking listings takes most of the time and gains from more threads than
/// a scan of what is in memory.
const THREADS: usize = 16;

/// How an archive entry uses its record (SPEC IDX-24): `ctime` holds the
/// entry's number in the listing (low half) and its CRC32 (high half), and
/// these bits are in `attrs`.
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

/// Where a source keeps the image of a listing (`store::image`): the names, then
/// the entries.
#[derive(Debug, Clone, Copy, Default, PartialEq)]
pub struct ImageAt {
    /// 0: there is none.
    pub at: u64,
    pub names: u32,
    pub entries: u32,
    pub key: u64,
}

impl ImageAt {
    pub fn len(&self) -> usize {
        self.names as usize + self.entries as usize
    }

    pub fn is_empty(&self) -> bool {
        self.at == 0
    }
}

#[derive(Debug, Clone)]
pub struct ArchiveInfo {
    pub id: i64,
    pub path: String,
    pub entries: u32,
    /// Memory of the listing in the cache, without the path; `u64::MAX`: not known yet.
    pub bytes: u64,
    pub image: ImageAt,
    /// The archive file when this listing was read, which may no longer be the
    /// file at `path`; none when it changed meanwhile.
    pub read: Option<Stamp>,
}

/// An entry whose details are wanted, as the search found it.
#[derive(Debug, Clone, Copy)]
pub struct Wanted<'a> {
    pub archive: i64,
    /// Its number in the listing.
    pub entry: u32,
    /// Its path in the archive.
    pub path: &'a str,
    pub crc: Option<u32>,
}

/// What an archive stores for one entry.
#[derive(Debug, Clone, Default)]
pub struct ArchiveDetail {
    pub stored: String,
    pub sum: Option<ArchiveSum>,
}

/// Where listings come from. From the making of a view until its last use the
/// listings, their stamps, details and checksums stay as they are.
pub trait ArchiveSource: Sync {
    /// Details of entries; none for one that is stored as another entry than
    /// the search found, which the source then sees to.
    fn details(&self, wanted: &[Wanted]) -> Vec<Option<ArchiveDetail>>;
    /// Entries with this BLAKE2sp checksum, as (archive id, entry number).
    fn blake2sp(&self, value: &str) -> Result<Vec<(i64, u32)>, String>;
    /// Whether listings of this many bytes together fit in the cache.
    fn fits(&self, bytes: u64) -> bool;
    /// Gives `work`, one thread of a search, a reader of listings. `keep`: the
    /// search is limited to a branch, which the cache should hold (SPEC IDX-26).
    fn read(&self, keep: bool, work: &mut dyn FnMut(&mut dyn ArchiveReader) -> Result<(), String>) -> Result<(), String>;
}

pub trait ArchiveReader {
    /// Gives `found` the listings of `wanted`, which is in the order of ids,
    /// each with its position there. With `may`, only those are read of whose
    /// names (`\0name\0name\0`, lowercase) it does not say that none can match.
    fn read(&mut self, wanted: &[&ArchiveInfo], may: Option<&dyn Fn(usize, &[u8]) -> bool>, found: &mut dyn FnMut(usize, &Store)) -> Result<(), String>;
}

/// The archives as one caller sees them.
pub struct ArchiveView<'a> {
    pub list: &'a [ArchiveInfo],
    /// Per position in `list`: whether the caller may read the archive.
    pub allowed: Vec<bool>,
    pub source: &'a dyn ArchiveSource,
}

pub(super) fn uses_sums(n: &Node) -> bool {
    match n {
        Node::And(v) | Node::Or(v) => v.iter().any(uses_sums),
        Node::Not(x) => uses_sums(x),
        Node::Crc(_) | Node::Blake(_) => true,
        _ => false,
    }
}

/// Replaces `blake2sp:` by the entries that have it, and terms about what a
/// file holds or when it was created, which never match an entry.
pub(super) fn find_sums(node: &mut Node, source: &dyn ArchiveSource) -> Result<(), String> {
    let found = match &*node {
        Node::Content(_) | Node::Magic(_) | Node::Mismatch | Node::Date { created: true, .. } => Node::Never,
        Node::Blake(value) => {
            let mut by: HashMap<i64, HashSet<u32>> = HashMap::new();
            for (id, i) in source.blake2sp(value)? {
                by.entry(id).or_default().insert(i);
            }
            Node::Entries(by)
        }
        _ => match node {
            Node::And(v) | Node::Or(v) => return v.iter_mut().try_for_each(|x| find_sums(x, source)),
            Node::Not(x) => return find_sums(x, source),
            _ => return Ok(()),
        },
    };
    *node = found;
    Ok(())
}

/// Whether `node` means something else in each archive.
fn differs(n: &Node) -> bool {
    match n {
        Node::And(v) | Node::Or(v) => v.iter().any(differs),
        Node::Not(x) => differs(x),
        Node::Text(t) => path_term(t).is_some(),
        Node::Parent(_) | Node::Entries(_) => true,
        _ => false,
    }
}

/// Whether a search is limited to a branch: a folder, an archive or a folder
/// in one.
fn limited(n: &Node) -> bool {
    match n {
        Node::And(v) => v.iter().any(limited),
        Node::Or(v) => !v.is_empty() && v.iter().all(limited),
        Node::Text(t) => path_term(t).is_some(),
        Node::Parent(_) => true,
        _ => false,
    }
}

/// `node` for the archive `a`. Folder paths may lie above it, name it, or lie
/// inside it; the last needs its entries (`st`) and stays as it is without.
fn narrow(node: &Node, a: &ArchiveInfo, st: Option<&Store>) -> Node {
    enum At {
        Outside,
        Above,
        Same,
        Inside,
    }
    let own = fold_path(&a.path);
    let place = |p: &str| {
        let p = fold_path(p);
        let under = |p: &str, dir: &str| p.len() > dir.len() && p.starts_with(dir) && p.as_bytes()[dir.len()] == b'\\';
        if p == own {
            At::Same
        } else if under(&own, &p) {
            At::Above
        } else if under(&p, &own) {
            At::Inside
        } else {
            At::Outside
        }
    };
    let any = |v: Vec<Node>| if v.is_empty() { Node::Never } else { Node::Or(v) };
    match node {
        Node::And(v) => Node::And(v.iter().map(|x| narrow(x, a, st)).collect()),
        Node::Or(v) => Node::Or(v.iter().map(|x| narrow(x, a, st)).collect()),
        Node::Not(x) => Node::Not(Box::new(narrow(x, a, st))),
        Node::Entries(by) => by.get(&a.id).map_or(Node::Never, |s| Node::Numbers(s.clone())),
        Node::Parent(p) => match (place(p), st) {
            (At::Same, _) => Node::Children { slot: ARCHIVE_SLOT, rec: TOP },
            (At::Inside, None) => node.clone(),
            (At::Inside, Some(st)) => any(records_at(st, p, true).into_iter().map(|rec| Node::Children { slot: ARCHIVE_SLOT, rec }).collect()),
            _ => Node::Never,
        },
        Node::Text(t) => match path_term(t) {
            None => node.clone(),
            Some((p, below)) => match (place(&p), st) {
                (At::Above | At::Same, _) if below => Node::All,
                (At::Inside, None) => node.clone(),
                (At::Inside, Some(st)) if below => any(records_at(st, &p, true).into_iter().map(|rec| Node::Subtree { slot: ARCHIVE_SLOT, rec }).collect()),
                (At::Inside, Some(st)) => Node::InSet(records_at(st, &p, false).into_iter().map(|r| (ARCHIVE_SLOT, r)).collect()),
                _ => Node::Never,
            },
        },
        _ => node.clone(),
    }
}

/// The entries at `path`; an archive can have several of one name.
fn records_at(st: &Store, path: &str, dirs_only: bool) -> Vec<u32> {
    let target = fold_path(path);
    let last = target.rsplit('\\').next().unwrap_or_default();
    let mut full = String::new();
    (TOP + 1..st.recs.len() as u32)
        .filter(|&r| {
            // An entry deeper than folders are made for has a path as its name.
            let name = st.name(r).to_lowercase();
            let name = name.trim_end_matches('\\');
            st.get(r).is_some_and(|x| x.is_dir() || !dirs_only) && name.rsplit('\\').next() == Some(last) && st.full_path(r, &mut full) && fold_path(&full) == target
        })
        .collect()
}

/// What the names of an archive must hold for a query to match any entry.
/// It may let archives through that do not match, never the reverse.
enum Names {
    Any,
    None,
    Has(Box<Finder<'static>>),
    AllOf(Vec<Names>),
    OneOf(Vec<Names>),
}

impl Names {
    fn of(n: &Node) -> Names {
        let has = |b: &[u8]| if b.is_empty() { Names::Any } else { Names::Has(Box::new(Finder::new(b).into_owned())) };
        match n {
            Node::Never => Names::None,
            Node::And(v) => Names::AllOf(v.iter().map(Names::of).collect()),
            Node::Or(v) => Names::OneOf(v.iter().map(Names::of).collect()),
            // Lowercase of other scripts can depend on the letters around.
            Node::Ext(list) if list.iter().all(|e| e.is_ascii()) => Names::OneOf(list.iter().map(|e| if e.is_empty() { Names::Any } else { has(format!(".{e}\0").as_bytes()) }).collect()),
            Node::Text(t) if !t.on_path => {
                let needle = match &t.m {
                    Matcher::Regex(_) => return Names::Any,
                    Matcher::Glob(p) => p.split(|b| matches!(b, b'*' | b'?')).max_by_key(|x| x.len()).unwrap_or_default(),
                    Matcher::Sub(n) | Matcher::Exact(n) | Matcher::Word(n) => n,
                };
                match t.case {
                    true if needle.is_ascii() => has(&needle.to_ascii_lowercase()),
                    true => Names::Any,
                    false => has(needle),
                }
            }
            _ => Names::Any,
        }
    }

    /// Whether every archive gets through, so the names need not be read.
    fn any(&self) -> bool {
        match self {
            Names::Any => true,
            Names::None | Names::Has(_) => false,
            Names::AllOf(v) => v.iter().all(Names::any),
            Names::OneOf(v) => v.iter().any(Names::any),
        }
    }

    fn may(&self, names: &[u8]) -> bool {
        match self {
            Names::Any => true,
            Names::None => false,
            Names::Has(f) => f.find(names).is_some(),
            Names::AllOf(v) => v.iter().all(|x| x.may(names)),
            Names::OneOf(v) => v.iter().any(|x| x.may(names)),
        }
    }
}

impl Exec<'_> {
    /// Searches the listings of the archives the caller may read.
    pub(super) fn archives(&self, v: &ArchiveView) -> Result<Vec<Worker>, String> {
        let each = differs(self.node);
        let mut jobs: Vec<(u32, Option<Node>)> = Vec::new();
        for (i, a) in v.list.iter().enumerate().filter(|(i, _)| v.allowed[*i]) {
            let own = each.then(|| simplify(narrow(self.node, a, None)));
            if !matches!(own, Some(Node::Never)) {
                jobs.push((i as u32, own));
            }
        }
        if jobs.is_empty() {
            return Ok(Vec::new());
        }
        // Of a branch larger than the cache nothing would still be there for the
        // next search, and reading it whole takes longer.
        let keep = limited(self.node) && v.source.fits(jobs.iter().map(|j| &v.list[j.0 as usize]).fold(0, |n, a| n.saturating_add(a.bytes).saturating_add(a.path.len() as u64)));
        let names = Names::of(self.node);
        let (next, failed) = (AtomicUsize::new(0), AtomicBool::new(false));
        let work = |w: &mut Worker, reader: &mut dyn ArchiveReader| -> Result<(), String> {
            let mut scratch = String::new();
            loop {
                let from = next.fetch_add(TAKE, Ordering::Relaxed);
                if from >= jobs.len() || failed.load(Ordering::Relaxed) {
                    return Ok(());
                }
                let jobs = &jobs[from..(from + TAKE).min(jobs.len())];
                let wanted: Vec<&ArchiveInfo> = jobs.iter().map(|j| &v.list[j.0 as usize]).collect();
                let own: Vec<Option<Names>> = jobs.iter().map(|j| j.1.as_ref().map(Names::of)).collect();
                let filter = |i: usize| own[i].as_ref().unwrap_or(&names);
                let may = |i: usize, n: &[u8]| filter(i).may(n);
                let all = (0..jobs.len()).all(|i| filter(i).any());
                reader.read(&wanted, if all { None } else { Some(&may) }, &mut |i, st| {
                    let full = jobs[i].1.is_some().then(|| simplify(narrow(self.node, wanted[i], Some(st))));
                    let exec = Exec { node: full.as_ref().unwrap_or(self.node), archive: Some(jobs[i].0), ..*self };
                    for r in TOP + 1..st.recs.len() as u32 {
                        exec.consider(w, &mut scratch, st, ARCHIVE_SLOT, r);
                    }
                })?;
            }
        };
        let threads = std::thread::available_parallelism().map_or(4, |n| n.get()).min(THREADS).min(jobs.len().div_ceil(TAKE));
        std::thread::scope(|scope| {
            let threads: Vec<_> = (0..threads)
                .map(|_| {
                    scope.spawn(|| {
                        let mut w = Worker::new();
                        let done = v.source.read(keep, &mut |reader| work(&mut w, reader));
                        done.inspect_err(|_| failed.store(true, Ordering::Relaxed)).map(|()| w)
                    })
                })
                .collect();
            threads.into_iter().map(|h| h.join().unwrap()).collect()
        })
    }
}

/// Fills in the hits of `page` that are archive entries.
pub(super) fn archive_page(page: &[&Top], v: &ArchiveView, node: &Node, hits: &mut [Option<Hit>]) -> Result<(), String> {
    // Per hit: archive, entry number, where its path in the archive starts, CRC32.
    let mut found: Vec<(usize, i64, u32, usize, Option<u32>)> = Vec::new();
    let mut by: HashMap<u32, Vec<usize>> = HashMap::new();
    for (i, t) in page.iter().enumerate().filter(|(_, t)| t.slot as usize == ARCHIVE_SLOT) {
        by.entry(t.at).or_default().push(i);
    }
    if by.is_empty() {
        return Ok(());
    }
    let mut path = String::new();
    // The search has put in the cache what belongs there.
    v.source.read(false, &mut |reader| {
        for (at, hit) in &by {
            let a = &v.list[*at as usize];
            reader.read(&[a], None, &mut |_, st| {
                let own = simplify(narrow(node, a, Some(st)));
                for &i in hit {
                    // The source keeps its listings as they are during a search
                    // (issue 508); only one found damaged since is missing.
                    let r = page[i].r;
                    let Some(rec) = st.get(r).filter(|x| x.parent != st.root) else { continue };
                    let mut c = Cand { st, slot: ARCHIVE_SLOT, r, rec, name: st.name(r), path: None };
                    if !eval(&own, &mut c) || !st.full_path(r, &mut path) {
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
                        let crc = (rec.attrs & entry::CRC != 0).then_some((rec.ctime >> 32) as u32);
                        found.push((i, a.id, rec.ctime as u32, a.path.len() + 1, crc));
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
            })?;
        }
        Ok(())
    })?;
    let path = |i: usize, from: usize| hits[i].as_ref().and_then(|h| h.path.get(from..)).unwrap_or_default();
    let wanted: Vec<Wanted> = found.iter().map(|&(i, archive, entry, from, crc)| Wanted { archive, entry, path: path(i, from), crc }).collect();
    let details = v.source.details(&wanted);
    for ((i, ..), d) in found.into_iter().zip(details) {
        let (Some(Hit { archive: Some(about), .. }), Some(d)) = (&mut hits[i], d) else { continue };
        about["stored"] = d.stored.into();
        if let Some(s) = d.sum {
            about["sum"] = serde_json::json!({"algo": s.algo, "value": s.value});
        }
    }
    Ok(())
}
