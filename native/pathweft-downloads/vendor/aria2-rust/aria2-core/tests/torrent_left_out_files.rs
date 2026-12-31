//! What files that nobody chose take on the disk, beside a running download (#855).
#![cfg(all(windows, feature = "bittorrent", feature = "metalink"))]

use std::os::windows::ffi::OsStrExt;
use std::path::Path;
use std::sync::atomic::Ordering;
use std::time::Duration;

use aria2_core::filesystem::control_file::{ControlFile, ControlFileInFlightPiece};
use aria2_core::request::request_group::{DownloadOptions, DownloadStatus};

#[allow(dead_code)]
#[path = "fixtures/local_swarm.rs"]
mod local_swarm;

use local_swarm::*;

const PIECE: usize = 4 * BLOCK;
const BIG: usize = 1024 * 1024;
/// Name and length. Only `chosen` is chosen: it shares its first piece with `before` and its last with `behind`.
const FILES: [(&str, usize); 8] = [
    ("before", BIG + 1000),
    ("chosen", 3 * PIECE),
    ("behind", BIG),
    ("data", BIG),
    ("row", BIG),
    ("short", BIG),
    ("begun", BIG),
    ("zeros", BIG),
];

async fn torrent(allow: usize) -> Swarm {
    let list =
        FILES.map(|(name, length)| format!("d6:lengthi{length}e4:pathl{}:{name}ee", name.len()));
    let length = FILES.iter().map(|(_, length)| length).sum();
    let files = format!("5:filesl{}e4:name3:set", list.concat());
    swarm_of(&files, length, PIECE, Duration::from_millis(1), allow).await
}

/// What the torrent holds in this file.
fn real<'a>(swarm: &'a Swarm, name: &str) -> &'a [u8] {
    let at = FILES.iter().position(|(n, _)| *n == name).unwrap();
    let start = FILES[..at].iter().map(|(_, l)| l).sum::<usize>();
    &swarm.seed.data[start..start + FILES[at].1]
}

fn taken(path: &Path) -> usize {
    let name = path
        .as_os_str()
        .encode_wide()
        .chain([0])
        .collect::<Vec<_>>();
    let mut high = 0;
    // SAFETY: the name ends with a zero and `high` outlives the call.
    let low = unsafe {
        windows_sys::Win32::Storage::FileSystem::GetCompressedFileSizeW(name.as_ptr(), &mut high)
    };
    assert!(low != u32::MAX, "{}", std::io::Error::last_os_error());
    (high as usize) << 32 | low as usize
}

/// As the work on it leaves a file when it ends after this many bytes.
fn give_back_first(path: &Path, bytes: usize) {
    use std::os::windows::io::AsRawHandle;
    use windows_sys::Win32::System::IO::DeviceIoControl;
    use windows_sys::Win32::System::Ioctl::{
        FILE_ZERO_DATA_INFORMATION, FSCTL_SET_SPARSE, FSCTL_SET_ZERO_DATA,
    };
    let file = std::fs::OpenOptions::new().write(true).open(path).unwrap();
    let first = FILE_ZERO_DATA_INFORMATION {
        FileOffset: 0,
        BeyondFinalZero: bytes as i64,
    };
    let size = size_of_val(&first) as u32;
    for (code, input, size) in [
        (FSCTL_SET_SPARSE, std::ptr::null(), 0),
        (FSCTL_SET_ZERO_DATA, (&raw const first).cast(), size),
    ] {
        let (none, mut returned) = (std::ptr::null_mut(), 0);
        // SAFETY: the file is open, and `first` has the size that is told and lives through the call.
        let done = unsafe {
            DeviceIoControl(file.as_raw_handle(), code, input, size, none, 0, &mut returned, std::ptr::null_mut())
        };
        assert!(done != 0, "{}", std::io::Error::last_os_error());
    }
}

fn chosen_only(engine: &Engine) -> DownloadOptions {
    DownloadOptions {
        select_file: Some("2".into()),
        file_allocation: Some("prealloc".into()),
        ..engine.options()
    }
}

/// As Pathweft adds it: shared pieces of files that are not chosen go into a file of their own.
fn with_part_file(engine: &Engine) -> DownloadOptions {
    let parts = engine.dir.path().join("parts");
    DownloadOptions {
        pathweft_part_dir: Some(parts.to_string_lossy().into_owned()),
        ..chosen_only(engine)
    }
}

#[tokio::test]
async fn a_file_beside_a_chosen_one_takes_only_what_was_written() {
    let (engine, swarm) = (Engine::start(), torrent(ALL).await);
    let gid = engine.add(1, "bt://1", Some(&swarm.torrent), chosen_only(&engine));
    let result = engine.ended(gid, 20).await;
    assert_eq!(
        result.status,
        DownloadStatus::Complete,
        "{}",
        result.message
    );
    let set = engine.dir.path().join("set");
    let read = |name: &str| std::fs::read(set.join(name)).unwrap();
    assert!(read("chosen") == real(&swarm, "chosen"));
    assert!(taken(&set.join("chosen")) >= 3 * PIECE);
    // The first shares its last 1000 bytes.
    let before = read("before");
    assert_eq!(before.len(), BIG + 1000);
    assert!(before[BIG..] == real(&swarm, "before")[BIG..]);
    assert!(before[..BIG].iter().all(|byte| *byte == 0));
    assert!(taken(&set.join("before")) <= PIECE);
    let behind = read("behind");
    assert!(behind[..] == real(&swarm, "behind")[..behind.len()]);
    assert!(taken(&set.join("behind")) <= PIECE);
    assert!(!set.join("data").exists());
    engine.stop().await;
}

