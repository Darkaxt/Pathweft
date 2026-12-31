//! What reaches the disk: web seeds of a later request (#933), a file that cannot be written (#935), and a file that gets another
//! place (#937).
use tokio::io::{AsyncReadExt, AsyncWriteExt};

use super::*;

/// Gives the files of the torrent by their names, from the moment it is opened.
async fn web_seed(seed: Arc<Seed>, open: tokio::sync::watch::Receiver<bool>) -> String {
    let listener = tokio::net::TcpListener::bind("127.0.0.1:0").await.unwrap();
    let address = format!("http://{}/", listener.local_addr().unwrap());
    tokio::spawn(async move {
        while let Ok((mut stream, _)) = listener.accept().await {
            let (seed, mut open) = (Arc::clone(&seed), open.clone());
            tokio::spawn(async move {
                let mut request = vec![0u8; 4096];
                let read = stream.read(&mut request).await.unwrap_or(0);
                let request = String::from_utf8_lossy(&request[..read]).to_ascii_lowercase();
                let path = request.split(' ').nth(1).unwrap_or("").to_string();
                let Some(at) = FOUR.iter().position(|(name, _)| path == format!("/set/{name}"))
                else {
                    return;
                };
                if open.wait_for(|open| *open).await.is_err() {
                    return;
                }
                let body = real(&seed, &FOUR, at + 1);
                let range = request.split_once("range: bytes=").and_then(|(_, range)| {
                    let (first, last) = range.lines().next()?.split_once('-')?;
                    let last = last.trim().parse().unwrap_or(body.len() - 1);
                    Some((first.parse::<usize>().ok()?, last.min(body.len() - 1)))
                });
                let (status, body) = match range {
                    Some((first, last)) => (
                        format!(
                            "206 Partial Content\r\nContent-Range: bytes {first}-{last}/{}",
                            body.len()
                        ),
                        &body[first..=last],
                    ),
                    None => ("200 OK".to_string(), body),
                };
                let head = format!(
                    "HTTP/1.1 {status}\r\nContent-Length: {}\r\nConnection: close\r\n\r\n",
                    body.len()
                );
                let _ = stream.write_all(head.as_bytes()).await;
                if !request.starts_with("head") {
                    let _ = stream.write_all(body).await;
                }
            });
        }
    });
    address
}

/// #933: nobody but the web seed of the second request has anything.
#[tokio::test]
async fn the_web_seed_of_a_later_request_gives_the_files() {
    for restart in [false, true] {
        let (mut host, swarm) = (Host::start().await, torrent_of(&FOUR, 0).await);
        let (open, opened) = tokio::sync::watch::channel(false);
        let site = web_seed(Arc::clone(&swarm.seed), opened).await;
        let mut torrent = b"d8:announce0:4:info".to_vec();
        torrent.extend(&swarm.seed.info);
        torrent.push(b'e');
        let first = host.add_torrent(&torrent, host.options("2")).await;
        within("the start", || host.status(&first.gid) == Some(DownloadStatus::Active)).await;
        let magnet = format!("magnet:?xt=urn:btih:{}&ws={site}", swarm.hash);
        let second = host.add_uri(&magnet, host.options("2")).await;
        assert_eq!((second.joined, &second.gid), (true, &first.gid));
        if restart {
            host = Host::start_in(host.stop().await).await;
        }
        open.send_replace(true);
        host.all_done().await;
        assert!(read(&host.file("two")) == real(&swarm.seed, &FOUR, 2), "restart: {restart}");
        host.stop().await;
    }
}

/// The last two share a piece.
const SMALL: [(&str, usize); 3] = [("before", PIECE + 1000), ("bad", 200), ("good", 300)];

