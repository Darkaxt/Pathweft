//! Reading listings while they change, are damaged or do not fit (SPEC IDX-26).

use super::*;
use crate::archives::memory::{build, Cache};
use pathweft_index::query::{days_from_civil, zone_named, ArchiveDetail, ArchiveReader, ArchiveSource, Wanted};
use pathweft_index::store::image;
use std::sync::atomic::AtomicU32;

const A: &str = r"Q:\Docs\a.zip";
const B: &str = r"Q:\Docs\b.7z";
const D: &str = r"Q:\Other\d.zip";

fn on_disk(name: &str) -> (PathBuf, ArchiveStore, StoreRef) {
    let dir = std::env::temp_dir().join(format!("pathweft-archives-{name}-{}", std::process::id()));
    let _ = std::fs::remove_dir_all(&dir);
    let (a, sr) = (open_dir(&dir, false).unwrap(), volume());
    a.scope_add("Q:").unwrap();
    reconcile(&a, &sr);
    (dir, a, sr)
}

fn query(q: &str) -> QueryRequest {
    QueryRequest { query: q.into(), count: 100, sort: SortKey::Path, archives: ArchiveMode::Only, ..Default::default() }
}

fn images(a: &ArchiveStore) -> i64 {
    lock(&a.conn).query_row("SELECT count(*) FROM archives WHERE image_at > 0", [], |r| r.get(0)).unwrap()
}

/// Every archive has an image, and it can be read.
fn all_images_whole(a: &ArchiveStore) -> bool {
    let mem = a.searchable().unwrap();
    let (mut from, mut data, mut buf) = (a.images.reader(), Vec::new(), Vec::new());
    mem.list.as_ref().unwrap().iter().all(|x| {
        let Ok(block) = from.read(x.image.at, x.image.len(), &mut data) else { return false };
        let (names, entries) = block.split_at(x.image.names as usize);
        !x.image.is_empty() && image::names(x.image.key, names, &mut buf).is_some() && Store::blank().fill(x.image.key, entries, &mut buf, "x", |_, t| t)
    })
}

fn forget_cached(a: &ArchiveStore) {
    a.expire(Instant::now() + memory::EXPIRY * 2);
}

/// What `publish` writes gets from the log into the database: a search reads the
/// log more slowly, and it would only grow.
#[test]
fn published_changes_leave_the_log() {
    let (dir, a, _) = on_disk("log");
    for i in 0..12 {
        a.publish(&mut lock(&a.conn), |tx| tx.execute("INSERT INTO rows VALUES(-9, ?1, zeroblob(4200000))", [i]).map_err(db), |_, _| ()).unwrap();
    }
    let size = |f: &str| std::fs::metadata(dir.join(f)).unwrap().len() >> 20;
    assert!(size("archives.db") >= 44 && size("archives.db-wal") <= 8, "{} {}", size("archives.db"), size("archives.db-wal"));
    drop(a);
    std::fs::remove_dir_all(&dir).unwrap();
}

/// Issue 507: at the start, a listing with neither an image nor readable
/// entries was found with the database locked, and asked for again under the
/// same lock.
#[test]
fn preparing_a_damaged_listing_ends() {
    let (a, _) = ready();
    let id = {
        let l = lease(&a, 1);
        list(&a, &l[A], 100, sample());
        list(&a, &l[B], 50, sample());
        l[A].0
    };
    lock(&a.conn).execute_batch(&format!("UPDATE archives SET image_at = 0; UPDATE rows SET data = x'ffff' WHERE archive = {id};")).unwrap();
    let a = Arc::new(a);
    let (done, end) = std::sync::mpsc::channel();
    let b = a.clone();
    std::thread::spawn(move || {
        b.make_images(|| false).unwrap();
        done.send((info(&b, A)["state"].clone(), images(&b))).unwrap();
    });
    let (state, images) = end.recv_timeout(Duration::from_secs(20)).expect("it hangs");
    assert_eq!((state, images), (json!("pending"), 1));
}

/// Does something during a search: before its page is read, or its details.
struct During<'a> {
    a: &'a ArchiveStore,
    reads: AtomicU32,
    at_details: bool,
    act: &'a (dyn Fn() + Sync),
}

impl ArchiveSource for During<'_> {
    fn details(&self, wanted: &[Wanted]) -> Vec<Option<ArchiveDetail>> {
        if self.at_details {
            (self.act)();
        }
        self.a.details(wanted)
    }
    fn blake2sp(&self, value: &str) -> Result<Vec<(i64, u32)>, String> {
        self.a.blake2sp(value)
    }
    fn zone(&self) -> Arc<Zone> {
        self.a.zone()
    }
    fn fits(&self, bytes: u64) -> bool {
        self.a.fits(bytes)
    }
    fn read(&self, keep: bool, work: &mut dyn FnMut(&mut dyn ArchiveReader) -> Result<(), String>) -> Result<(), String> {
        if self.reads.fetch_add(1, Ordering::Relaxed) == 1 && !self.at_details {
            (self.act)();
        }
        self.a.read(keep, work)
    }
}

