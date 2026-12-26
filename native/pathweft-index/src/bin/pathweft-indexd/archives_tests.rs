use super::*;
use super::entries::{unpack, Item};
use pathweft_index::protocol::{ArchiveMode, ArchiveSum, Hit, QueryRequest, SortKey};
use pathweft_index::query::{self, query_with, Access, Outcome, StoreRef};
use pathweft_index::store::{Entry, Store, ATTR_DIRECTORY};

const T0: u64 = 134_000_000_000_000_000;
const SLOT: usize = 3;

fn at(size: u64) -> Stamp {
    Stamp { size, modified: T0 }
}

fn file(parent: u32, name: &str, size: u64, dir: bool, sec: u32) -> Entry {
    Entry { parent, name: name.into(), size, mtime: T0, ctime: 1, attrs: if dir { ATTR_DIRECTORY } else { 0x20 }, sec }
}

/// Q:\Docs\{a.zip, b.7z, c.rar, notes.txt} and Q:\Other\d.zip
fn volume() -> StoreRef {
    let mut s = Store::new(5, "Q:", 16);
    s.set(20, Some(&file(5, "Docs", 0, true, 1)));
    s.set(21, Some(&file(5, "Other", 0, true, 1)));
    s.set(30, Some(&file(20, "a.zip", 100, false, 7)));
    s.set(31, Some(&file(20, "b.7z", 50, false, 8)));
    s.set(32, Some(&file(20, "c.rar", 200, false, 7)));
    s.set(33, Some(&file(20, "notes.txt", 5, false, 7)));
    s.set(34, Some(&file(21, "d.zip", 10, false, 7)));
    StoreRef { slot: SLOT, store: Arc::new(RwLock::new(s)) }
}

fn found(sr: &StoreRef, scope: &str) -> Result<Vec<Found>, String> {
    let mut out = Vec::new();
    let r = content::visit(sr, &[scope.to_string()], is_archive, |_, r, rec, p| {
        out.push(Found { path: p.into(), size: rec.size, modified: rec.mtime, attrs: rec.attrs, place: (sr.slot, r), cloud: false });
    });
    r.into_iter().next().unwrap().map(|()| out)
}

fn reconcile(a: &ArchiveStore, sr: &StoreRef) {
    a.reconcile("Q:", found(sr, "Q:")).unwrap();
}

fn ready() -> (ArchiveStore, StoreRef) {
    let (a, sr) = (ArchiveStore::open(None).unwrap(), volume());
    a.scope_add(r"q:\").unwrap();
    let scope = a.scopes().unwrap()[0].path.clone();
    a.reconcile(&scope, found(&sr, &scope)).unwrap();
    (a, sr)
}

struct Who {
    denied: Vec<u32>,
    known: bool,
}

impl Access for Who {
    fn principal(&self) -> &str {
        "S-1-5-21-test"
    }
    fn listable(&self, _slot: usize, sec: u32) -> Option<bool> {
        self.known.then(|| !self.denied.contains(&sec))
    }
}

fn hits_as(a: &ArchiveStore, sr: &StoreRef, q: &str, mode: ArchiveMode, who: &Who) -> Result<Vec<Hit>, String> {
    let mem = a.searchable().unwrap();
    let refs = [sr.clone()];
    let Outcome::Done(view) = mem.view(&refs, who, a) else { panic!("access unknown") };
    let req = QueryRequest { query: q.into(), count: 100, sort: SortKey::Path, archives: mode, ..Default::default() };
    match query_with(&refs, &req, who, None, Some(&view))? {
        Outcome::Done(r) => Ok(r.hits),
        Outcome::NeedAccess(_) => panic!("access unknown"),
    }
}

const ME: Who = Who { denied: Vec::new(), known: true };

fn only(a: &ArchiveStore, sr: &StoreRef, q: &str) -> Vec<String> {
    hits_as(a, sr, q, ArchiveMode::Only, &ME).unwrap().into_iter().map(|h| h.path).collect()
}

/// Leases every archive: path -> (id, lease).
fn lease(a: &ArchiveStore, version: u32) -> HashMap<String, (i64, String)> {
    let (list, _) = a.next(200, version).unwrap();
    list.iter().map(|v| (v["path"].as_str().unwrap().to_string(), (v["id"].as_i64().unwrap(), v["lease"].as_str().unwrap().to_string()))).collect()
}

fn plain(stored: &str, size: u64) -> ArchiveEntry {
    ArchiveEntry { stored: stored.into(), size, modified: T0, ..Default::default() }
}

fn sum(algo: &str, value: &str) -> Option<ArchiveSum> {
    Some(ArchiveSum { algo: algo.into(), value: value.into() })
}

fn commit(id: i64, lease: &str, batches: u32, after: Stamp, outcome: &str) -> ArchiveCommit {
    ArchiveCommit { id, lease: lease.into(), batches, after, outcome: outcome.into(), ..Default::default() }
}

/// Lists one leased archive of `size` bytes completely.
fn list(a: &ArchiveStore, (id, l): &(i64, String), size: u64, entries: Vec<ArchiveEntry>) -> &'static str {
    a.begin(*id, l, 1, at(size)).unwrap();
    a.put(*id, l, 0, entries).unwrap();
    a.commit(&commit(*id, l, 1, at(size), "complete"), Some(at(size))).unwrap()
}

fn info(a: &ArchiveStore, path: &str) -> Value {
    let dir = path.rsplit_once('\\').unwrap().0;
    let all = a.state(dir).unwrap();
    all.as_array().unwrap().iter().find(|v| v["path"] == path).cloned().unwrap_or(Value::Null)
}

fn expire(a: &ArchiveStore, id: i64) {
    lock(&a.leases).get_mut(&id).unwrap().until = Instant::now() - Duration::from_secs(1);
}

const BLAKE: &str = "00112233445566778899aabbccddeeff00112233445566778899aabbccddeeff";