/// #935: one of two files in a piece cannot be written. It is told, the other one is whole, and it is tried again (#941).
#[tokio::test]
async fn a_file_that_cannot_be_written_is_not_told_as_finished() {
    let (host, swarm) = (Host::start().await, torrent_of(&SMALL, ALL).await);
    let mut events = DownloadEventHooks::shared().subscribe();
    std::fs::create_dir_all(host.file("bad")).unwrap();
    let first = host.add_torrent(&swarm.torrent, host.options("2,3")).await;
    let gid = &first.gid;
    let mut host = host;
    for restart in [false, true] {
        if restart {
            host = Host::start_in(host.stop().await).await;
        }
        within("the end", || host.live().is_empty()).await;
        let result = host.app.request_man.find_stopped_result(gid).unwrap();
        assert!(matches!(result.status, DownloadStatus::Error(_)), "restart: {restart}");
        let files = host.files_of(gid).await;
        let (bad, good) = (&files["selected"][0], &files["selected"][1]);
        let delivered = (&bad["delivered"], &good["delivered"]);
        assert_eq!(delivered, (&json!(false), &json!(true)), "restart: {restart}, {files}");
        assert!(bad["error"].is_string() && good["error"].is_null(), "{files}");
        assert_eq!(files["settled"], json!(true));
        assert!(read(&host.file("good")) == real(&swarm.seed, &SMALL, 3));
    }
    while let Ok(event) = tokio::time::timeout(Duration::from_millis(100), events.recv()).await {
        let event = event.expect("events were lost");
        let wrong = matches!(&event, DownloadNotification::FileComplete { gid: of, file_index: 1 } if of == gid);
        assert!(!wrong, "told as complete");
    }

    std::fs::remove_dir(host.file("bad")).unwrap();
    let again = host.add_uri(&swarm.magnet, host.options("2,3")).await;
    assert_eq!((again.joined, &again.gid), (true, gid));
    assert_eq!((again.added, again.present), (Some(vec![2]), Some(vec![3])));
    host.all_done().await;
    assert!(read(&host.file("bad")) == real(&swarm.seed, &SMALL, 2));
    let files = host.files_of(gid).await;
    assert_eq!(files["selected"][0]["delivered"], json!(true));
    assert_eq!(host.app.request_man.get_stopped_results(0, 100).len(), 1);
    host.stop().await;
}

/// #937, #971: at the new place is another file of the same length. What is there of the moved one goes along to a name beside it.
#[tokio::test]
async fn a_file_that_moves_onto_another_one_gets_a_name_beside_it() {
    for paused in [false, true] {
        let (host, swarm) = (Host::start().await, torrent_of(&FOUR, 5).await);
        let first = host.add_torrent(&swarm.torrent, host.options("1,3")).await;
        let gid = &first.gid;
        within("five blocks", || sent(&swarm.seed) == 5).await;
        while host.progress(gid).await.0 < PIECE {
            tokio::time::sleep(Duration::from_millis(5)).await;
        }
        if paused {
            host.call(BackendRequest::Pause { gid: gid.clone() }).await;
            within("the pause", || host.status(gid) == Some(DownloadStatus::Paused)).await;
        }
        let place = host.dir.path().join("other.bin");
        std::fs::write(&place, vec![7; FOUR[0].1]).unwrap();
        let places = json!({ "pathweft-file-places": format!("1={}", place.display()) });
        host.change(gid, places).await;
        if paused {
            host.call(BackendRequest::Unpause { gid: gid.clone() }).await;
        }
        swarm.seed.allow.send_replace(ALL);
        host.all_done().await;
        assert!(read(&place) == vec![7; FOUR[0].1], "paused: {paused}");
        let beside = place.with_file_name("other.1.bin");
        assert!(read(&beside) == real(&swarm.seed, &FOUR, 1), "paused: {paused}");
        assert_eq!(swarm.seed.again.load(Ordering::SeqCst), 0, "paused: {paused}");
        assert!(read(&host.file("three")) == real(&swarm.seed, &FOUR, 3), "paused: {paused}");
        assert_eq!(host.files_of(gid).await["selected"][0]["delivered"], json!(true));
        host.stop().await;
    }
}