/// Issue 508: total, page, details and stamp of one search are of one state,
/// also when the listing is replaced or removed meanwhile.
#[test]
fn a_search_sees_one_state() {
    for (at_details, gone) in [(false, false), (true, false), (false, true), (true, true)] {
        let (dir, a, sr) = on_disk(&format!("state-{at_details}-{gone}"));
        let a = &a;
        let with = |name: &str, crc: &str| vec![ArchiveEntry { sum: sum("crc32", crc), ..plain(name, 1) }];
        list(a, &lease(a, 1)[A], 100, with("report.txt", "00000001"));
        sr.store.write().unwrap().set(30, Some(&file(20, "a.zip", 101, false, 7)));
        reconcile(a, &sr);
        lock(&a.leases).clear();
        let (id, l) = lease(a, 1)[A].clone();
        a.begin(id, &l, 1, at(101)).unwrap();
        // The new listing lacks the hit, or has another checksum for it.
        a.put(id, &l, 0, with(if at_details { "report.txt" } else { "other.txt" }, "00000002")).unwrap();
        std::thread::scope(|scope| {
            let (done, end) = std::sync::mpsc::channel();
            let end = Mutex::new(end);
            let act = || {
                let (done, l) = (done.clone(), l.clone());
                scope.spawn(move || {
                    if gone {
                        a.scope_remove("Q:").unwrap();
                    } else {
                        a.commit(&commit(id, &l, 1, at(101), "complete"), Some(at(101))).unwrap();
                    }
                    let _ = done.send(()); // nobody waits for it any more
                });
                // Enough for the change, unless it waits for the search.
                let _ = lock(&end).recv_timeout(Duration::from_millis(400));
            };
            let mem = a.searchable().unwrap();
            let source = During { a, reads: AtomicU32::new(0), at_details, act: &act };
            let Outcome::Done(view) = mem.view(std::slice::from_ref(&sr), &ME, &source) else { panic!() };
            let Outcome::Done(r) = query_with(std::slice::from_ref(&sr), &query("report"), &ME, None, Some(&view)).unwrap() else { panic!() };
            assert_eq!((r.total, r.hits.len()), (1, 1), "details {at_details} gone {gone}");
            let about = r.hits[0].archive.clone().unwrap();
            assert_eq!((&about["size"], &about["stored"], &about["sum"]["value"]), (&json!(100), &json!("report.txt"), &json!("00000001")));
        });
        let after: Vec<Value> = hits_as(a, &sr, "report", ArchiveMode::Only, &ME).unwrap().into_iter().map(|h| h.archive.unwrap()["sum"]["value"].clone()).collect();
        assert_eq!(after, if at_details && !gone { vec![json!("00000002")] } else { vec![] }, "and then the new one");
        assert!(lock(&a.damaged).is_empty());
        std::fs::remove_dir_all(&dir).unwrap_or_default();
    }
}

/// Issue 509: a changed letter still unpacks to names of the same length, which
/// then hide the entry.
#[test]
fn a_changed_letter_in_an_image_hides_nothing() {
    let (a, sr) = ready();
    let (id, _) = {
        let l = lease(&a, 1);
        list(&a, &l[A], 100, vec![plain("report.txt", 1)]);
        l[A].clone()
    };
    let image = || a.searchable().unwrap().list.as_ref().unwrap().iter().find(|x| x.id == id).unwrap().image;
    let first = image();
    for (from, len) in [(0, first.names), (first.names, first.entries)] {
        let at = image().at as usize + from as usize;
        a.images.change(|d| {
            let k = d[at..at + len as usize].windows(6).position(|w| w == b"report").expect("a literal");
            d[at + k] = b'x';
        });
        assert_eq!(only(&a, &sr, "report"), [r"Q:\Docs\a.zip\report.txt"]);
        assert_eq!(only(&a, &sr, "xeport"), Vec::<String>::new());
        assert_eq!(only(&a, &sr, ""), [r"Q:\Docs\a.zip\report.txt"]);
        let bad = image();
        a.make_images(|| false).unwrap();
        assert!(image().at > bad.at && lock(&a.spoiled).is_empty(), "and it is made again");
        assert_eq!(only(&a, &sr, "report"), [r"Q:\Docs\a.zip\report.txt"]);
        assert!(lock(&a.spoiled).is_empty());
    }
}

/// Issue 510: a missing batch is damage, not a shorter listing.
#[test]
fn a_missing_batch_is_damage() {
    for (missing, prepare) in [(0, false), (512, false), (1024, false), (1024, true)] {
        let (a, sr) = ready();
        let l = lease(&a, 1);
        list(&a, &l[A], 100, (0..1500).map(|i| plain(&format!("report{i}.txt"), i)).collect());
        list(&a, &l[B], 50, sample());
        lock(&a.conn).execute_batch(&format!("DELETE FROM rows WHERE first = {missing} AND archive = {}; UPDATE archives SET image_at = 0;", l[A].0)).unwrap();
        if prepare {
            a.make_images(|| false).unwrap();
        } else {
            assert_eq!(only(&a, &sr, "report"), [r"Q:\Docs\b.7z\docs\deep\report.pdf"]);
            a.repair().unwrap();
        }
        assert_eq!(info(&a, A)["state"], "pending", "row {missing}");
        assert_eq!(info(&a, B)["state"], "current");
    }
}

