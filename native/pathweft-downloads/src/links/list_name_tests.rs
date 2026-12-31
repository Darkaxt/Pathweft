//! #915: a file of a link list keeps the name the list gives it when it fails and goes on under another id.

use super::*;

#[derive(Clone, Copy, PartialEq)]
enum Gives {
    Slowly,
    /// Nothing of the file over FTP, and only its start from the web, where its path is claimed by then.
    Failure,
    All,
}

/// A web server that is the FTP proxy too.
async fn server(body: Vec<u8>) -> (String, watch::Sender<Gives>) {
    let listener = tokio::net::TcpListener::bind("127.0.0.1:0").await.unwrap();
    let address = format!("http://{}", listener.local_addr().unwrap());
    let (gives, now) = watch::channel(Gives::Slowly);
    tokio::spawn(async move {
        while let Ok((mut stream, _)) = listener.accept().await {
            let (body, now) = (body.clone(), now.clone());
            tokio::spawn(async move {
                let mut request = [0u8; 4096];
                let read = stream.read(&mut request).await.unwrap_or(0);
                let asked = String::from_utf8_lossy(&request[..read]).to_ascii_lowercase();
                // What it has already is not asked for again.
                let range = asked.split_once("range: bytes=").and_then(|(_, range)| range.lines().next()?.split_once('-'));
                let last = range.and_then(|(_, last)| last.trim().parse().ok()).unwrap_or(body.len() - 1).min(body.len() - 1);
                let first = range.and_then(|(first, _)| first.parse().ok()).unwrap_or(0).min(last);
                let status = if range.is_some() { format!("206 Partial Content\r\nContent-Range: bytes {first}-{last}/{}", body.len()) } else { "200 OK".into() };
                let body = &body[first..=last];
                let fails = *now.borrow() == Gives::Failure;
                if fails && request.starts_with(b"GET ftp:") {
                    let _ = stream.write_all(b"HTTP/1.1 502 Bad Gateway\r\nContent-Length: 0\r\nConnection: close\r\n\r\n").await;
                    return;
                }
                let _ = stream.write_all(format!("HTTP/1.1 {status}\r\nContent-Length: {}\r\nConnection: close\r\n\r\n", body.len()).as_bytes()).await;
                if request.starts_with(b"HEAD") {
                    return;
                }
                if fails {
                    let _ = stream.write_all(&body[..body.len().min(1000)]).await;
                    return;
                }
                let mut given = 0;
                while *now.borrow() == Gives::Slowly && given < body.len() && stream.write_all(&body[given..=given]).await.is_ok() {
                    given += 1;
                    tokio::time::sleep(Duration::from_millis(20)).await;
                }
                if *now.borrow() == Gives::All {
                    let _ = stream.write_all(&body[given..]).await;
                }
            });
        }
    });
    (address, gives)
}

/// What failed, that over FTP first, once both have failed under other ids than these. The service makes a job of its own of the
/// web file after a while.
async fn both_failed(s: &Service, before: &[String], when: &str) -> Vec<String> {
    let mut seen = Value::Null;
    for _ in 0..500 {
        let jobs: Vec<String> = s.links.store().jobs.iter().filter(|job| job.after > now()).map(|job| job.id.clone()).collect();
        let rows = s.rpc.call("aria2.tellStopped", vec![json!(0), json!(99)]).await.unwrap_or_default();
        let failed = rows.as_array().into_iter().flatten().filter(|row| row["status"] == "error");
        let mut failed: Vec<(bool, String)> = failed
            .map(|row| (!row["files"][0]["uris"].to_string().contains("ftp://"), row["gid"].as_str().unwrap().to_string()))
            .chain(jobs.into_iter().map(|id| (true, id)))
            .filter(|(_, id)| !before.contains(id))
            .collect();
        failed.sort();
        if failed.len() == 2 && !failed[0].0 && failed[1].0 {
            return failed.into_iter().map(|(_, id)| id).collect();
        }
        seen = rows;
        tokio::time::sleep(Duration::from_millis(50)).await;
    }
    panic!("{when}: both never failed; before {before:?}, seen {seen:#}");
}

