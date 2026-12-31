//! A last piece that is shorter than the others stays in its place and damages no other (#820).
#![cfg(all(feature = "bittorrent", feature = "metalink"))]

use std::sync::atomic::Ordering;
use std::time::Duration;

use aria2_core::filesystem::control_file::{ControlFile, ControlFileInFlightPiece};
use aria2_core::request::request_group::{DownloadStatus, GroupId};

#[allow(dead_code)]
#[path = "fixtures/local_swarm.rs"]
mod local_swarm;

use local_swarm::*;

const PIECE: usize = 4 * BLOCK;
const QUICK: Duration = Duration::from_millis(1);

/// The third piece is checked, then the short fourth one is fetched, then the others.
async fn fetch_the_last_piece_in_the_middle(engine: &Engine, gid: GroupId, swarm: &Swarm) {
    engine.has(gid, PIECE).await;
    swarm.seed.have.send_replace(vec![2, 3]);
    engine.has(gid, 2 * PIECE - SHORT).await;
    swarm.seed.have.send_replace(vec![0, 1, 2, 3]);
}

#[tokio::test]
async fn a_short_last_piece_in_the_middle_of_a_download() {
    let (engine, swarm) = (Engine::start(), swarm(4, PIECE, QUICK, ALL).await);
    swarm.seed.have.send_replace(vec![2]);
    let gid = engine.add(1, "bt://1", Some(&swarm.torrent), engine.options());
    fetch_the_last_piece_in_the_middle(&engine, gid, &swarm).await;
    engine.completes(gid, &swarm).await;
    engine.stop().await;
}

#[tokio::test]
async fn a_short_last_piece_of_several_files() {
    let length = 4 * PIECE - SHORT;
    let first = PIECE + 1000;
    let files = format!(
        "5:filesld6:lengthi{first}e4:pathl1:aeed6:lengthi{}e4:pathl1:beee4:name3:set",
        length - first
    );
    let (engine, swarm) = (
        Engine::start(),
        swarm_of(&files, length, PIECE, QUICK, ALL).await,
    );
    swarm.seed.have.send_replace(vec![2]);
    let gid = engine.add(1, "bt://1", Some(&swarm.torrent), engine.options());
    fetch_the_last_piece_in_the_middle(&engine, gid, &swarm).await;
    let result = engine.ended(gid, 20).await;
    assert_eq!(
        result.status,
        DownloadStatus::Complete,
        "{}",
        result.message
    );
    let set = engine.dir.path().join("set");
    let mut data = std::fs::read(set.join("a")).unwrap();
    data.extend(std::fs::read(set.join("b")).unwrap());
    assert!(data == swarm.seed.data);
    engine.stop().await;
}

#[tokio::test]
async fn a_resumed_short_last_piece_leaves_the_checked_one_alone() {
    let (engine, swarm) = (Engine::start(), swarm(2, PIECE, QUICK, 4).await);
    let seed = &swarm.seed;
    seed.have.send_replace(vec![0]);
    let gid = engine.add(1, "bt://1", Some(&swarm.torrent), engine.options());
    engine.has(gid, PIECE).await;
    let dir = engine.stop().await;

    // Saved between the blocks of the last piece, once in the running download and once at its end.
    seed.have.send_replace(vec![0, 1]);
    seed.allow.send_replace(6);
    let engine = Engine::start_in(dir, None);
    let gid = engine.add(2, "bt://1", Some(&swarm.torrent), engine.options());
    tokio::time::timeout(Duration::from_secs(20), async {
        while seed.sent.lock().unwrap().len() < 6 {
            tokio::time::sleep(Duration::from_millis(20)).await;
        }
    })
    .await
    .expect("the last piece does not come");
    tokio::time::sleep(Duration::from_millis(300)).await;
    engine.save_session().await;
    tokio::time::sleep(Duration::from_millis(300)).await;
    engine.has(gid, PIECE).await;
    let checked = |dir: &std::path::Path| {
        let file = std::fs::read(dir.join(NAME)).unwrap();
        assert!(
            file[..PIECE] == seed.data[..PIECE],
            "the checked piece is damaged"
        );
    };
    checked(engine.dir.path());
    let dir = engine.stop().await;
    checked(dir.path());

    seed.allow.send_replace(ALL);
    let engine = Engine::start_in(dir, None);
    let gid = engine.add(3, "bt://1", Some(&swarm.torrent), engine.options());
    engine.completes(gid, &swarm).await;
    let again = seed.again.load(Ordering::SeqCst);
    assert!(again <= 2, "{again} blocks fetched again");
    engine.stop().await;
}