/// Issue 510: details that cannot be read have the archive listed again too.
#[test]
fn damaged_details_are_noticed() {
    for damage in ["UPDATE rows SET data = x'ffff'", "DELETE FROM rows"] {
        let (a, sr) = ready();
        let l = lease(&a, 1);
        list(&a, &l[A], 100, sample());
        lock(&a.conn).execute_batch(damage).unwrap();
        let h = &hits_as(&a, &sr, "report", ArchiveMode::Only, &ME).unwrap()[0];
        assert!(h.path == r"Q:\Docs\a.zip\docs\deep\report.pdf" && h.archive.as_ref().unwrap().get("stored").is_none());
        // A listing that comes in before the repair is not the damaged one.
        let kept = lock(&a.damaged).clone();
        assert_eq!(kept.len(), 1);
        sr.store.write().unwrap().set(30, Some(&file(20, "a.zip", 101, false, 7)));
        reconcile(&a, &sr);
        lock(&a.leases).clear();
        list(&a, &lease(&a, 1)[A], 101, sample());
        a.repair().unwrap();
        assert_eq!(info(&a, A)["state"], "current");
        *lock(&a.damaged) = kept;
        a.repair().unwrap();
        assert_eq!(info(&a, A)["state"], "pending");
    }
}

/// Listings of `n` entries as the cache holds them.
fn held(n: u32) -> Arc<Store> {
    let v: Vec<Item> = (0..n).map(|i| check(plain(&format!("{i}.txt"), 1), 0).unwrap()).collect();
    let mut s = Store::blank();
    assert!(s.fill(1, &build(&v).image(1).entries, &mut Vec::new(), "x", |_, t| t));
    Arc::new(s)
}

#[test]
fn the_cache_keeps_to_its_limit() {
    let one = held(100).memory_bytes();
    let mut c = Cache::new(one * 3 + one / 2);
    let t = Instant::now();
    let at = |s| t + Duration::from_secs(s);
    for id in 1..=3 {
        c.put(id, held(100), at(id as u64));
    }
    assert!(c.get(1, Some(at(4))).is_some());
    c.put(4, held(100), at(5));
    assert_eq!((1..=4).map(|id| c.holds(id)).collect::<Vec<_>>(), [true, false, true, true], "the one unused longest went");
    assert_eq!(c.bytes, one * 3);
    c.put(5, held(1000), at(7));
    assert!(!c.holds(5) && c.len() == 3, "larger than the limit");
}

/// Issue 521: a listing in use is not dropped, which would free nothing.
#[test]
fn listings_in_use_stay_in_the_cache() {
    let one = held(100).memory_bytes();
    let mut c = Cache::new(one * 2 + one / 2);
    let t = Instant::now();
    let at = |s| t + Duration::from_secs(s);
    let first = c.put(1, held(100), at(1));
    drop(c.put(2, held(100), at(2)));
    let again = c.put(1, held(100), at(3));
    assert!(Arc::ptr_eq(&first, &again), "two searches share one copy");
    assert_eq!((c.len(), c.bytes), (2, one * 2));
    c.get(2, Some(at(4)));
    let third = c.put(3, held(100), at(5));
    assert_eq!([1, 2, 3].map(|id| c.holds(id)), [true, false, true], "1 is older but in use");
    let fourth = c.put(4, held(100), at(6));
    assert_eq!(([1, 3, 4].map(|id| c.holds(id)), c.bytes), ([true, true, false], one * 2), "no room: read but not kept");
    assert_eq!(fourth.recs.len(), 102);
    drop((first, again, third));
    c.put(5, held(150), at(7));
    assert!(c.holds(5) && c.bytes <= one * 2 + one / 2);
}

const HOUR: u64 = 3600 * 10_000_000;

/// Zones Windows is not in, with their real rules: what is converted by those of
/// Windows shows. In August they are 7 hours behind and 9 ahead of UTC.
fn west() -> ZoneKey {
    zone_named("Pacific Standard Time").unwrap()
}

fn east() -> ZoneKey {
    zone_named("Tokyo Standard Time").unwrap()
}

