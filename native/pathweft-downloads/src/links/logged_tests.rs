//! #871: the log names the site of an address and nothing else of it; a path or a query can hold the user's key.

use super::*;
use tokio::io::{AsyncBufReadExt, BufReader};

const KEY: &str = "mArKeR871";

type Trackers = [local_swarm::mock_tracker::MockTrackerServer];

async fn asked(trackers: &Trackers) -> Vec<usize> {
    let mut times = Vec::new();
    for tracker in trackers {
        times.push(tracker.captured_queries().await.len());
    }
    times
}

/// Everything that is logged until these downloads have failed, each tracker was asked once more than before, and the engine has stopped.
async fn heard(said: &Said, s: Service, failing: &[String], trackers: &Trackers, before: &[usize]) -> String {
    for gid in failing {
        until("it fails", async || {
            let row = s.rpc.tell_status(gid).await.ok()?;
            (row["status"] == "error").then_some(())
        })
        .await;
    }
    until("the trackers are asked", async || asked(trackers).await.iter().zip(before).all(|(now, before)| now > before).then_some(())).await;
    until("a tracker's answer is logged", async || said.0.lock().unwrap().contains("Initial BitTorrent tracker announce completed").then_some(())).await;
    s.rpc.save_session().await.unwrap();
    s.end().await;
    std::mem::take(&mut *said.0.lock().unwrap())
}

#[tokio::test]
async fn no_line_of_the_log_holds_the_private_part_of_an_address() {
    let said = Said::default();
    let _heard = tracing::subscriber::set_default(said.clone());
    let (dir, site, (port, _)) = (Scratch::new(), Site::start().await, observer().await);
    let mut engine = engine_options(&dir, port);
    engine.extend([("max-tries", "1"), ("max-concurrent-downloads", "20")].map(|(name, value)| (name.to_string(), value.to_string())));
    let s = Service::start_with(&dir, &site, 4, engine.clone()).await;

    // It hangs up on everybody.
    let hangs_up = tokio::net::TcpListener::bind("127.0.0.1:0").await.unwrap();
    let closed = hangs_up.local_addr().unwrap();
    tokio::spawn(async move { while hangs_up.accept().await.is_ok() {} });
    let nowhere = |name: &str| format!("http://{closed}/{KEY}/{name}?token={KEY}");
    let site_that_sends_on = tokio::net::TcpListener::bind("127.0.0.1:0").await.unwrap();
    let sends_on = format!("http://{}/{KEY}/f.bin?token={KEY}", site_that_sends_on.local_addr().unwrap());
    let answer = format!("HTTP/1.1 302 Found\r\nLocation: {}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n", nowhere("moved.bin"));
    tokio::spawn(async move {
        while let Ok((mut stream, _)) = site_that_sends_on.accept().await {
            let _ = stream.read(&mut [0u8; 4096]).await;
            let _ = stream.write_all(answer.as_bytes()).await;
        }
    });

    // Two torrents whose peer gives nothing, so they stay. The tracker of the second refuses.
    let file = format!("6:lengthi{LENGTH}e4:name{}:{NAME}", NAME.len());
    let (mut own, mut announce, mut torrents) = (Vec::new(), Vec::new(), Vec::new());
    for (described, fails_from) in [("6:source1:a", None), ("6:source1:b", Some(1))] {
        let swarm = swarm_with(&file, described, LENGTH, BLOCK, Duration::from_millis(1), 0).await;
        let tracker = local_swarm::mock_tracker::MockTrackerServer::start_with_dynamic_announce_list(vec![swarm.port], 300, vec![], fails_from).await;
        let url = tracker.announce_url().replace("/announce", &format!("/{KEY}/announce?passkey={KEY}"));
        let bytes = [format!("d8:announce{}:{url}4:info", url.len()).as_bytes(), &swarm.seed.info, b"e"].concat();
        let options = Map::from_iter([("dir".to_string(), json!(s.out.join(described.replace(':', "")).to_string_lossy()))]);
        s.rpc.add_file(false, STANDARD.encode(bytes), &options).await.unwrap();
        own.push(tracker);
        announce.push(url);
        torrents.push(swarm);
    }
    // A magnet with a tracker and with an address of its description, which is not there.
    let wanted = swarm_with(&file, "6:source1:c", LENGTH, BLOCK, Duration::from_millis(1), 0).await;
    let tracker = local_swarm::mock_tracker::MockTrackerServer::start(wanted.port).await;
    let url = tracker.announce_url().replace("/announce", &format!("/{KEY}/announce?passkey={KEY}"));
    let coded = |address: &str| address.replace('?', "%3F").replace('=', "%3D");
    let magnet = format!("{}&xs={}", local_swarm::magnet_of(&wanted.hash, &[coded(&url)]), coded(&nowhere("in.torrent")).replace(':', "%3A").replace('/', "%2F"));
    add(&s, &magnet, "magnet").await;
    own.push(tracker);

    let (plain, moved) = (nowhere("plain.bin"), sends_on);
    let mut failing = Vec::new();
    for (folder, address) in [("plain", &plain), ("moved", &moved)] {
        // With a sign-in it stays in the engine's list; without one the service takes it over to try it later.
        let options = json!({ "dir": s.out.join(folder).to_string_lossy(), "http-user": "somebody" });
        failing.push(s.rpc.call("aria2.addUri", vec![json!([address]), options]).await.unwrap().as_str().unwrap().to_string());
    }
    for (name, inside) in [("a.bin", format!("<url>{}</url>", nowhere("a.bin"))), ("b.bin", format!("<metaurl mediatype=\"torrent\">{}</metaurl>", nowhere("b.torrent")))] {
        let list = format!("<metalink xmlns=\"urn:ietf:params:xml:ns:metalink\"><file name=\"{name}\"><size>9</size>{inside}</file></metalink>");
        let options = Map::from_iter([("dir".to_string(), json!(s.out.join(name).to_string_lossy()))]);
        failing.push(s.rpc.add_file(true, STANDARD.encode(list), &options).await.unwrap());
    }

    let first = heard(&said, s, &failing, &own, &[0; 3]).await;
    let before = asked(&own).await;
    // What is saved holds the whole addresses.
    let session = dir.0.join("session.txt");
    let saved = session_serializer::load_from_bytes(&session, &std::fs::read(&session).unwrap()).unwrap();
    for address in [&plain, &moved, &magnet] {
        assert!(saved.iter().any(|row| row.uris.contains(address)), "{address}: {:?}", saved.iter().map(|row| &row.uris).collect::<Vec<_>>());
    }

    let descriptions = aria2_core::session::bt_metadata_store::torrents_dir_for_session(&session);
    let descriptions: Vec<Vec<u8>> = std::fs::read_dir(descriptions).unwrap().map(|file| std::fs::read(file.unwrap().path()).unwrap()).collect();
    for address in &announce {
        assert!(descriptions.iter().any(|bytes| bytes.windows(address.len()).any(|part| part == address.as_bytes())), "{address}");
    }

    let s = Service::start_with(&dir, &site, 4, engine).await;
    let again = heard(&said, s, &failing[..2], &own, &before).await;
    assert!(again.contains("Restoring download task") && again.contains("127.0.0.1"), "{again}");
    let told: Vec<&str> = first.lines().chain(again.lines()).filter(|line| line.contains(KEY)).collect();
    assert!(told.is_empty(), "the log holds:\n{}", told.join("\n"));
}