/// Two files of a list, over FTP and from the web, whose addresses have another name. They are interrupted, fail after a
/// restart, are resumed, fail again, and are resumed after one more restart. Gives the names in the folder at the end.
async fn names_after_two_failures(ftp_out: Option<&str>) -> Vec<String> {
    let body = content(90 * KIB);
    let (address, gives) = server(body.clone()).await;
    let (dir, site, (port, _)) = (Scratch::new(), Site::start().await, observer().await);
    let mut engine = engine_options(&dir, port);
    engine.extend([("max-tries", "1"), ("connect-timeout", "2")].map(|(name, value)| (name.to_string(), value.to_string())));
    // Resume keeps no proxy of a single download.
    let start = async || {
        let s = Service::start_with(&dir, &site, 4, engine.clone()).await;
        s.rpc.call("aria2.changeGlobalOption", vec![json!({ "ftp-proxy": address })]).await.unwrap();
        s
    };

    let s = start().await;
    let file = |name: &str, url: String| format!("<file name=\"{name}\"><size>{}</size><url>{url}</url></file>", body.len());
    let list = format!(
        "<metalink xmlns=\"urn:ietf:params:xml:ns:metalink\">{}{}</metalink>",
        file("ftp.bin", "ftp://192.0.2.1/by-address-1.bin".into()),
        file("web.bin", format!("{address}/by-address-2.bin")),
    );
    let folder = s.out.join("list");
    let names = || {
        let mut names = Vec::new();
        if folder.exists() {
            names = std::fs::read_dir(&folder).unwrap().map(|file| file.unwrap().file_name().into_string().unwrap()).collect();
            names.sort();
        }
        names
    };
    let options = json!({ "dir": folder.to_string_lossy(), "ftp-proxy": address });
    s.rpc.add_file(true, STANDARD.encode(&list), options.as_object().unwrap()).await.unwrap();
    until("both are fetched into a part", async || (names().iter().filter(|name| name.ends_with(".part")).count() == 2).then_some(())).await;
    s.end().await;

    gives.send_replace(Gives::Failure);
    let s = start().await;
    let first = both_failed(&s, &[], "after the first restart").await;
    // One that the service makes a job of in the same moment is no longer there as it was.
    until("both are resumed", async || s.links.resume_all().await.unwrap().0.is_empty().then_some(())).await;
    both_failed(&s, &first, "resumed").await;
    s.end().await;

    let s = start().await;
    let failed = both_failed(&s, &[], "after the second restart").await;
    gives.send_replace(Gives::All);
    if let Some(out) = ftp_out {
        let options = json!({ "dir": folder.to_string_lossy(), "out": out, "pathweft-reuse-metadata": failed[0] });
        s.rpc.call("aria2.addUri", vec![json!(["ftp://192.0.2.1/by-address-1.bin"]), options]).await.unwrap();
    } else {
        s.links.resume(&failed[0]).await.unwrap();
    }
    until("the web file is resumed", async || s.links.resume(&failed[1]).await.ok()).await;
    // What is not whole is named with its size, so that a failure shows what is there.
    let mut written = Vec::new();
    for _ in 0..300 {
        let size = |name: &str| std::fs::read(folder.join(name)).map_or(0, |bytes| if bytes == body { body.len() } else { bytes.len().min(body.len() - 1) });
        written = names().into_iter().map(|name| if size(&name) == body.len() { name } else { format!("{name}: {} bytes", size(&name)) }).collect();
        if written.len() == 2 && written.iter().all(|name| !name.ends_with(" bytes")) {
            break;
        }
        tokio::time::sleep(Duration::from_millis(50)).await;
    }
    s.end().await;
    written
}

#[tokio::test]
async fn a_list_file_that_failed_twice_is_written_under_the_name_of_the_list() {
    assert_eq!(names_after_two_failures(None).await, ["ftp.bin", "web.bin"]);
}

#[tokio::test]
async fn a_name_given_for_the_next_try_goes_before_that_of_the_list() {
    assert_eq!(names_after_two_failures(Some("mine.bin")).await, ["mine.bin", "web.bin"]);
}

/// #885: the service tries an interrupted file of a list again by itself, and is started again while that waits.
#[tokio::test]
async fn the_parts_of_a_list_file_go_when_the_service_has_tried_it_again_by_itself() {
    let body = content(90 * KIB);
    let (address, gives) = server(body.clone()).await;
    let (dir, site, (port, _)) = (Scratch::new(), Site::start().await, observer().await);
    let mut engine = engine_options(&dir, port);
    engine.extend([("max-tries", "1"), ("connect-timeout", "2")].map(|(name, value)| (name.to_string(), value.to_string())));
    let s = Service::start_with(&dir, &site, 4, engine.clone()).await;
    let list = format!(
        "<metalink xmlns=\"urn:ietf:params:xml:ns:metalink\"><file name=\"web.bin\"><size>{}</size><url>{address}/by-address.bin</url></file></metalink>",
        body.len()
    );
    let folder = s.out.join("list");
    let options = json!({ "dir": folder.to_string_lossy() });
    s.rpc.add_file(true, STANDARD.encode(&list), options.as_object().unwrap()).await.unwrap();
    let names = || {
        let files = std::fs::read_dir(&folder).into_iter().flatten();
        let mut names: Vec<String> = files.map(|file| file.unwrap().file_name().into_string().unwrap()).collect();
        names.sort();
        names
    };
    let part = until("it is fetched into a part", async || names().into_iter().find(|name| name.ends_with(".part"))).await;
    s.end().await;
    let other = part.replace(".metalink-", ".metalink-0");
    std::fs::write(folder.join(&other), b"someone else's").unwrap();

    gives.send_replace(Gives::Failure);
    // The second time it is the row of a job that fails.
    let mut before = String::new();
    for time in 1..=2 {
        let s = Service::start_with(&dir, &site, 4, engine.clone()).await;
        if time == 2 {
            s.links.edit(&before, |job| job.after = 0);
            s.links.wake_all();
        }
        before = until("the service waits with a job of its own", async || {
            let jobs = s.links.store().jobs.iter().filter(|job| job.after > now() && job.id != before).map(|job| job.id.clone()).collect::<Vec<_>>();
            let dropped = s.links.store().replaced.is_empty();
            jobs.into_iter().next().filter(|_| dropped)
        })
        .await;
        s.end().await;
        assert!(names().contains(&part), "time {time}: {:?}", names());
    }

    gives.send_replace(Gives::All);
    let s = Service::start_with(&dir, &site, 4, engine).await;
    s.links.edit(&before, |job| job.after = 0);
    s.links.wake_all();
    until("only the file and that of someone else are left", async || {
        let mut left = vec![other.clone(), "web.bin".to_string()];
        left.sort();
        (names() == left).then_some(())
    })
    .await;
    assert!(std::fs::read(folder.join("web.bin")).unwrap() == body);
    assert_eq!(std::fs::read(folder.join(&other)).unwrap(), b"someone else's");
    s.end().await;
}