/// Issue 522: local times follow the time zone, however the listing is read,
/// and so do the dates they are compared with.
#[test]
fn local_times_follow_the_time_zone() {
    let (a, sr) = ready();
    // Ten minutes to midnight, and a time that is already UTC.
    let late = T0 / (24 * HOUR) * 24 * HOUR + 23 * HOUR + HOUR / 6 * 5;
    let entries = || vec![ArchiveEntry { modified: late, zone: Some("local".into()), ..plain("local.txt", 1) }, ArchiveEntry { modified: late, ..plain("utc.txt", 1) }];
    list(&a, &lease(&a, 1)[A], 100, entries());
    let times = |q: &str| -> Vec<u64> { hits_as(&a, &sr, q, ArchiveMode::Only, &ME).unwrap().into_iter().map(|h| h.modified).collect() };
    let branch = r"Q:\Docs\ ext:txt";
    let (west, east): (fn() -> ZoneKey, fn() -> ZoneKey) = (west, east);
    for (zone, want) in [(west, late + 7 * HOUR), (east, late - 9 * HOUR), (west, late + 7 * HOUR)] {
        *lock(&a.zone) = zone;
        assert_eq!(times("ext:txt"), [want, late], "from the image");
        assert_eq!(times(branch), [want, late], "into the cache");
        assert_eq!(cached(&a), [A]);
        assert_eq!(times(branch), [want, late], "from the cache");
        assert_eq!(times("local dm:2025-08-18"), [want], "its day");
        assert!(times("local <dm:2025-08-17|dm:2025-08-19>").is_empty());
    }
    lock(&a.conn).execute_batch("UPDATE archives SET image_at = 0;").unwrap();
    forget_cached(&a);
    assert_eq!(times("ext:txt"), [late + 7 * HOUR, late], "from the packed entries");
}

/// Issue 523: what a stop or an older version leaves of the images is noticed
/// and made again.
#[test]
fn incomplete_images_are_completed() {
    let (dir, a, sr) = on_disk("half");
    let l = lease(&a, 1);
    [A, B, D].into_iter().zip([100, 50, 10]).for_each(|(p, size)| _ = list(&a, &l[p], size, sample()));
    let want = only(&a, &sr, "");
    assert_eq!(images(&a), 3);
    drop(a);
    let file = || std::fs::read_dir(&dir).unwrap().map(|f| f.unwrap().path()).find(|p| p.extension().is_some_and(|e| e == "bin")).unwrap();
    let cut = |by: u64| {
        let f = std::fs::File::options().write(true).open(file()).unwrap();
        let len = f.metadata().unwrap().len();
        f.set_len(len - by).unwrap();
    };
    let sql = |s: &str| Connection::open(dir.join("archives.db")).unwrap().execute_batch(s).unwrap();
    type Damage<'a> = (&'a str, &'a dyn Fn(), i64);
    let damages: [Damage; 8] = [
        ("the last image is half written", &|| cut(60), 3),
        ("so is the first", &|| cut(std::fs::metadata(file()).unwrap().len() - 100), 3),
        ("the file is missing", &|| std::fs::remove_file(file()).unwrap(), 0),
        ("it is not one of ours", &|| std::fs::write(file(), [1; 5000]).unwrap(), 0),
        ("the database knows no images", &|| sql("ALTER TABLE archives DROP COLUMN image_at"), 3),
        ("the database knows no check values", &|| sql("ALTER TABLE archives DROP COLUMN checks"), 0),
        ("an older version replaced a listing", &|| sql("UPDATE archives SET indexed = indexed + 1"), 3),
        ("a stop while the file was written anew", &|| std::fs::write(dir.join("images-99.bin"), b"PWimage3").unwrap(), 3),
    ];
    for (what, damage, left) in damages {
        damage();
        // The test takes away one of the columns.
        let known = Connection::open(dir.join("archives.db")).unwrap().prepare("SELECT image_at FROM archives").is_ok();
        if !known {
            sql("ALTER TABLE archives DROP COLUMN image_names; ALTER TABLE archives DROP COLUMN image_entries; ALTER TABLE archives DROP COLUMN image_bytes;");
        }
        let a = open_dir(&dir, false).unwrap();
        reconcile(&a, &sr);
        assert_eq!(images(&a), if known { left } else { 0 }, "{what}");
        assert_eq!(only(&a, &sr, ""), want, "{what}");
        a.make_images(|| false).unwrap();
        assert!(images(&a) == 3 && all_images_whole(&a), "{what}");
        let checked: i64 = lock(&a.conn).query_row("SELECT count(*) FROM archives WHERE length(checks) = 20", [], |r| r.get(0)).unwrap();
        assert_eq!(checked, 3, "{what}");
        assert_eq!(only(&a, &sr, ""), want, "{what}");
        assert!(lock(&a.spoiled).is_empty() && lock(&a.damaged).is_empty(), "{what}");
        assert_eq!(only(&a, &sr, r"Q:\ report").len(), 3);
        assert_eq!(cached(&a).len(), 3, "its size is known at once");
        assert_eq!(std::fs::read_dir(&dir).unwrap().filter(|f| f.as_ref().unwrap().file_name().to_string_lossy().starts_with("images-")).count(), 1, "{what}");
    }
    std::fs::remove_dir_all(&dir).unwrap();
}

