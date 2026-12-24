//! Memory measurements for the index service (tests only, ignored by default).
//! The service's private bytes minus what its stores report grew a few MB a
//! day. Each test repeats one part of the service's work over simulated days
//! and prints private bytes, the live Rust heap, the bytes the stores report,
//! and what is left. A growing heap is something the service keeps; private
//! bytes growing over a flat heap is freed memory Windows keeps committed.
//!
//! Run one at a time:
//! cargo test --release -- --ignored NAME --test-threads=1 --nocapture

use crate::config::Config;
use crate::heap_count;
use crate::kinds;
use crate::pipe;
use crate::sched::Schedule;
use crate::security::ClientToken;
use crate::state::{Kind, Options, Service, Slot};
use crate::watch;
use pathweft_index::ffi::*;
use pathweft_index::protocol::{QueryRequest, Request};
use pathweft_index::store::{Entry, Store, ATTR_DIRECTORY};
use std::collections::HashMap;
use std::sync::{Arc, RwLock};

const ROOT: u32 = 5;
const DIRS: u32 = 20_000;
const FILES: u32 = 600_000;

struct Rng(u64);

impl Rng {
    fn next(&mut self) -> u64 {
        self.0 ^= self.0 >> 12;
        self.0 ^= self.0 << 25;
        self.0 ^= self.0 >> 27;
        self.0.wrapping_mul(0x2545_F491_4F6C_DD1D)
    }
    fn below(&mut self, n: u32) -> u32 {
        (self.next() % n.max(1) as u64) as u32
    }
}

fn private_bytes() -> i64 {
    let mut mem = PROCESS_MEMORY_COUNTERS_EX { cb: std::mem::size_of::<PROCESS_MEMORY_COUNTERS_EX>() as u32, ..Default::default() };
    let cb = mem.cb;
    unsafe {
        K32GetProcessMemoryInfo(GetCurrentProcess(), &mut mem, cb);
    }
    mem.PrivateUsage as i64
}

fn mib(b: i64) -> f64 {
    b as f64 / 1_048_576.0
}

fn report(what: &str, stores: u64) {
    let (private, heap, stores) = (private_bytes(), heap_count::total() as i64, stores as i64);
    println!(
        "{what:<28} private {:7.2}  heap {:7.2}  stores {:7.2} | heap outside stores {:6.2}  private outside heap {:6.2}  private outside stores {:6.2} MiB",
        mib(private),
        mib(heap),
        mib(stores),
        mib(heap - stores),
        mib(private - heap),
        mib(private - stores)
    );
}

fn entry(parent: u32, name: String, size: u64, dir: bool, sec: u32) -> Entry {
    Entry { parent, name, size, mtime: 134_000_000_000_000_000 + size, ctime: 1, attrs: if dir { ATTR_DIRECTORY } else { 0x20 }, sec }
}

/// An NTFS-like volume on a drive letter that does not exist.
fn volume(files: u32) -> Store {
    let mut s = Store::with_capacity(ROOT, "Q:", (DIRS + files) as usize, (DIRS + files) as usize + 100);
    for d in 0..DIRS {
        let parent = if d < 200 { ROOT } else { 100 + d % 200 };
        s.set(100 + d, Some(&entry(parent, format!("folder-{d}"), 0, true, 256 + d % 500)));
    }
    for f in 0..files {
        s.set(100 + DIRS + f, Some(&entry(100 + f % DIRS, format!("file-{}.txt", f % 200_000), 100 + f as u64, false, 256 + f % 500)));
    }
    s
}

fn service() -> Arc<Service> {
    let opts = Options {
        pipe: r"\\.\pipe\pathweft-index-memory-test".into(),
        config_path: std::env::temp_dir().join("pathweft-index-memory-test.json"),
        volumes: Some(Vec::new()),
        folders: false,
        persist_config: false,
        content_dir: None,
        archive_dir: None,
        protect_content: false,
        folder_cache: None,
        kinds_cache: None,
        kinds_worker: false,
    };
    let config: Config = serde_json::from_str("{}").unwrap();
    Arc::new(Service::new(opts, config, Ok(None)))
}

fn client() -> ClientToken {
    unsafe {
        let mut token: HANDLE = std::ptr::null_mut();
        assert_ne!(OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY | TOKEN_DUPLICATE | TOKEN_IMPERSONATE, &mut token), 0);
        ClientToken { token: Handle(token), sid: "S-1-5-21-1-2-3-1001".into(), elevated: false }
    }
}