#[tokio::test]
async fn space_that_an_older_version_reserved_is_given_back() {
    // The first run starts beside a file that was there before. It gets the first shared piece.
    let (engine, swarm) = (Engine::start(), torrent(4).await);
    let seed = &swarm.seed;
    seed.have.send_replace(vec![BIG / PIECE]);
    let set = engine.dir.path().join("set");
    std::fs::create_dir(&set).unwrap();
    std::fs::write(set.join("zeros"), vec![0; BIG]).unwrap();
    let gid = engine.add(1, "bt://1", Some(&swarm.torrent), with_part_file(&engine));
    engine.has(gid, PIECE).await;
    tokio::time::sleep(Duration::from_millis(300)).await;
    assert!(taken(&set.join("zeros")) >= BIG, "it was there before");
    let dir = engine.stop().await;
    assert!(dir.path().join("set.aria2").exists());

    // As the older version left it.
    let mut before = vec![0; BIG + 1000];
    before[BIG..].copy_from_slice(&real(&swarm, "before")[BIG..]);
    let mut data = vec![0; BIG];
    data[BIG - 1] = 1;
    let zeros = vec![0; BIG];
    for (name, content) in [
        ("before", &before),
        ("behind", &zeros),
        ("data", &data),
        ("row", &zeros),
        ("short", &zeros[1..].to_vec()),
        ("begun", &zeros),
    ] {
        let path = set.join(name);
        let _ = std::fs::remove_file(&path);
        std::fs::write(&path, content).unwrap();
        assert!(taken(&path) >= BIG - 1, "{name}");
    }
    // #1013: the work on this one ended in the middle.
    give_back_first(&set.join("zeros"), BIG / 2);
    assert_eq!(taken(&set.join("zeros")), BIG / 2);
    std::fs::write(set.join("row.aria2"), b"of another row").unwrap();
    // One block of its second piece is there and noted in the control file.
    let start = FILES[..6].iter().map(|(_, l)| l).sum::<usize>();
    let piece = start / PIECE + 1;
    let block = piece * PIECE - start..piece * PIECE - start + BLOCK;
    let mut begun = zeros.clone();
    begun[block.clone()].copy_from_slice(&real(&swarm, "begun")[block]);
    std::fs::write(set.join("begun"), &begun).unwrap();
    let mut control = ControlFile::load(&dir.path().join("set.aria2"))
        .await
        .unwrap()
        .unwrap();
    control.set_in_flight_pieces(vec![ControlFileInFlightPiece {
        index: piece as u32,
        length: PIECE as u32,
        bitfield: vec![0b1000_0000],
    }]);
    control.save().await.unwrap();

    seed.have
        .send_replace((0..seed.data.len().div_ceil(PIECE)).collect());
    seed.allow.send_replace(ALL);
    let engine = Engine::start_in(dir, None);
    let gid = engine.add(2, "bt://1", Some(&swarm.torrent), with_part_file(&engine));
    let result = engine.ended(gid, 20).await;
    assert_eq!(
        result.status,
        DownloadStatus::Complete,
        "{}",
        result.message
    );
    assert_eq!(
        seed.again.load(Ordering::SeqCst),
        0,
        "a checked piece came again"
    );

    // `behind` waits for the last shared piece, so it is the last one.
    tokio::time::timeout(Duration::from_secs(20), async {
        while taken(&set.join("behind")) > PIECE {
            tokio::time::sleep(Duration::from_millis(20)).await;
        }
    })
    .await
    .expect("the space is not given back");
    for name in ["before", "zeros"] {
        assert!(taken(&set.join(name)) <= PIECE, "{name}");
    }
    assert!(taken(&set.join("begun")) <= 3 * PIECE);
    for name in ["data", "row", "short"] {
        assert!(taken(&set.join(name)) >= BIG - 1, "{name}");
    }
    assert!(taken(&set.join("chosen")) >= 3 * PIECE);

    let read = |name: &str| std::fs::read(set.join(name)).unwrap();
    assert!(read("chosen") == real(&swarm, "chosen"));
    assert!(read("before") == before);
    assert!(read("behind") == zeros);
    assert!(read("zeros") == zeros);
    assert!(read("begun") == begun);
    assert!(read("data") == data);
    assert!(read("row") == zeros);
    assert!(read("short") == zeros[1..]);
    assert!(read("row.aria2") == b"of another row");
    engine.stop().await;
}