/// The file of the images is written anew when most of it is out of date.
#[test]
fn outdated_images_are_cleared_away() {
    for on_disk_too in [false, true] {
        let (dir, a, sr) = if on_disk_too {
            on_disk("tidy")
        } else {
            let (a, sr) = ready();
            (PathBuf::new(), a, sr)
        };
        let l = lease(&a, 1);
        list(&a, &l[B], 50, sample());
        list(&a, &l[D], 10, sample());
        let mut longest = 0;
        for size in 101..140 {
            sr.store.write().unwrap().set(30, Some(&file(20, "a.zip", size, false, 7)));
            reconcile(&a, &sr);
            lock(&a.leases).clear();
            let names = (0..20).map(|i| plain(&format!("{}/report.txt", size * 7919 + i), size)).collect();
            list(&a, &lease(&a, 1)[A], size, names);
            assert_eq!(only(&a, &sr, "report").len(), 22);
            a.make_images(|| false).unwrap();
            assert_eq!(only(&a, &sr, "report").len(), 22);
            assert_eq!(only(&a, &sr, &format!("size:{size}")).len(), 20);
            longest = longest.max(a.images.len());
        }
        assert!(lock(&a.spoiled).is_empty());
        assert!(longest < 8 << 10, "{longest}");
        if on_disk_too {
            drop(a);
            assert_eq!(std::fs::read_dir(&dir).unwrap().filter(|f| f.as_ref().unwrap().file_name().to_string_lossy().starts_with("images-")).count(), 1);
            let a = open_dir(&dir, false).unwrap();
            reconcile(&a, &sr);
            assert_eq!(only(&a, &sr, "report").len(), 22);
            assert!(lock(&a.spoiled).is_empty());
            drop(a);
            std::fs::remove_dir_all(&dir).unwrap();
        }
    }
}

/// Issue 526: a branch that does not fit as a whole costs no other its place,
/// however long its names and however many folders they imply.
#[test]
fn a_branch_larger_than_the_cache_leaves_it_alone() {
    let (a, sr) = ready();
    let l = lease(&a, 1);
    let long = |p: &str| -> Vec<ArchiveEntry> { (0..20).map(|i| plain(&format!("{p}{i}/{}", "report".repeat(40)), 1)).collect() };
    list(&a, &l[A], 100, long("a"));
    list(&a, &l[B], 50, long("b"));
    list(&a, &l[D], 10, sample());
    assert_eq!(only(&a, &sr, r"Q:\Docs\ report").len(), 40);
    assert_eq!(cached(&a), [A, B]);
    let both = lock(&a.cache).bytes;
    let known: u64 = a.searchable().unwrap().list.as_ref().unwrap()[..2].iter().map(|x| x.bytes + x.path.len() as u64).sum();
    assert_eq!(known, both, "what they take is known beforehand");
    forget_cached(&a);
    lock(&a.cache).set_limit(both - 1);
    assert_eq!(only(&a, &sr, r"Q:\Other\ report").len(), 1);
    assert_eq!(cached(&a), [D]);
    assert_eq!(only(&a, &sr, r"Q:\Docs\ report").len(), 40);
    assert_eq!(cached(&a), [D]);
}

/// Issue 592: preparing writes and lets go of each listing before it unpacks
/// the next, and keeps what is made when it is stopped.
#[test]
fn listings_are_prepared_one_at_a_time() {
    let (a, sr) = ready();
    let l = lease(&a, 1);
    [A, B, D].into_iter().zip([100, 50, 10]).for_each(|(p, size)| _ = list(&a, &l[p], size, sample()));
    lock(&a.conn).execute_batch("UPDATE archives SET image_at = 0;").unwrap();
    let written = Mutex::new(Vec::new());
    a.make_images(|| {
        let mut w = lock(&written);
        w.push(a.images.len());
        w.len() == 3
    })
    .unwrap();
    let w = lock(&written).clone();
    assert!(w.len() == 3 && w[0] < w[1] && w[1] < w[2], "{w:?}");
    assert_eq!(images(&a), 2, "made before the stop");
    a.make_images(|| false).unwrap();
    assert!(images(&a) == 3 && all_images_whole(&a));
    assert_eq!(only(&a, &sr, "report").len(), 3);
}

/// Issue 593: the file of the images could not be made at the start; once it
/// can, the images are made without a restart.
#[test]
fn a_missing_image_file_is_made_later() {
    let (dir, a, sr) = on_disk("later");
    let number = lock(&a.conn).query_row("SELECT value FROM meta WHERE key = 'images'", [], |r| r.get::<_, i64>(0)).unwrap();
    drop(a);
    let file = |n| dir.join(format!("images-{n}.bin"));
    std::fs::remove_file(file(number)).unwrap();
    // A folder in its place.
    std::fs::create_dir(file(number + 1)).unwrap();
    let a = open_dir(&dir, false).unwrap();
    reconcile(&a, &sr);
    let l = lease(&a, 1);
    [A, B, D].into_iter().zip([100, 50, 10]).for_each(|(p, size)| _ = list(&a, &l[p], size, sample()));
    assert!(a.make_images(|| false).is_err());
    assert_eq!((images(&a), only(&a, &sr, "report").len()), (0, 3), "from the packed entries");
    std::fs::remove_dir(file(number + 1)).unwrap();
    a.make_images(|| false).unwrap();
    assert!(images(&a) == 3 && all_images_whole(&a));
    let want = only(&a, &sr, "");
    drop(a);
    let a = open_dir(&dir, false).unwrap();
    reconcile(&a, &sr);
    assert!(images(&a) == 3 && all_images_whole(&a), "also after a restart");
    assert_eq!(only(&a, &sr, ""), want);
    drop(a);
    std::fs::remove_dir_all(&dir).unwrap();
}