/// A tracker that lets everybody in and then refuses, with an address in its words.
async fn refusing_tracker() -> String {
    let socket = UdpSocket::bind("127.0.0.1:0").await.unwrap();
    let url = format!("udp://{}/{KEY}/announce?passkey={KEY}", socket.local_addr().unwrap());
    tokio::spawn(async move {
        let mut asked = [0u8; 1500];
        loop {
            // A client that has gone is told as an error here.
            let Ok((length, from)) = socket.recv_from(&mut asked).await else { continue };
            if length < 16 {
                continue;
            }
            let connects = asked[8..12] == [0; 4];
            let mut answer = if connects { vec![0, 0, 0, 0] } else { vec![0, 0, 0, 3] };
            answer.extend(&asked[12..16]);
            answer.extend(if connects { vec![7; 8] } else { format!("moved to http://127.0.0.1/{KEY}/announce?passkey={KEY}").into_bytes() });
            let _ = socket.send_to(&answer, from).await;
        }
    });
    url
}

/// A file server that repeats the path in its answers. It refuses one file, and ends the others with a code that is not the usual one.
async fn file_server() -> String {
    let listener = tokio::net::TcpListener::bind("127.0.0.1:0").await.unwrap();
    let address = format!("ftp://{}/{KEY}", listener.local_addr().unwrap());
    tokio::spawn(async move {
        while let Ok((stream, _)) = listener.accept().await {
            tokio::spawn(async move {
                let (asks, mut answers) = stream.into_split();
                let mut asks = BufReader::new(asks).lines();
                let mut data = None;
                let _ = answers.write_all(b"220 ready\r\n").await;
                while let Ok(Some(line)) = asks.next_line().await {
                    let (what, name) = line.split_once(' ').unwrap_or((&line, ""));
                    let answer = match what {
                        "USER" => "331 go on".to_string(),
                        "PASS" => "230 in".into(),
                        "PWD" => "257 \"/\"".into(),
                        "CWD" => format!("250 now in {name}"),
                        "SIZE" => "213 4".into(),
                        "REST" => "350 go on".into(),
                        "PASV" => {
                            let listener = tokio::net::TcpListener::bind("127.0.0.1:0").await.unwrap();
                            let port = listener.local_addr().unwrap().port();
                            data = Some(listener);
                            format!("227 here (127,0,0,1,{},{})", port / 256, port % 256)
                        }
                        "RETR" if name.starts_with("refused") => format!("553 {name} of /{KEY} is not for you"),
                        "RETR" => {
                            let _ = answers.write_all(b"150 it comes\r\n").await;
                            let (mut stream, _) = data.take().unwrap().accept().await.unwrap();
                            let _ = stream.write_all(b"data").await;
                            format!("250 {name} of /{KEY} is done")
                        }
                        "QUIT" => "221 bye".into(),
                        _ => "200 fine".into(),
                    };
                    if answers.write_all(format!("{answer}\r\n").as_bytes()).await.is_err() {
                        return;
                    }
                }
            });
        }
    });
    address
}