fn sample() -> Vec<ArchiveEntry> {
    vec![
        ArchiveEntry { sum: sum("crc32", "9AE0DAF8"), packed: Some(1100), ..plain("docs/deep/report.pdf", 2048) },
        ArchiveEntry { folder: true, ..plain("docs/", 0) },
        ArchiveEntry { path: Some(r"..\x.dll".into()), flags: vec!["unsafe".into(), "encrypted".into()], sum: sum("blake2sp", BLAKE), ..plain("../x.dll", 10) },
        ArchiveEntry { zone: Some("local".into()), sum: sum("crc32", "00000000"), ..plain("Readme.TXT", 0) },
        ArchiveEntry { flags: vec!["duplicate".into()], ..plain("Readme.TXT", 7) },
        plain("inner.zip", 99),
    ]
}

#[test]
fn archive_names() {
    for n in ["a.zip", "A.ZIP", "b.7z", "c.rar", "d.cbz", "e.cb7", "f.cbr", "a.zip.001", "a.7Z.001", "x.part1.rar", "x.Part001.rar", "ü.part1.rar", "party.rar", "x.partial.rar", "part1.rar"] {
        assert!(is_archive(n), "{n}");
    }
    for n in ["zip", "a.txt", "a.zip.002", "a.001", "a.rar.001", "x.part2.rar", "x.part10.rar", "x.part0.rar", "x.r00", "x.z01", "a.tar.gz", "a.jar", "a.apk", "a.nupkg", ""] {
        assert!(!is_archive(n), "{n}");
    }
}

#[test]
fn entries_survive_packing() {
    let items: Vec<Item> = sample().into_iter().map(|e| check(e, 0).unwrap()).collect();
    let packed = pack(&items);
    assert_eq!(unpack(&packed).unwrap(), items);
    assert_eq!(unpack(&packed[..packed.len() - 1]), None, "cut short");
    assert_eq!(items[0].path, r"docs\deep\report.pdf");
    assert_eq!(items[1].path, "docs");
}

#[test]
fn the_queue_takes_archives_only_smallest_first_local_before_cloud() {
    let (a, sr) = ready();
    let order = |n: u32| -> Vec<String> { a.next(n, 1).unwrap().0.iter().map(|v| v["path"].as_str().unwrap().to_string()).collect() };
    assert_eq!(order(2), [r"Q:\Other\d.zip", r"Q:\Docs\b.7z"]);
    assert_eq!(order(20), [r"Q:\Docs\a.zip", r"Q:\Docs\c.rar"], "leased ones are not handed out twice");
    let (none, wait) = a.next(20, 1).unwrap();
    assert!(none.is_empty() && (500..=601).contains(&wait.unwrap()), "{wait:?}");

    let b = ArchiveStore::open(None).unwrap();
    b.scope_add("Q:").unwrap();
    let mut f = found(&sr, "Q:").unwrap();
    f.iter_mut().filter(|f| f.path.contains("Other")).for_each(|f| f.cloud = true);
    b.reconcile("Q:", Ok(f)).unwrap();
    let list = b.next(20, 1).unwrap().0;
    assert_eq!(list.last().unwrap()["path"], r"Q:\Other\d.zip");
    assert_eq!((&list[0]["cloud"], &list[3]["cloud"]), (&json!(false), &json!(true)));
}