/// Issue 510: a row that can be read but holds something else than the image,
/// or cannot even be taken for a row, gets the archive listed again.
#[test]
fn rows_that_disagree_with_the_image_are_damage() {
    let entry = |name: &str, crc: &str| ArchiveEntry { sum: sum("crc32", crc), ..plain(name, 1) };
    let packed = |e: ArchiveEntry| entries::pack(&[entries::check(e, 0).unwrap()]);
    let damages: [(&str, rusqlite::types::Value); 6] = [
        ("another path", packed(entry("rexort.txt", "00000001")).into()),
        ("another checksum", packed(entry("report.txt", "00000002")).into()),
        ("no checksum", packed(plain("report.txt", 1)).into()),
        ("not packed entries at all", "text".to_string().into()),
        ("another stored path", packed(ArchiveEntry { path: Some("report.txt".into()), ..entry("Report.txt", "00000001") }).into()),
        ("another size", packed(ArchiveEntry { size: 2, ..entry("report.txt", "00000001") }).into()),
    ];
    for (what, data) in damages {
        let (a, sr) = ready();
        let l = lease(&a, 1);
        list(&a, &l[A], 100, vec![entry("report.txt", "00000001")]);
        list(&a, &l[B], 50, vec![entry("report.txt", "00000003")]);
        lock(&a.conn).execute("UPDATE rows SET data = ?2 WHERE archive = ?1", params![l[A].0, data]).unwrap();
        let h = hits_as(&a, &sr, "report", ArchiveMode::Only, &ME).unwrap();
        let stored: Vec<_> = h.iter().map(|h| h.archive.as_ref().unwrap().get("stored").cloned()).collect();
        assert_eq!(stored, [None, Some(json!("report.txt"))], "{what}");
        assert_eq!(lock(&a.damaged).iter().copied().collect::<Vec<_>>(), [l[A].0], "{what}");
        a.repair().unwrap();
        assert_eq!(info(&a, A)["state"], json!("pending"), "{what}");
    }
}

/// Issue 510: no part of a path is left out, however long it is and wherever
/// the image shortens it.
#[test]
fn a_changed_name_below_long_folders_is_damage() {
    let deep = |leaf: &str| format!("{}/{}/{leaf}", "\u{4e00}".repeat(11_000), "\u{4e01}".repeat(11_000));
    let long = |end: &str| format!("report{}{end}", "\u{4e00}".repeat(30_000));
    for (is, was) in [(deep("report1.txt"), deep("report2.txt")), (long("1"), long("2"))] {
        let (a, sr) = ready();
        let l = lease(&a, 1);
        list(&a, &l[A], 100, vec![plain(&was, 1)]);
        let stored = || hits_as(&a, &sr, "file: report", ArchiveMode::Only, &ME).unwrap()[0].archive.as_ref().unwrap().get("stored").cloned();
        assert_eq!(stored(), Some(json!(was)));
        assert!(lock(&a.damaged).is_empty());
        lock(&a.conn).execute("UPDATE rows SET data = ?1", [entries::pack(&[entries::check(plain(&is, 1), 0).unwrap()])]).unwrap();
        assert_eq!(stored(), None);
        assert_eq!(lock(&a.damaged).len(), 1);
    }
}

/// Issue 609: a BLAKE2sp checksum is kept twice. When the two do not agree, no
/// details are given and the archive is listed again.
#[test]
fn blake2sp_checksums_have_to_agree() {
    let other = "ff".repeat(32);
    let entry = |value: &str| ArchiveEntry { sum: sum("blake2sp", value), ..plain("report.dll", 1) };
    let packed = |e: ArchiveEntry| entries::pack(&[entries::check(e, 0).unwrap()]).iter().map(|b| format!("{b:02x}")).collect::<String>();
    let damages = [
        ("another value in the row", format!("UPDATE rows SET data = x'{}'", packed(entry(&other)))),
        ("none in the row", format!("UPDATE rows SET data = x'{}'", packed(plain("report.dll", 1)))),
        ("another value to look up", format!("UPDATE blake SET value = x'{other}'")),
        ("none to look up", "DELETE FROM blake".into()),
        ("one more to look up", format!("INSERT INTO blake SELECT x'{other}', archive, entry FROM blake")),
        ("no value to look up", "UPDATE blake SET value = 'text'".into()),
    ];
    for (what, damage) in damages {
        let (a, sr) = ready();
        let l = lease(&a, 1);
        list(&a, &l[A], 100, vec![entry(BLAKE)]);
        list(&a, &l[B], 50, vec![entry(BLAKE)]);
        list(&a, &l[D], 10, vec![plain("report.dll", 1)]);
        let id = l[A].0;
        lock(&a.conn).execute_batch(&format!("{damage} WHERE archive = {id};")).unwrap();
        let sums = |q: &str| -> Vec<Value> { hits_as(&a, &sr, q, ArchiveMode::Only, &ME).unwrap().iter().map(|h| h.archive.as_ref().unwrap()["sum"]["value"].clone()).collect() };
        assert_eq!(sums("report"), [json!(null), json!(BLAKE), json!(null)], "{what}");
        assert_eq!(lock(&a.damaged).iter().copied().collect::<Vec<_>>(), [id], "{what}");
        if what.contains("more") {
            assert_eq!(sums(&format!("blake2sp:{other}")), [json!(null)], "found by a value it does not have");
        }
        a.repair().unwrap();
        assert_eq!((&info(&a, A)["state"], &info(&a, B)["state"]), (&json!("pending"), &json!("current")), "{what}");
    }
}