/// #877, #878: what a tracker or a file server says, and the path of the file there, are not in the log.
#[tokio::test]
async fn no_line_of_the_log_holds_the_words_or_the_paths_of_a_server() {
    let said = Said::default();
    let _heard = tracing::subscriber::set_default(said.clone());
    let (dir, site, (port, _)) = (Scratch::new(), Site::start().await, observer().await);
    let mut engine = engine_options(&dir, port);
    engine.insert("max-tries".into(), "1".into());
    let s = Service::start_with(&dir, &site, 4, engine).await;

    let file = format!("6:lengthi{LENGTH}e4:name{}:{NAME}", NAME.len());
    let swarm = swarm_with(&file, "6:source1:u", LENGTH, BLOCK, Duration::from_millis(1), 0).await;
    let url = refusing_tracker().await;
    let torrent = [format!("d8:announce{}:{url}4:info", url.len()).as_bytes(), &swarm.seed.info, b"e"].concat();
    let options = |folder: &str| Map::from_iter([("dir".to_string(), json!(s.out.join(folder).to_string_lossy()))]);
    s.rpc.add_file(false, STANDARD.encode(torrent), &options("torrent")).await.unwrap();

    let server = file_server().await;
    let (refused, whole) = (format!("{server}/refused-{KEY}.bin"), format!("{server}/{KEY}.bin"));
    let mut files = Vec::new();
    for (address, end) in [(&refused, "error"), (&whole, "complete")] {
        // With a sign-in it stays in the engine's list.
        let mut options = options(end);
        options.insert("ftp-user".into(), json!("somebody"));
        let gid = s.rpc.call("aria2.addUri", vec![json!([address]), options.into()]).await.unwrap();
        files.push((gid.as_str().unwrap().to_string(), end));
    }
    let list = format!("<metalink xmlns=\"urn:ietf:params:xml:ns:metalink\"><file name=\"a.bin\"><size>4</size><url>{refused}</url></file></metalink>");
    files.push((s.rpc.add_file(true, STANDARD.encode(list), &options("list")).await.unwrap(), "error"));

    for (gid, end) in &files {
        let row = until("it ends", async || s.rpc.tell_status(gid).await.ok().filter(|row| row["status"] == "error" || row["status"] == "complete")).await;
        assert_eq!(row["status"], *end, "{row}");
    }
    // The list still tells what the server said.
    let row = s.rpc.tell_status(&files[0].0).await.unwrap();
    assert!(row["errorMessage"].as_str().unwrap().contains(KEY), "{row}");
    until("the tracker refuses", async || said.0.lock().unwrap().contains("Tracker error from").then_some(())).await;
    s.end().await;

    let log = std::mem::take(&mut *said.0.lock().unwrap());
    let told: Vec<&str> = log.lines().filter(|line| line.contains(KEY)).collect();
    assert!(told.is_empty(), "the log holds:\n{}", told.join("\n"));
    assert!(log.contains("Unexpected FTP transfer completion response") && log.contains("code=250"), "{log}");
    assert!(log.matches("FTP protocol error (553)").count() >= 2, "{log}");
}
