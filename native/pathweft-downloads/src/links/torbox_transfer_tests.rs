use super::*;
use crate::links::Job;
use crate::resolver::web::{Req, Resp};
use crate::torbox::{Section, TorBox};
use std::sync::atomic::AtomicUsize;
use tokio::sync::Notify;

struct FileLink(String);

#[async_trait::async_trait]
impl Web for FileLink {
    async fn send(&self, req: Req) -> Result<Resp, String> {
        assert_eq!(req.method, "GET");
        assert!(req.url.starts_with("https://api.torbox.app/v1/api/webdl/requestdl?"));
        assert!(req.url.contains("&web_id=21&file_id=7&"));
        Ok(Resp { status: 200, body: json!({"success": true, "data": self.0}).to_string().into_bytes(), ..Default::default() })
    }
    fn cookie(&self, _: &str, _: &str) -> Option<String> { None }
    fn set_cookie(&self, _: &str, _: &str, _: &str) {}
    fn cookie_header(&self, _: &str) -> Option<String> { None }
    fn user_agent(&self, _: &str) -> String { String::new() }
}

#[tokio::test]
async fn a_partial_torbox_transfer_recovers_while_by_speed_admits_only_the_eligible_sibling() {
    let (dir, site) = (Scratch::new(), Site::start().await);
    let listener = tokio::net::TcpListener::bind("127.0.0.1:0").await.unwrap();
    let base = format!("http://{}", listener.local_addr().unwrap());
    let first = Arc::new(AtomicUsize::new(0));
    let requests = first.clone();
    let body_requests = Arc::new(Mutex::new(Vec::new()));
    let ranges = body_requests.clone();
    let cut = Arc::new(Notify::new());
    let server_cut = cut.clone();
    let file: Arc<Vec<u8>> = Arc::new((0..PART * 2).map(|i| (i % 251) as u8).collect());
    let bytes = file.clone();
    let http = tokio::spawn(async move {
        while let Ok((mut stream, _)) = listener.accept().await {
            let (bytes, requests, ranges, cut) = (bytes.clone(), requests.clone(), ranges.clone(), server_cut.clone());
            tokio::spawn(async move {
                let mut head = Vec::new();
                let mut chunk = [0; 1024];
                while !head.ends_with(b"\r\n\r\n") {
                    let n = stream.read(&mut chunk).await.unwrap();
                    if n == 0 { return; }
                    head.extend_from_slice(&chunk[..n]);
                }
                let head = String::from_utf8_lossy(&head).to_ascii_lowercase();
                let target = head.split_whitespace().nth(1).unwrap();
                assert_ne!(target, "/held.bin", "a held row must not transfer");
                let torbox_file = target == "/original.bin";
                let body = if torbox_file { bytes.as_slice() } else { b"sibling" };
                let range = head.split_once("\r\nrange: bytes=").and_then(|(_, s)| s.lines().next()?.trim().split_once('-'));
                let (start, end) = range.map_or((0, body.len()), |(from, to)| (from.parse().unwrap(), to.parse::<usize>().map_or(body.len(), |last| (last + 1).min(body.len()))));
                let status = if range.is_some() { format!("206 Partial Content\r\nContent-Range: bytes {start}-{}/{}", end - 1, body.len()) } else { "200 OK".into() };
                let response = format!("HTTP/1.1 {status}\r\nContent-Length: {}\r\nAccept-Ranges: bytes\r\nConnection: close\r\n\r\n", end - start);
                if stream.write_all(response.as_bytes()).await.is_err() || head.starts_with("head ") { return; }
                if torbox_file && end - start > 1 { ranges.lock().unwrap().push(start); }
                if torbox_file && end - start > PART && requests.fetch_add(1, SeqCst) == 0 {
                    stream.write_all(&body[start..start + PART]).await.unwrap();
                    cut.notified().await;
                    return; // abruptly end the partial response; the engine must retry by itself
                }
                let _ = stream.write_all(&body[start..end]).await;
            });
        }
    });
    let s = Service::start_with_speed(&dir, &site, 1, [("max-tries".into(), "4".into()), ("timeout".into(), "45".into())].into(), 1).await;
    s.links.set_test_torbox_account(TorBox::new(Arc::new(FileLink(format!("{base}/original.bin"))), "fixture".into()), "both");
    let job = |id: &str, name: &str, source: Source, held| -> Job {
        serde_json::from_value(json!({"id": id, "work": Work::File { source }, "name":name, "dir":s.out, "paused":held})).unwrap()
    };
    s.links.store().jobs.push(job("job-original", "original.bin", Source::TorBox { section: Section::Webdl, id: 21, file: 7 }, false));
    s.links.admit_tick().await;
    let first_partial = Mutex::new(None);
    let gid = until("the unfinished TorBox payload has stopped flowing", async || {
        let row = s.rpc.tell_active().await.ok()?.into_iter().next()?;
        let done: usize = row["completedLength"].as_str()?.parse().ok()?;
        if done == 0 || done >= file.len() { return None; }
        let elapsed = first_partial.lock().unwrap().get_or_insert_with(std::time::Instant::now).elapsed();
        (elapsed >= Duration::from_secs(10) && row["downloadSpeed"] == "0").then(|| row["gid"].as_str().unwrap().to_string())
    }).await;
    let direct = |name| Source::Direct { url: format!("{base}/{name}"), referer: None, cookie: None };
    s.links.store().jobs.extend([job("job-held", "held.bin", direct("held.bin"), true), job("job-sibling", "sibling.bin", direct("sibling.bin"), false)]);
    // Establish the active set using the real admission loop, then advance only its
    // admission clock; the stalled payload stays on the socket until we cut it.
    s.links.admit_tick().await;
    assert!(s.links.store().jobs.iter().any(|j| j.id == "job-sibling"));
    s.links.places.lock().unwrap().set_test_admission_age(Duration::from_secs(60));
    s.links.admit_tick().await;
    s.ended("complete", 1).await;
    assert_eq!(std::fs::read(s.out.join("sibling.bin")).unwrap(), b"sibling");
    assert!(s.rpc.tell_active().await.unwrap().iter().any(|row| row["gid"] == gid));
    cut.notify_one();
    s.ended("complete", 2).await;
    assert_eq!(std::fs::read(s.out.join("original.bin")).unwrap(), *file);
    {
        let ranges = body_requests.lock().unwrap();
        assert!(ranges.len() >= 2 && ranges[0] == 0 && ranges[1] <= PART, "unexpected recovery ranges: {ranges:?}");
    }
    assert!(s.links.store().jobs.iter().any(|j| j.id == "job-held" && j.paused));
    assert!(!s.out.join("held.bin").exists());
    s.end().await;
    http.abort();
}