/// Check values are added to a listing of an older version, and count from then
/// on; those of the listing it replaced do not.
#[test]
fn older_listings_get_check_values() {
    for older in ["UPDATE archives SET image_at = 0, checks = NULL", "UPDATE archives SET indexed = indexed + 1"] {
        let (a, sr) = ready();
        list(&a, &lease(&a, 1)[A], 100, vec![plain("report.txt", 1)]);
        lock(&a.conn).execute_batch(older).unwrap();
        a.change_mem(|m| m.list = None);
        let stored = || hits_as(&a, &sr, "report", ArchiveMode::Only, &ME).unwrap()[0].archive.as_ref().unwrap().get("stored").cloned();
        assert_eq!(stored(), Some(json!("report.txt")), "{older}");
        assert!(lock(&a.damaged).is_empty());
        a.make_images(|| false).unwrap();
        assert_eq!(stored(), Some(json!("report.txt")), "{older}");
        assert!(lock(&a.damaged).is_empty() && lock(&a.spoiled).is_empty() && all_images_whole(&a));
        lock(&a.conn).execute("UPDATE rows SET data = ?1", [entries::pack(&[entries::check(ArchiveEntry { modified: T0 + 1, ..plain("report.txt", 1) }, 0).unwrap()])]).unwrap();
        assert_eq!(stored(), None, "{older}");
        // An image is never made again from rows that were changed.
        lock(&a.conn).execute_batch("UPDATE archives SET image_at = 0;").unwrap();
        a.make_images(|| false).unwrap();
        assert_eq!((images(&a), info(&a, A)["state"].clone()), (0, json!("pending")), "{older}");
    }
}

/// An image keeps 64 KB of a name; that is not damage.
#[test]
fn very_long_names_are_not_damage() {
    let (a, sr) = ready();
    let long = format!("report-{}", "\u{4e00}".repeat(30_000));
    list(&a, &lease(&a, 1)[A], 100, vec![plain(&long, 1), plain(&format!("{long}\\below.txt"), 1)]);
    let mut h = hits_as(&a, &sr, "report- | below", ArchiveMode::Only, &ME).unwrap();
    h.retain(|h| !h.folder); // one is implied
    assert!(h.len() == 2 && h.iter().all(|h| h.archive.as_ref().unwrap()["stored"].as_str().unwrap().starts_with(&long)));
    assert!(lock(&a.damaged).is_empty());
}

/// Does something while a search has its reader, once.
struct Within<'a>(&'a ArchiveStore, AtomicU32, &'a (dyn Fn() + Sync));

impl ArchiveSource for Within<'_> {
    fn details(&self, wanted: &[Wanted]) -> Vec<Option<ArchiveDetail>> {
        self.0.details(wanted)
    }
    fn blake2sp(&self, value: &str) -> Result<Vec<(i64, u32)>, String> {
        self.0.blake2sp(value)
    }
    fn zone(&self) -> Arc<Zone> {
        self.0.zone()
    }
    fn fits(&self, bytes: u64) -> bool {
        self.0.fits(bytes)
    }
    fn read(&self, keep: bool, work: &mut dyn FnMut(&mut dyn ArchiveReader) -> Result<(), String>) -> Result<(), String> {
        self.0.read(keep, &mut |reader| {
            if self.1.fetch_add(1, Ordering::Relaxed) == 0 {
                (self.2)();
            }
            work(reader)
        })
    }
}