/// What 1.1.297 left: the blocks of the last piece are on a checked one, and the state says that they are there.
#[tokio::test]
async fn a_file_damaged_by_an_old_version_ends_right() {
    let (engine, swarm) = (Engine::start(), swarm(4, PIECE, QUICK, ALL).await);
    let seed = &swarm.seed;
    let short = PIECE - SHORT;
    let mut file = seed.data[..3 * PIECE].to_vec();
    file.resize(3 * short + 2 * BLOCK, 0);
    file[3 * short..3 * short + 2 * BLOCK]
        .copy_from_slice(&seed.data[3 * PIECE..3 * PIECE + 2 * BLOCK]);
    let path = engine.dir.path().join(NAME);
    std::fs::write(&path, &file).unwrap();
    let state = ControlFile::control_path_for(&path);
    let mut state = ControlFile::open_or_create(&state, seed.data.len() as u64, 4)
        .await
        .unwrap();
    state.mark_torrent_checkpoint();
    state.set_torrent_info_hash(seed.hash);
    state.set_torrent_piece_length(PIECE as u32);
    state.set_bitfield(vec![0b1110_0000]);
    state.set_in_flight_pieces(vec![ControlFileInFlightPiece {
        index: 3,
        length: short as u32,
        bitfield: vec![0b1100_0000],
    }]);
    state.update_completed_length(3 * PIECE as u64);
    state.save().await.unwrap();

    let gid = engine.add(1, "bt://1", Some(&swarm.torrent), engine.options());
    // Nothing proves whose the file is (#971): it stays, and its right pieces go into a new one.
    engine.completes_at(gid, &swarm, "file.1.bin").await;
    assert!(std::fs::read(&path).unwrap() == file);
    let fetched = seed.sent.lock().unwrap().clone();
    let fetched = |piece: u32| fetched.iter().filter(|(p, _)| *p == piece).count();
    assert_eq!([0, 1, 2, 3].map(fetched), [0, 0, 4, 4]);
    engine.stop().await;
}

/// A file that another program holds is not damaged: what is saved stays, and the piece counts after the next Resume (#842).
#[cfg(windows)]
#[tokio::test]
async fn a_file_that_cannot_be_read_for_a_moment_loses_no_piece() {
    use std::os::windows::fs::OpenOptionsExt;
    const SHARE_WRITE_AND_DELETE: u32 = 2 | 4;

    let (engine, swarm) = (Engine::start(), swarm(2, PIECE, QUICK, ALL).await);
    let seed = &swarm.seed;
    seed.have.send_replace(vec![0]);
    let gid = engine.add(1, "bt://1", Some(&swarm.torrent), engine.options());
    engine.has(gid, PIECE).await;
    let dir = engine.stop().await;
    let path = dir.path().join(NAME);
    let state = ControlFile::control_path_for(&path);
    let saved = std::fs::read(&state).unwrap();

    seed.have.send_replace(vec![1]);
    let held = std::fs::OpenOptions::new()
        .read(true)
        .share_mode(SHARE_WRITE_AND_DELETE)
        .open(&path)
        .unwrap();
    let engine = Engine::start_in(dir, None);
    let gid = engine.add(2, "bt://1", Some(&swarm.torrent), engine.options());
    let result = engine.ended(gid, 20).await;
    let failed = matches!(result.status, DownloadStatus::Error(_));
    assert!(
        failed && result.message.contains("cannot be read"),
        "{}",
        result.message
    );
    assert!(
        std::fs::read(&state).unwrap() == saved,
        "the saved state is another"
    );
    drop(held);

    let gid = engine.add(3, "bt://1", Some(&swarm.torrent), engine.options());
    engine.completes(gid, &swarm).await;
    let sent = seed.sent.lock().unwrap();
    assert_eq!(sent.iter().filter(|(piece, _)| *piece == 0).count(), 4);
    drop(sent);
    assert_eq!(seed.again.load(Ordering::SeqCst), 0);
    engine.stop().await;
}