/// One simulated hour of file changes, applied as `ntfs::follow` does.
fn churn(slot: &Slot, rng: &mut Rng, changes: u32, fresh: &mut u64) {
    let store = slot.store();
    let mut left = changes;
    while left > 0 {
        let n = (1 + rng.below(120)).min(left);
        left -= n;
        let mut batch = Vec::new();
        for _ in 0..n {
            let key = 100 + DIRS + rng.below(FILES + FILES / 8);
            let e = match rng.below(100) {
                0..=29 => None,
                30..=59 => {
                    *fresh += 1;
                    let long = "x".repeat(rng.below(60) as usize);
                    Some(entry(100 + rng.below(DIRS), format!("new-{}{long}.obj", *fresh), rng.next() % 1_000_000, false, 256))
                }
                _ => Some(entry(100 + key % DIRS, format!("file-{}.txt", key % 200_000), rng.next() % 1_000_000, false, 256)),
            };
            batch.push((key, e));
        }
        store.write().unwrap().apply_batch(&batch);
    }
    // `ntfs::compact`
    let (names, records) = {
        let st = store.read().unwrap();
        (st.needs_compaction(), st.needs_reclaim())
    };
    if records {
        let plan = store.read().unwrap().reclaim_plan();
        store.write().unwrap().apply_reclaim(&plan);
    }
    if names {
        let (arena, offsets) = store.read().unwrap().compacted();
        store.write().unwrap().install_compacted(arena, offsets);
    }
}

fn ask(svc: &Arc<Service>, c: &ClientToken, req: Request) -> usize {
    let r = pipe::handle(svc, c, req);
    assert!(r.ok, "{:?}", r.error);
    serde_json::to_vec(&r).unwrap().len()
}

fn search(text: &str, count: u32) -> Request {
    Request::Query(QueryRequest { query: text.into(), count, ..Default::default() })
}

/// One simulated hour of requests: searches, folder sizes, kinds, status.
fn requests(svc: &Arc<Service>, c: &ClientToken, rng: &mut Rng) {
    ask(svc, c, search(&format!("file-{}", rng.below(200_000)), 100));
    ask(svc, c, search("ext:txt", 1_000));
    ask(svc, c, Request::FolderSizes { paths: (0..200).map(|_| format!("Q:\\folder-{}", rng.below(200))).collect() });
    ask(svc, c, Request::FileKinds { paths: (0..50).map(|_| format!("Q:\\folder-{}\\file-1.txt", rng.below(200))).collect() });
    ask(svc, c, Request::Status);
}

/// Three days of changes on one volume, then three with requests, then
/// searches with large answers, then changes alone again.
#[test]
#[ignore = "measurement"]
fn volume_changes_and_requests() {
    let svc = service();
    let slot = svc.add_slot("Q:".into(), Kind::Ntfs).unwrap();
    report("start", 0);
    slot.install(volume(FILES));
    slot.set_state("ready");
    let bytes = |s: &Slot| s.store().read().unwrap().memory_bytes();
    report("loaded", bytes(&slot));
    let (c, mut rng, mut fresh) = (client(), Rng(7), 0u64);
    for day in 1..=3 {
        for _ in 0..24 {
            churn(&slot, &mut rng, 60_000, &mut fresh);
        }
        report(&format!("changes, day {day}"), bytes(&slot));
    }
    for day in 1..=3 {
        for _ in 0..24 {
            churn(&slot, &mut rng, 60_000, &mut fresh);
            requests(&svc, &c, &mut rng);
        }
        report(&format!("changes + requests, day {day}"), bytes(&slot));
    }
    for n in [1_000, 10_000, 50_000, 1_000] {
        for _ in 0..10 {
            ask(&svc, &c, search("file", n));
        }
        report(&format!("searches for {n}"), bytes(&slot));
    }
    for day in 1..=3 {
        for _ in 0..24 {
            churn(&slot, &mut rng, 60_000, &mut fresh);
        }
        report(&format!("changes again, day {day}"), bytes(&slot));
    }
}

