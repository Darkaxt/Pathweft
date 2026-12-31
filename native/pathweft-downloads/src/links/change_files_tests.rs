//! A choice of files for a torrent that runs (TORR-03), through the real engine and a peer on this PC.

use super::*;
use aria2_core::engine::download_event_hooks::{DownloadEvent, DownloadNotification};

#[tokio::test]
async fn the_files_that_run_go_on_when_the_choice_changes() {
    let (dir, swarm) = (Scratch::new(), set_of(3, LENGTH, 1).await);
    let s = start(&dir).await;
    let gid = give(&s, &swarm, &[1], "").await.gid;
    until("it has begun", async || s.links.torrent_files(&gid).await.ok()?.iter().any(|f| f.done > 0).then_some(())).await;
    let mut events = Links::engine_events();
    s.links.choose_files(&gid, &[1, 2], false).await.unwrap();
    swarm.seed.allow.send_replace(ALL);
    states(&s, &gid, &[(1, "complete"), (2, "complete")]).await;
    let (mut complete, mut stops) = (Vec::new(), Vec::new());
    while complete.len() < 2 {
        match tokio::time::timeout(Duration::from_secs(20), events.recv()).await.unwrap().unwrap() {
            DownloadNotification::FileComplete { gid: of, file_index } if of == gid => complete.push(file_index + 1),
            DownloadNotification::Lifecycle { event, gid: of } if of == gid && matches!(event, DownloadEvent::Start | DownloadEvent::Pause | DownloadEvent::Stop | DownloadEvent::Error) => stops.push(event),
            _ => {}
        }
    }
    assert!(stops.is_empty(), "it was stopped or started again: {stops:?}");
    assert_eq!(swarm.seed.again.load(SeqCst), 0, "no piece came twice");
    for n in 1..=2 {
        assert!(std::fs::read(s.out.join(format!("Set/n{n}.bin"))).unwrap() == bytes_of(&swarm, n, LENGTH));
    }
    assert!(!s.out.join("Set/n3.bin").exists());
    s.end().await;
}