#[test]
fn scopes_absorb_cover_pause_and_go() {
    let a = ArchiveStore::open(None).unwrap();
    a.scope_add(r"Q:\Docs").unwrap();
    a.scope_add("Q:").unwrap();
    assert!(a.scope_add(r"Q:\Other").unwrap().contains("already covered"));
    assert_eq!(a.scopes().unwrap().len(), 1);
    let sr = volume();
    reconcile(&a, &sr);
    a.scope_pause(r"q:\", true).unwrap();
    assert_eq!(a.scopes().unwrap()[0].paused, Some(true));
    assert_eq!(a.next(20, 1).unwrap(), (vec![], None));
    // New archives in a paused scope wait too.
    sr.store.write().unwrap().set(40, Some(&file(21, "new.zip", 1, false, 7)));
    reconcile(&a, &sr);
    assert_eq!(a.next(20, 1).unwrap(), (vec![], None));
    assert_eq!(a.status(1).unwrap()["waiting"], 0);
    a.scope_pause("Q:", false).unwrap();
    let l = lease(&a, 1);
    assert_eq!(l.len(), 5);
    list(&a, &l[r"Q:\Docs\a.zip"], 100, sample());
    assert!(!only(&a, &sr, "report").is_empty());
    assert!(a.scope_pause(r"Q:\Docs", true).is_err(), "not a scope itself");
    assert_eq!(a.scope_remove("Q:").unwrap(), 5);
    assert!(only(&a, &sr, "report").is_empty());
    let rows: i64 = lock(&a.conn).query_row("SELECT (SELECT count(*) FROM rows) + (SELECT count(*) FROM blake)", [], |r| r.get(0)).unwrap();
    assert_eq!(rows, 0);
    let (id, l) = &l[r"Q:\Docs\b.7z"];
    assert_eq!(a.begin(*id, l, 1, at(50)).unwrap_err(), ended(*id), "a removed archive has no lease");
}

#[test]
fn every_state() {
    let (a, sr) = ready();
    let zip = r"Q:\Docs\a.zip";
    let state = |a: &ArchiveStore| info(a, zip)["state"].as_str().unwrap().to_string();
    let set = |size: u64, attrs: u32| sr.store.write().unwrap().set(30, Some(&Entry { attrs, ..file(20, "a.zip", size, false, 7) }));
    assert_eq!(state(&a), "pending");
    for bit in [0x1000, 0x4_0000, 0x40_0000] {
        set(100, 0x20 | bit);
        reconcile(&a, &sr);
        assert_eq!(state(&a), "online_only", "{bit:x}");
        assert!(!lease(&a, 1).contains_key(zip));
        lock(&a.leases).clear();
        set(100, 0x20);
        reconcile(&a, &sr);
        assert_eq!(state(&a), "pending");
    }
    let l = lease(&a, 1);
    assert_eq!(list(&a, &l[zip], 100, sample()), "current");
    reconcile(&a, &sr);
    assert_eq!(state(&a), "current");

    // Changed: the old entries answer until the new listing.
    set(101, 0x20);
    reconcile(&a, &sr);
    assert_eq!(state(&a), "stale");
    assert_eq!(only(&a, &sr, "report"), [r"Q:\Docs\a.zip\docs\deep\report.pdf"]);
    let l = lease(&a, 1);
    assert_eq!(list(&a, &l[zip], 101, vec![plain("new.txt", 1)]), "current");
    assert!(only(&a, &sr, "report").is_empty());
    assert_eq!(only(&a, &sr, "new"), [r"Q:\Docs\a.zip\new.txt"]);

    // Unavailable: kept, but no answer; back at once afterwards.
    a.reconcile("Q:", Err("not there".into())).unwrap();
    assert_eq!(state(&a), "unavailable");
    assert_eq!(a.scopes().unwrap()[0].error.as_deref(), Some("not there"));
    assert!(only(&a, &sr, "new").is_empty());
    assert!(a.next(20, 1).unwrap().0.is_empty());
    reconcile(&a, &sr);
    assert_eq!(state(&a), "current");
    assert_eq!(only(&a, &sr, "new"), [r"Q:\Docs\a.zip\new.txt"]);

    // Moved: the entries go along, without another listing.
    let id = info(&a, zip);
    sr.store.write().unwrap().set(30, Some(&file(21, "moved.zip", 101, false, 7)));
    assert!(only(&a, &sr, "new").is_empty(), "not at its old path");
    assert!(a.mem().misplaced.load(Ordering::Relaxed));
    reconcile(&a, &sr);
    assert_eq!(info(&a, r"Q:\Other\moved.zip")["indexed"], id["indexed"]);
    assert_eq!(only(&a, &sr, "new"), [r"Q:\Other\moved.zip\new.txt"]);

    // Deleted.
    sr.store.write().unwrap().set(30, None);
    reconcile(&a, &sr);
    assert!(only(&a, &sr, "new").is_empty());
    assert_eq!(info(&a, r"Q:\Other\moved.zip"), Value::Null);
}

#[test]
fn leases() {
    let (a, sr) = ready();
    let zip = r"Q:\Docs\a.zip";
    let (id, l) = lease(&a, 1)[zip].clone();
    assert_eq!(a.put(id, &l, 0, vec![]).unwrap_err(), format!("archive {id}: call archive_begin first"));
    let limits = a.begin(id, &l, 1, at(100)).unwrap();
    assert_eq!(limits, json!({"entries": 200_000, "path_bytes": 67_108_864, "batch": 5000, "path_chars": 32_767}));
    // Batches in order only; a refused one changes nothing.
    assert!(a.put(id, &l, 1, vec![plain("x", 1)]).unwrap_err().contains("0 is next"));
    assert_eq!(a.put(id, &l, 0, vec![plain("x", 1)]).unwrap(), 1);
    assert!(a.put(id, &l, 0, vec![plain("x", 1)]).is_err());
    assert!(a.commit(&commit(id, &l, 2, at(100), "complete"), Some(at(100))).is_err(), "a batch is missing");
    assert_eq!(a.put(id, "other", 1, vec![]).unwrap_err(), ended(id));
    // Begun again: starts over.
    a.begin(id, &l, 1, at(100)).unwrap();
    assert_eq!(a.put(id, &l, 0, vec![plain("y", 1)]).unwrap(), 1);
    // The worker dies: its batches go and the archive is handed out again.
    expire(&a, id);
    assert_eq!(a.put(id, &l, 1, vec![]).unwrap_err(), ended(id));
    assert_eq!(a.begin(id, &l, 1, at(100)).unwrap_err(), ended(id));
    assert_eq!(a.commit(&commit(id, &l, 1, at(100), "complete"), Some(at(100))).unwrap_err(), ended(id));
    a.clean().unwrap();
    let staged: i64 = lock(&a.conn).query_row("SELECT count(*) FROM rows", [], |r| r.get(0)).unwrap();
    assert_eq!(staged, 0);
    let again = lease(&a, 1)[zip].clone();
    assert!(again.0 == id && again.1 != l);
    assert_eq!(a.begin(id, &l, 1, at(100)).unwrap_err(), ended(id), "the first worker cannot write any more");
    list(&a, &again, 100, vec![plain("z", 1)]);
    assert_eq!(only(&a, &sr, ""), [r"Q:\Docs\a.zip\z"]);
}

#[test]
fn limits() {
    let (a, _) = ready();
    let (id, l) = lease(&a, 1)[r"Q:\Docs\a.zip"].clone();
    a.begin(id, &l, 1, at(100)).unwrap();
    let refused = |e: ArchiveEntry| a.put(id, &l, 0, vec![plain("ok", 1), e]).unwrap_err();
    assert!(refused(plain("a\0b", 1)).contains("entry 1: its path contains a NUL"));
    assert!(refused(ArchiveEntry { path: Some("a\0".into()), ..plain("a", 1) }).contains("NUL"));
    assert!(refused(plain(&"x".repeat(32_768), 1)).contains("longer than"));
    assert!(refused(plain("//", 1)).contains("empty"));
    assert!(refused(ArchiveEntry { sum: sum("crc32", "+1234567"), ..plain("a", 1) }).contains("8 hexadecimal"));
    assert!(refused(ArchiveEntry { sum: sum("md5", "00"), ..plain("a", 1) }).contains("unknown checksum"));
    assert!(refused(ArchiveEntry { zone: Some("CET".into()), ..plain("a", 1) }).contains("unknown zone"));
    assert!(refused(ArchiveEntry { flags: vec!["odd".into()], ..plain("a", 1) }).contains("unknown flag"));
    assert!(a.put(id, &l, 0, vec![plain("a", 1); 5001]).unwrap_err().contains("5000"));
    // Nothing of the refused batches was kept.
    assert_eq!(a.put(id, &l, 0, vec![plain(&"ü".repeat(32_767), 1); 2]).unwrap(), 2);
    let near = |entries: u64, bytes: u64| {
        let mut g = lock(&a.leases);
        let b = g.get_mut(&id).unwrap().listing.as_mut().unwrap();
        (b.entries, b.bytes) = (entries, bytes);
    };
    near(MAX_ENTRIES - 1, 0);
    assert!(a.put(id, &l, 1, vec![plain("a", 1); 2]).unwrap_err().contains("200000"));
    near(2, MAX_PATH_BYTES - 3);
    assert!(a.put(id, &l, 1, vec![plain("four", 1)]).unwrap_err().contains("bytes of paths"));
    assert_eq!(a.put(id, &l, 1, vec![plain("abc", 1)]).unwrap(), 3);
}

#[test]
fn outcomes() {
    let (a, sr) = ready();
    let zip = r"Q:\Docs\a.zip";
    list(&a, &lease(&a, 1)[zip], 100, sample());
    lock(&a.leases).clear();
    let touch = |size: u64| {
        sr.store.write().unwrap().set(30, Some(&file(20, "a.zip", size, false, 7)));
        reconcile(&a, &sr);
    };
    // Lists the archive at `size` with `outcome`; the other three stay free.
    let run = |size: u64, version: u32, outcome: &str| {
        touch(size);
        let (id, l) = lease(&a, version)[zip].clone();
        lock(&a.leases).retain(|i, _| *i == id);
        a.begin(id, &l, version, at(size)).unwrap();
        let n = u32::from(matches!(outcome, "complete" | "partial" | "truncated"));
        if n == 1 {
            a.put(id, &l, 0, vec![plain(outcome, 1)]).unwrap();
        } else {
            assert!(a.commit(&commit(id, &l, 1, at(size), outcome), None).is_err());
        }
        assert!(a.commit(&commit(id, &l, n, at(size), "odd"), None).is_err());
        a.commit(&ArchiveCommit { skipped: 3, error: Some("why".into()), ..commit(id, &l, n, at(size), outcome) }, Some(at(size))).unwrap()
    };
    let offered = |version: u32| {
        let r = lease(&a, version).contains_key(zip);
        lock(&a.leases).clear();
        r
    };
    // Busy: the previous entries stay and it waits an hour, unless it changes.
    assert_eq!(run(110, 1, "busy"), "stale");
    assert!(!only(&a, &sr, "report").is_empty());
    assert!(!offered(1));
    a.scope_pause("Q:", true).unwrap();
    assert_eq!(a.next(1, 1).unwrap(), (vec![], None));
    a.scope_pause("Q:", false).unwrap();
    let (list, _) = a.next(200, 1).unwrap();
    assert_eq!(list.len(), 3);
    lock(&a.leases).values_mut().for_each(|l| l.until = Instant::now() + Duration::from_secs(90_000));
    let wait = a.next(1, 1).unwrap().1.unwrap();
    assert!((3590..=3600).contains(&wait), "{wait}");
    lock(&a.leases).clear();
    touch(111);
    assert!(offered(1), "changed since");

    for (i, (outcome, retried)) in [("complete", false), ("partial", true), ("truncated", false), ("names_encrypted", false), ("unreadable", true)].into_iter().enumerate() {
        assert_eq!(run(120 + i as u64, 1, outcome), "current");
        let v = info(&a, zip);
        assert_eq!((&v["outcome"], &v["skipped"], &v["error"]), (&json!(outcome), &json!(3), &json!("why")));
        let kept = only(&a, &sr, r#""Q:\Docs\a.zip\""#);
        assert_eq!(kept.len(), usize::from(i < 3), "{outcome}: {kept:?}");
        assert!(!offered(1), "{outcome} stands");
        assert_eq!(offered(2), retried, "{outcome} with a newer worker");
    }
    assert_eq!(a.status(1).unwrap()["outcomes"]["unreadable"], 1);
}

/// Only an archive an older worker could not read is left: a newer worker must
/// learn from the status that there is work, since it starts for nothing else.
#[test]
fn a_newer_worker_is_told_what_an_older_one_could_not_read() {
    let (a, _) = ready();
    for (id, l) in lease(&a, 1).values() {
        let read = lock(&a.conn)
            .query_row("SELECT size, modified FROM archives WHERE id = ?1", [*id], |r| Ok(Stamp { size: r.get::<_, i64>(0)? as u64, modified: r.get::<_, i64>(1)? as u64 }))
            .unwrap();
        a.begin(*id, l, 1, read).unwrap();
        assert_eq!(a.commit(&commit(*id, l, 0, read, "unreadable"), Some(read)).unwrap(), "current");
    }
    let waiting = |version: u32| a.status(version).unwrap()["waiting"].as_u64().unwrap() as usize;
    assert_eq!((waiting(0), waiting(1)), (0, 0));
    assert_eq!(waiting(2), lease(&a, 2).len());
    assert!(waiting(2) > 0);
}

/// Found on the installed service (2026-12-25): the index had a wrong size for
/// one archive, which was listed again at once, for ever, before all others.
#[test]
fn a_stale_archive_does_not_hold_up_the_queue() {
    let (a, sr) = ready();
    let first = |a: &ArchiveStore| a.next(1, 1).unwrap().0.first().map(|v| (v["path"].as_str().unwrap().to_string(), v["id"].as_i64().unwrap(), v["lease"].as_str().unwrap().to_string()));
    let (path, id, l) = first(&a).unwrap();
    assert_eq!(path, r"Q:\Other\d.zip");
    // On disk it has 7000 bytes; the index says 10.
    a.begin(id, &l, 1, at(7000)).unwrap();
    assert_eq!(a.commit(&commit(id, &l, 0, at(7000), "complete"), Some(at(10))).unwrap(), "stale");
    let rest: Vec<String> = std::iter::from_fn(|| first(&a)).map(|(p, ..)| p).collect();
    assert_eq!(rest, [r"Q:\Docs\b.7z", r"Q:\Docs\a.zip", r"Q:\Docs\c.rar"]);
    reconcile(&a, &sr);
    assert!(first(&a).is_none(), "nothing changed: it waits");
    // The index catches up: at once.
    sr.store.write().unwrap().set(34, Some(&file(21, "d.zip", 7000, false, 7)));
    reconcile(&a, &sr);
    assert!(first(&a).is_none() && info(&a, &path)["state"] == "current", "the listing was right all along");
    sr.store.write().unwrap().set(34, Some(&file(21, "d.zip", 7001, false, 7)));
    reconcile(&a, &sr);
    assert_eq!(first(&a).unwrap().0, path);
}

#[test]
fn an_archive_that_changes_while_read_is_stale() {
    let (a, sr) = ready();
    let zip = r"Q:\Docs\a.zip";
    for (after, present) in [(at(101), at(101)), (at(100), at(101))] {
        let (id, l) = lease(&a, 1)[zip].clone();
        lock(&a.leases).retain(|i, _| *i == id);
        a.begin(id, &l, 1, at(100)).unwrap();
        a.put(id, &l, 0, vec![plain("x", 1)]).unwrap();
        assert_eq!(a.commit(&commit(id, &l, 1, after, "complete"), Some(present)).unwrap(), "stale");
        // Its ten minutes pass.
        lock(&a.conn).execute("UPDATE archives SET retry = 0", []).unwrap();
    }
    // What was read before the change does not match the file afterwards.
    sr.store.write().unwrap().set(30, Some(&file(20, "a.zip", 101, false, 7)));
    reconcile(&a, &sr);
    assert_eq!(info(&a, zip)["state"], "stale");
}

#[test]
fn a_hit_says_which_archive_file_was_listed() {
    let (a, sr) = ready();
    let zip = r"Q:\Docs\a.zip";
    let stamp = |a: &ArchiveStore| {
        let h = hits_as(a, &sr, "report", ArchiveMode::Only, &ME).unwrap()[0].archive.clone().unwrap();
        assert_eq!(h.get("unstable") == Some(&json!(true)), h.get("size").is_none(), "a hit without a stamp says so");
        (h.get("size").cloned(), h.get("modified").cloned())
    };
    let of = |size: u64, modified: u64| (Some(json!(size)), Some(json!(modified)));
    list(&a, &lease(&a, 1)[zip], 100, sample());
    assert_eq!(stamp(&a), of(100, T0));
    // Replaced, not listed again yet: the hits still are from the old file.
    let new = Stamp { size: 120, modified: T0 + 5 };
    sr.store.write().unwrap().set(30, Some(&Entry { mtime: new.modified, ..file(20, "a.zip", new.size, false, 7) }));
    reconcile(&a, &sr);
    assert_eq!(stamp(&a), of(100, T0));
    // Not readable just now: the old listing stays, and so does its stamp.
    let again = |after: Stamp, outcome: &str| {
        lock(&a.leases).clear();
        lock(&a.conn).execute("UPDATE archives SET retry = 0", []).unwrap();
        let (id, l) = lease(&a, 1)[zip].clone();
        a.begin(id, &l, 1, new).unwrap();
        let batches = if outcome == "busy" { 0 } else { a.put(id, &l, 0, sample()).map(|_| 1).unwrap() };
        a.commit(&commit(id, &l, batches, after, outcome), Some(new)).unwrap();
    };
    again(new, "busy");
    assert_eq!(stamp(&a), of(100, T0));
    // It changed while it was read: no stamp to compare with.
    again(at(130), "complete");
    assert_eq!(stamp(&a), (None, None));
    again(new, "complete");
    assert_eq!(stamp(&a), of(120, T0 + 5));
}

#[test]
fn searching_entries() {
    let (a, sr) = ready();
    let l = lease(&a, 1);
    list(&a, &l[r"Q:\Docs\a.zip"], 100, sample());
    list(&a, &l[r"Q:\Other\d.zip"], 10, vec![plain("report.txt", 2048)]);
    const PDF: &str = r"Q:\Docs\a.zip\docs\deep\report.pdf";
    const TXT: &str = r"Q:\Other\d.zip\report.txt";
    let q = |s: &str| only(&a, &sr, s);
    assert_eq!(q("report"), [PDF, TXT]);
    assert_eq!(q("rep*.pdf"), [PDF]);
    assert_eq!(q("regex:^report"), [PDF, TXT]);
    assert_eq!(q("ext:pdf"), [PDF]);
    assert_eq!(q("size:2048 report"), [PDF, TXT]);
    assert_eq!(q("path:deep file:"), [PDF]);
    assert_eq!(q("folder:"), [r"Q:\Docs\a.zip\..", r"Q:\Docs\a.zip\docs", r"Q:\Docs\a.zip\docs\deep"]);
    assert_eq!(q(r"parent:Q:\Docs\a.zip\docs"), [r"Q:\Docs\a.zip\docs\deep"]);
    assert_eq!(q(r"parent:Q:\Other\d.zip"), [TXT]);
    assert_eq!(q(r"Q:\Other\ report"), [TXT]);
    assert_eq!(q(r"Q:\Docs\a.zip\docs\ report"), [PDF]);
    assert_eq!(q("dm:1900..1901"), Vec::<String>::new());
    assert_eq!(q("dm:2020..2030 report").len(), 2);
    assert_eq!(q("dc:2020..2030"), Vec::<String>::new());
    assert_eq!(q("magic:pdf"), Vec::<String>::new());
    assert_eq!(q("mismatch:"), Vec::<String>::new());
    assert_eq!(q("crc32:9ae0daf8"), [PDF]);
    assert_eq!(q("crc32:9AE0DAF8 size:1"), Vec::<String>::new());
    assert_eq!(q("crc32:00000000"), [r"Q:\Docs\a.zip\Readme.TXT"], "0 is a checksum; a missing one is not 0");
    assert_eq!(q(&format!("blake2sp:{BLAKE}")), [r"Q:\Docs\a.zip\..\x.dll"]);
    assert_eq!(q("readme"), [r"Q:\Docs\a.zip\Readme.TXT"; 2], "duplicates stay apart");

    let who = &ME;
    let mode = |s: &str, m| hits_as(&a, &sr, s, m, who);
    // Hidden by default; a checksum is an error then.
    assert!(mode("report", ArchiveMode::Hide).unwrap().is_empty());
    assert!(mode("crc32:9ae0daf8", ArchiveMode::Hide).unwrap_err().contains("include archive contents"));
    assert!(mode("crc32:9ae0", ArchiveMode::Only).unwrap_err().contains("8 hexadecimal"));
    let all: Vec<String> = mode("ext:zip", ArchiveMode::Include).unwrap().into_iter().map(|h| h.path).collect();
    assert_eq!(all, [r"Q:\Docs\a.zip", r"Q:\Docs\a.zip\inner.zip", r"Q:\Other\d.zip"]);
    assert_eq!(q("ext:zip"), [r"Q:\Docs\a.zip\inner.zip"]);

    // What a hit says.
    let h = &mode("report ext:pdf", ArchiveMode::Only).unwrap()[0];
    assert_eq!((h.size, h.modified, h.created, h.folder), (2048, T0, 0, false));
    let id = l[r"Q:\Docs\a.zip"].0;
    assert_eq!(
        h.archive,
        Some(json!({"id": id, "path": r"Q:\Docs\a.zip", "size": 100, "modified": T0, "stored": "docs/deep/report.pdf", "index": 0, "sum": {"algo": "crc32", "value": "9ae0daf8"}, "zone": "utc", "flags": []}))
    );
    let h = &mode("x.dll", ArchiveMode::Only).unwrap()[0].archive.clone().unwrap();
    assert_eq!((&h["stored"], &h["flags"], &h["sum"]["value"]), (&json!("../x.dll"), &json!(["encrypted", "unsafe"]), &json!(BLAKE)));
    let h = &mode("readme size:0", ArchiveMode::Only).unwrap()[0];
    assert_eq!(h.modified, query::local_to_utc(T0));
    assert_eq!(h.archive.as_ref().unwrap()["zone"], "local");
    let deep = mode("folder: deep", ArchiveMode::Only).unwrap()[0].archive.clone().unwrap();
    assert!(deep.get("index").is_none() && deep.get("stored").is_none(), "{deep}");
    let docs = mode("folder: wfn:docs", ArchiveMode::Only).unwrap()[0].archive.clone().unwrap();
    assert_eq!((&docs["index"], &docs["stored"]), (&json!(1), &json!("docs/")));
}

#[test]
fn only_readable_archives_answer() {
    let (a, sr) = ready();
    let l = lease(&a, 1);
    list(&a, &l[r"Q:\Docs\a.zip"], 100, sample());
    list(&a, &l[r"Q:\Docs\b.7z"], 50, sample());
    assert_eq!(only(&a, &sr, "report").len(), 2);
    let denied = Who { denied: vec![8], known: true };
    let seen = hits_as(&a, &sr, "report", ArchiveMode::Include, &denied).unwrap();
    assert_eq!(seen.into_iter().map(|h| h.path).collect::<Vec<_>>(), [r"Q:\Docs\a.zip\docs\deep\report.pdf"]);
    let mem = a.searchable().unwrap();
    let refs = [sr.clone()];
    match mem.view(&refs, &Who { denied: vec![], known: false }, &a) {
        Outcome::NeedAccess(u) => {
            let mut secs: Vec<u32> = u.iter().map(|u| u.sec).collect();
            secs.sort_unstable();
            assert_eq!(secs, [7, 8]);
        }
        Outcome::Done(_) => panic!("answered without knowing"),
    };
}

#[test]
fn the_same_answers_after_a_restart() {
    let dir = std::env::temp_dir().join(format!("pathweft-archives-{}", std::process::id()));
    std::fs::create_dir_all(&dir).unwrap();
    let sr = volume();
    let ask = |a: &ArchiveStore| -> Vec<String> {
        ["", "crc32:9ae0daf8", &format!("blake2sp:{BLAKE}")].iter().flat_map(|q| hits_as(a, &sr, q, ArchiveMode::Only, &ME).unwrap()).map(|h| serde_json::to_string(&h).unwrap()).collect()
    };
    let before = {
        let a = open_dir(&dir, false).unwrap();
        a.scope_add("Q:").unwrap();
        reconcile(&a, &sr);
        let l = lease(&a, 1);
        list(&a, &l[r"Q:\Docs\a.zip"], 100, sample());
        let (id, t) = &l[r"Q:\Docs\b.7z"];
        a.begin(*id, t, 1, at(50)).unwrap();
        a.put(*id, t, 0, sample()).unwrap();
        ask(&a)
    };
    assert_eq!(before.len(), 10);
    let a = open_dir(&dir, false).unwrap();
    let rows: i64 = lock(&a.conn).query_row("SELECT count(*) FROM rows", [], |r| r.get(0)).unwrap();
    assert_eq!(rows, 1, "the unfinished listing is gone");
    assert!(ask(&a).is_empty(), "nothing answers before the name index confirms it");
    reconcile(&a, &sr);
    assert_eq!(ask(&a), before);
    drop(a);
    // A damaged database is set aside.
    std::fs::write(dir.join("archives.db"), vec![7u8; 8192]).unwrap();
    let a = open_dir(&dir, false).unwrap();
    assert!(a.scopes().unwrap().is_empty() && dir.join("damaged.db").exists());
    drop(a);
    std::fs::remove_dir_all(&dir).unwrap();
}

#[test]
fn new_listings_replace_old_ones_and_deep_paths_are_kept_whole() {
    let (a, sr) = ready();
    let zip = r"Q:\Docs\a.zip";
    let deep = "d/".repeat(300) + "end.txt";
    for size in 100..106 {
        sr.store.write().unwrap().set(30, Some(&file(20, "a.zip", size, false, 7)));
        reconcile(&a, &sr);
        let l = lease(&a, 1);
        lock(&a.leases).retain(|i, _| *i == l[zip].0);
        let mut e: Vec<ArchiveEntry> = (0..size % 3 * 40 + 5).map(|i| plain(&format!("{size}/{}/{i}.txt", i % 7), i)).collect();
        e.push(plain(&deep, 1));
        let n = e.len();
        list(&a, &l[zip], size, e);
        assert_eq!(only(&a, &sr, "file:").len(), n);
        assert_eq!(only(&a, &sr, "path:end.txt"), [format!(r"{zip}\{}", deep.replace('/', "\\"))]);
    }
}

/// IDX-22: every indexed drive has its archives listed without being asked.
#[test]
fn scopes_follow_the_index() {
    let a = ArchiveStore::open(None).unwrap();
    let folder = |path: &str| Kind::Folder(FolderRoot { path: path.into(), owner: "S-1".into(), rescan_minutes: 360 });
    let slot = |id, name: &str, kind| Arc::new(Slot::new(id, name.into(), kind));
    let slots = [slot(0, "Q:", Kind::Ntfs), slot(1, "R:", folder(r"R:\")), slot(2, r"\\server\share", folder(r"\\server\share")), slot(3, r"Q:\Docs", folder(r"Q:\Docs"))];
    let paths = || a.scopes().unwrap().into_iter().map(|s| s.path).collect::<Vec<_>>();
    // Before its owner signs in, nobody knows whether a folder root is local.
    follow_index(&a, &slots, |_| false).unwrap();
    assert_eq!(paths(), ["Q:"]);
    follow_index(&a, &slots, |r| !r.path.starts_with(r"\\")).unwrap();
    assert_eq!(paths(), ["Q:", "R:"], "no share, and a folder on an indexed volume needs none of its own");
    a.scope_pause("R:", true).unwrap();
    follow_index(&a, &slots, |_| true).unwrap();
    assert!(a.scopes().unwrap().iter().any(|s| s.path == "R:" && s.paused == Some(true)), "a pause stands");
}

#[test]
fn network_places_are_refused() {
    use pathweft_index::ffi::*;
    let token = unsafe {
        let mut token: HANDLE = std::ptr::null_mut();
        assert_ne!(OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY | TOKEN_DUPLICATE | TOKEN_IMPERSONATE, &mut token), 0);
        Handle(token)
    };
    let system = std::env::var("SystemDrive").unwrap();
    assert!(local_root(&token, &system));
    assert!(!local_root(&token, r"\\server\share"));
    assert!(!local_root(&token, r"\\?\C:\x"));
}

fn cached(a: &ArchiveStore) -> Vec<String> {
    let mut v: Vec<(i64, String)> = Vec::new();
    for i in a.searchable().unwrap().list.as_ref().unwrap() {
        if lock(&a.cache).holds(i.id) {
            v.push((i.id, i.path.clone()));
        }
    }
    v.into_iter().map(|x| x.1).collect()
}

/// IDX-25, IDX-26: nothing is held before a search in archives, and then only
/// the branch it is limited to, until nobody asked for it for a while.
#[test]
fn only_searched_branches_are_held() {
    let (a, sr) = ready();
    let l = lease(&a, 1);
    list(&a, &l[r"Q:\Docs\a.zip"], 100, sample());
    list(&a, &l[r"Q:\Docs\b.7z"], 50, sample());
    list(&a, &l[r"Q:\Other\d.zip"], 10, sample());
    assert!(hits_as_hidden(&a, &sr).is_empty());
    assert!(a.mem().list.is_none() && lock(&a.cache).len() == 0);
    assert_eq!(only(&a, &sr, "report").len(), 3);
    assert!(cached(&a).is_empty(), "a search of everything holds no listing");
    assert_eq!(only(&a, &sr, r"Q:\Docs\b.7z\docs\ report"), [r"Q:\Docs\b.7z\docs\deep\report.pdf"]);
    assert_eq!(cached(&a), [r"Q:\Docs\b.7z"]);
    assert_eq!(only(&a, &sr, r"Q:\Docs\ report").len(), 2);
    assert_eq!(cached(&a), [r"Q:\Docs\a.zip", r"Q:\Docs\b.7z"]);
    // A branch that does not fit is searched without holding it.
    lock(&a.cache).set_limit(500);
    a.expire(Instant::now() + memory::EXPIRY * 2);
    assert_eq!(only(&a, &sr, r"Q:\Docs\ report").len(), 2);
    assert!(cached(&a).is_empty());
    lock(&a.cache).set_limit(memory::LIMIT);
    assert_eq!(only(&a, &sr, r"Q:\Docs\ report").len(), 2);
    assert_eq!(cached(&a).len(), 2);
    // A new listing is what answers, at once.
    sr.store.write().unwrap().set(30, Some(&file(20, "a.zip", 101, false, 7)));
    reconcile(&a, &sr);
    list(&a, &lease(&a, 1)[r"Q:\Docs\a.zip"], 101, vec![plain("report-2.txt", 1)]);
    assert_eq!(only(&a, &sr, r"Q:\Docs\a.zip\ report"), [r"Q:\Docs\a.zip\report-2.txt"]);
    // Unused for less than the time, then for longer.
    let status = a.status(1).unwrap();
    assert_eq!(status["cache"]["listings"], 2);
    assert!(status["memory_bytes"].as_u64() > status["cache"]["bytes"].as_u64());
    let now = Instant::now();
    a.expire(now + memory::EXPIRY - Duration::from_secs(5));
    assert_eq!(lock(&a.cache).len(), 2);
    a.expire(now + memory::EXPIRY + Duration::from_secs(5));
    assert!(a.mem().list.is_none() && lock(&a.cache).len() == 0 && lock(&a.cache).bytes == 0);
    assert_eq!(only(&a, &sr, "report").len(), 3, "and it is found again");
}

fn hits_as_hidden(a: &ArchiveStore, sr: &StoreRef) -> Vec<Hit> {
    let req = QueryRequest { query: "report".into(), count: 10, ..Default::default() };
    let _ = a;
    match query_with(std::slice::from_ref(sr), &req, &ME, None, None).unwrap() {
        Outcome::Done(r) => r.hits,
        Outcome::NeedAccess(_) => panic!("access unknown"),
    }
}

#[test]
fn the_cache_keeps_to_its_limit() {
    let store = |n: u32| {
        let v: Vec<Item> = (0..n).map(|i| check(plain(&format!("{i}.txt"), 1), 0).unwrap()).collect();
        Arc::new(Store::from_image(&build("", &v).image().entries, "x").unwrap())
    };
    let (small, large) = (store(100), store(1000));
    let one = small.memory_bytes();
    let mut c = Cache::new(one * 3 + one / 2);
    let t = Instant::now();
    let at = |s| t + Duration::from_secs(s);
    for id in 1..=3 {
        c.put(id, &small, at(id as u64));
    }
    assert!(c.get(1, Some(at(4))).is_some());
    c.put(4, &small, at(5));
    assert_eq!((1..=4).map(|id| c.holds(id)).collect::<Vec<_>>(), [true, false, true, true], "the one unused longest went");
    assert_eq!(c.bytes, one * 3);
    c.put(1, &small, at(6));
    assert_eq!((c.len(), c.bytes), (3, one * 3), "replaced, not counted twice");
    c.put(5, &large, at(7));
    assert!(!c.holds(5) && c.len() == 3, "larger than the limit");
}

/// The images, the packed entries and a cached listing give the same answers.
#[test]
fn every_way_to_read_a_listing_answers_alike() {
    let (a, sr) = ready();
    let l = lease(&a, 1);
    list(&a, &l[r"Q:\Docs\a.zip"], 100, sample());
    let more = ["Caf\u{e9}/MEN\u{dc}.txt", "caf\u{e9}/menu.TXT", "\u{212a}elvin.k", "a.b/c.d/report", "noext", "x.PDF/y", "docs/Report.pdf", "\u{3a3}\u{3a3}.txt", "deep report/2.pdf"];
    list(&a, &l[r"Q:\Docs\b.7z"], 50, more.iter().map(|s| plain(s, s.len() as u64)).collect());
    list(&a, &l[r"Q:\Other\d.zip"], 10, vec![plain("report.txt", 2048), ArchiveEntry { folder: true, ..plain("empty/", 0) }]);
    let terms = [
        "", "report", "REPORT", "case:Report", "case:report", "*.pdf", "rep*", "r?port*", "ext:pdf", "ext:txt;pdf", "ext:k", "!report", "report|menu", "<menu|report> ext:txt", "wfn:noext", "ww:report",
        "men\u{fc}", "MEN\u{dc}", "case:MEN\u{dc}", "\u{3c3}", "kelvin", "k", "regex:^r.*t$", "path:docs", "path:deep pdf", "file:", "folder:", "size:>9", "size:2048", "dm:2020..2030", "dc:2020..2030",
        "crc32:9ae0daf8", "parent:Q:\\Docs\\a.zip", "parent:Q:\\Docs\\a.zip\\docs", "parent:Q:\\Docs", "Q:\\Docs\\ report", "Q:\\Docs\\a.zip\\docs\\ pdf", "!Q:\\Docs\\ report", "Q:\\Other\\ | Q:\\Docs\\a.zip\\docs\\",
        "path:wfn:\"Q:\\Docs\\a.zip\\docs\\deep\\report.pdf\"", "path:wfn:\"Q:\\Docs\\a.zip\"", "Q:\\Nowhere\\ report", "*", "?", "a*c",
    ];
    let blake = format!("blake2sp:{BLAKE}");
    let not_blake = format!("!{blake}");
    let ask = || -> Vec<String> { terms.iter().copied().chain([blake.as_str(), not_blake.as_str()]).map(|q| format!("{q}: {}", serde_json::to_string(&hits_as(&a, &sr, q, ArchiveMode::Only, &ME).unwrap()).unwrap())).collect() };
    let images = ask();
    assert!(lock(&a.cache).len() > 0);
    assert_eq!(ask(), images, "with cached listings");
    // What each term finds, checked against names and paths themselves.
    let all = only(&a, &sr, "");
    let name = |p: &str| p.rsplit('\\').next().unwrap().to_lowercase();
    for (q, want) in [("report", "report"), ("men\u{fc}", "men\u{fc}"), ("k", "k")] {
        assert_eq!(only(&a, &sr, q), all.iter().filter(|p| name(p).contains(want)).cloned().collect::<Vec<_>>(), "{q}");
    }
    assert_eq!(only(&a, &sr, "ext:pdf").len(), 3, "a folder has no extension");
    lock(&a.conn).execute_batch("DELETE FROM image_names; DELETE FROM image_entries;").unwrap();
    a.expire(Instant::now() + memory::EXPIRY * 2);
    assert_eq!(ask(), images, "from the packed entries");
    a.make_images(|| false).unwrap();
    let made: i64 = lock(&a.conn).query_row("SELECT count(*) FROM image_entries", [], |r| r.get(0)).unwrap();
    assert_eq!(made, 3);
    a.expire(Instant::now() + memory::EXPIRY * 2);
    assert_eq!(ask(), images, "from new images");
}

#[test]
fn a_damaged_listing_is_asked_for_again() {
    let (a, sr) = ready();
    let zip = r"Q:\Docs\a.zip";
    let l = lease(&a, 1);
    list(&a, &l[zip], 100, sample());
    list(&a, &l[r"Q:\Docs\b.7z"], 50, sample());
    let id = l[zip].0;
    lock(&a.conn).execute("UPDATE image_entries SET data = x'00' WHERE archive = ?1", [id]).unwrap();
    assert_eq!(only(&a, &sr, "report").len(), 2, "the packed entries replace a damaged image");
    lock(&a.conn).execute("UPDATE rows SET data = x'ffff' WHERE archive = ?1", [id]).unwrap();
    assert_eq!(only(&a, &sr, "report"), [r"Q:\Docs\b.7z\docs\deep\report.pdf"], "the others still answer");
    a.repair().unwrap();
    assert_eq!(info(&a, zip)["state"], "pending");
    lock(&a.leases).clear();
    list(&a, &lease(&a, 1)[zip], 100, sample());
    assert_eq!(only(&a, &sr, "report").len(), 2);
}