/// Issue 522: a search that began before the time zone changed leaves nothing
/// of the old zone in the cache.
#[test]
fn a_running_search_keeps_no_times_of_the_old_zone() {
    let (a, sr) = ready();
    let a = &a;
    let time = |y, m, d, hours: u64| (days_from_civil(y, m, d) + 134_774) as u64 * 24 * HOUR + hours * HOUR;
    let entry = |name: &str, modified: u64| ArchiveEntry { modified, zone: Some("local".into()), ..plain(name, 1) };
    // Two on the day the clock changes in the west, and the last hour of the range.
    let (one, three, last) = (time(2025, 3, 9, 1), time(2025, 3, 9, 3), time(2025, 8, 18, 23));
    list(a, &lease(a, 1)[A], 100, vec![entry("a.txt", one), entry("b.txt", three), entry("c.txt", last)]);
    *lock(&a.zone) = west;
    let branch = r"Q:\Docs\ ext:txt dm:2025-03-09..2025-08-18";
    std::thread::scope(|scope| {
        let (done, end) = std::sync::mpsc::channel();
        let end = Mutex::new(end);
        let act = || {
            let done = done.clone();
            scope.spawn(move || {
                *lock(&a.zone) = east;
                drop(a.searchable().unwrap()); // another search begins
                let _ = done.send(());
            });
            // Enough for it, unless it waits for this search.
            let _ = lock(&end).recv_timeout(Duration::from_millis(400));
        };
        let mem = a.searchable().unwrap();
        let source = Within(a, AtomicU32::new(0), &act);
        let Outcome::Done(view) = mem.view(std::slice::from_ref(&sr), &ME, &source) else { panic!() };
        let Outcome::Done(r) = query_with(std::slice::from_ref(&sr), &query(branch), &ME, None, Some(&view)).unwrap() else { panic!() };
        assert_eq!(r.hits.iter().map(|h| h.modified).collect::<Vec<_>>(), [one + 8 * HOUR, three + 7 * HOUR, last + 7 * HOUR], "all of one zone");
    });
    let later = hits_as(a, &sr, branch, ArchiveMode::Only, &ME).unwrap();
    assert_eq!(later.iter().map(|h| h.modified).collect::<Vec<_>>(), [one, three, last].map(|t| t - 9 * HOUR));
}

/// Issue 595: hits with equal sort values come by when their archive was first
/// found, then as in the archive; descending is the exact reverse. Neither a
/// new listing nor a restart changes that.
#[test]
fn equal_hits_have_one_order() {
    let (dir, a, sr) = on_disk("ties");
    let files = || vec![plain("m.txt", 7), plain("c.txt", 7)];
    // The later one is listed first.
    let l = lease(&a, 1);
    let mut both = [(l[A].0, A, 100), (l[D].0, D, 10)];
    both.sort();
    both.iter().rev().for_each(|&(_, p, size)| _ = list(&a, &l[p], size, files()));
    let want: Vec<String> = both.iter().flat_map(|b| ["m.txt", "c.txt"].map(|n| format!(r"{}\{n}", b.1))).collect();
    let check = |a: &ArchiveStore, what: &str| {
        for (sort, descending) in [SortKey::Size, SortKey::Created, SortKey::Modified].into_iter().flat_map(|s| [(s, false), (s, true)]) {
            let mem = a.searchable().unwrap();
            let Outcome::Done(view) = mem.view(std::slice::from_ref(&sr), &ME, a) else { panic!() };
            let q = QueryRequest { sort, descending, ..query("ext:txt") };
            let Outcome::Done(r) = query_with(std::slice::from_ref(&sr), &q, &ME, None, Some(&view)).unwrap() else { panic!() };
            let mut got: Vec<String> = r.hits.into_iter().map(|h| h.path).collect();
            if descending {
                got.reverse();
            }
            assert_eq!(got, want, "{what}, descending {descending}");
        }
    };
    check(&a, "listed in the other order");
    drop(a);
    let a = open_dir(&dir, false).unwrap();
    reconcile(&a, &sr);
    check(&a, "after a restart");
    drop(a);
    std::fs::remove_dir_all(&dir).unwrap();
}

/// Issue 595: a folder has the place where its path first occurs, also when that
/// is in the path of an entry and it is listed itself only later.
#[test]
fn a_folder_comes_where_it_is_first_named() {
    let (a, sr) = ready();
    let folder = |name: &str| ArchiveEntry { folder: true, ..plain(name, 0) };
    list(&a, &lease(&a, 1)[A], 100, vec![plain("m.txt", 1), plain("z/k/c.txt", 1), folder("b/"), folder("z/"), plain("b/a.txt", 1)]);
    let mem = a.searchable().unwrap();
    let Outcome::Done(view) = mem.view(std::slice::from_ref(&sr), &ME, &a) else { panic!() };
    // All are equal by the time of creation.
    let q = QueryRequest { sort: SortKey::Created, ..query("") };
    let Outcome::Done(r) = query_with(std::slice::from_ref(&sr), &q, &ME, None, Some(&view)).unwrap() else { panic!() };
    let got: Vec<&str> = r.hits.iter().map(|h| &h.path[A.len() + 1..]).collect();
    assert_eq!(got, ["m.txt", "z", r"z\k", r"z\k\c.txt", "b", r"b\a.txt"]);
    assert_eq!((&r.hits[1].archive.as_ref().unwrap()["index"], r.hits[2].archive.as_ref().unwrap().get("index")), (&json!(3), None), "z is listed, k is not");
}