/// Four days of scheduled checks and notifications on folder roots.
#[test]
#[ignore = "measurement"]
fn folder_checks() {
    const FOLDERS: u32 = 145_000;
    let mut tree: HashMap<String, Vec<Entry>> = HashMap::new();
    let mut st = Store::new(0, "R:", 1024);
    let mut key = 1u32;
    for d in 0..FOLDERS {
        let e = entry(0, format!("d{d}"), 0, true, 0);
        tree.entry("R:".into()).or_default().push(e.clone());
        st.set(key, Some(&e));
        let dir = key;
        key += 1;
        let mut files = Vec::new();
        for f in 0..4u64 {
            let e = entry(dir, format!("item-{d}-{f}.dat"), f, false, 0);
            st.set(key, Some(&e));
            files.push(e);
            key += 1;
        }
        tree.insert(format!("R:\\d{d}"), files);
    }
    st.shrink();
    let store = RwLock::new(st);
    let bytes = |s: &RwLock<Store>| s.read().unwrap().memory_bytes();
    println!("the test's own folder tree holds {:.2} MiB, included below", mib(heap_count::total() as i64 - bytes(&store) as i64));
    let mut plan = Schedule::new(15 * 60, 360 * 60);
    let mut now = 2_000_000_000u64;
    plan.add(0, 0, now);
    for d in 0..FOLDERS {
        plan.add(1 + d * 5, if d % 50 == 0 { now - 3_600 } else { 0 }, now);
    }
    report("scheduled", bytes(&store));
    let mut rng = Rng(11);
    let mut size = 10u64;
    let mut walk = |_: u32, _: &str, _: &mut u32, _: &mut dyn FnMut(u32, Entry)| {};
    for quarter in 1..=16 {
        let end = now + 6 * 3_600;
        while now < end {
            // notifications: 200 changed files in a burst every five minutes
            let mut changed = Vec::new();
            for _ in 0..200 {
                let d = rng.below(3_000);
                size += 1;
                let v = tree.get_mut(&format!("R:\\d{d}")).unwrap();
                let i = rng.below(v.len() as u32) as usize;
                v[i].size = size;
                changed.push(format!("d{d}\\{}", v[i].name));
            }
            let a = watch::reconcile(&store, &changed, &mut |p| tree.get(p).cloned(), &mut walk);
            for &(k, c) in &a.listed {
                if c {
                    plan.changed(k, now);
                }
            }
            loop {
                let due = plan.due(now, 256);
                if due.is_empty() {
                    break;
                }
                let a = watch::relist(&store, &due, &mut |p| tree.get(p).cloned(), &mut walk);
                for &(k, c) in &a.listed {
                    if c {
                        plan.changed(k, now);
                    } else {
                        plan.unchanged(k, now);
                    }
                }
            }
            now += 300;
        }
        report(&format!("checks, hour {}", quarter * 6), bytes(&store));
    }
    println!("{} folders planned", plan.len());
    drop(plan);
    report("schedule dropped", bytes(&store));
}

/// The kind worker's list of files it could not read: what one entry costs,
/// and whether entries go when the files do.
#[test]
#[ignore = "measurement"]
fn unreadable_files() {
    const N: u32 = 100_000;
    let slot = Slot::new(0, "Q:".into(), Kind::Ntfs);
    slot.install(volume(N));
    let store = slot.store();
    // Nothing on drive Q: can be opened, so every file fails.
    let mut pass = kinds::FailedPass::new(store.clone());
    for round in 1..=4u32 {
        let failed = pass.run();
        println!("round {round}: {N} unreadable files in the store, {failed} kept, {:.2} MiB of table", mib(pass.table_bytes() as i64));
        report(&format!("round {round}"), store.read().unwrap().memory_bytes());
        // every file is deleted, and half a volume of new ones appears
        let base = 100 + DIRS + (round - 1) * N;
        let gone: Vec<(u32, Option<Entry>)> = (0..N).map(|i| (base + i, None)).collect();
        let new: Vec<(u32, Option<Entry>)> =
            (0..N).map(|i| (base + N + i, Some(entry(100 + i % DIRS, format!("r{round}-{i}.tmp"), 7 + round as u64, false, 256)))).collect();
        let mut st = store.write().unwrap();
        st.apply_batch(&gone);
        println!("  every file deleted: {} still kept", pass.kept());
        if round % 2 == 0 {
            // as `ntfs::compact` does, but not in every round
            let plan = st.reclaim_plan();
            st.apply_reclaim(&plan);
        }
        st.apply_batch(&new);
    }
}
