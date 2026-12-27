//! DL-40: how far a one-connection download got is kept in its checkpoint, not read from the size of its file.

use std::path::{Path, PathBuf};
use std::sync::{Arc, Mutex, RwLock};

use aria2_core::engine::command::Command;
use aria2_core::engine::http::download_command::DownloadCommand;
use aria2_core::filesystem::control_file::ControlFile;
use aria2_core::filesystem::resume_helper::ResumeHelper;
use aria2_core::request::request_group::{DownloadOptions, GroupId, RequestGroup};
use tokio::io::{AsyncReadExt, AsyncWriteExt};

const FILE: &[u8] = b"abcdefgh";

struct Scratch(PathBuf);

impl Scratch {
    fn new(what: &str) -> Self {
        let dir = std::env::temp_dir().join(format!("pathweft-resume-{what}-{}", std::process::id()));
        std::fs::create_dir_all(&dir).unwrap();
        Self(dir)
    }
}

impl Drop for Scratch {
    fn drop(&mut self) {
        let _ = std::fs::remove_dir_all(&self.0);
    }
}

/// A site that sends FILE from the asked offset on, or 416 when nothing is there. It notes the offsets it was asked for.
async fn site() -> (String, Arc<Mutex<Vec<Option<usize>>>>) {
    site_of(FILE).await
}

async fn site_of(file: &'static [u8]) -> (String, Arc<Mutex<Vec<Option<usize>>>>) {
    site_with(file, true).await
}

/// `head`: whether it answers a question for the headers alone.
pub(crate) async fn site_with(file: &'static [u8], head: bool) -> (String, Arc<Mutex<Vec<Option<usize>>>>) {
    let listener = tokio::net::TcpListener::bind("127.0.0.1:0").await.unwrap();
    let address = format!("http://{}/file.rar", listener.local_addr().unwrap());
    let asked = Arc::new(Mutex::new(Vec::new()));
    let log = asked.clone();
    tokio::spawn(async move {
        while let Ok((mut s, _)) = listener.accept().await {
            let mut request = Vec::new();
            let mut part = [0u8; 1024];
            while !request.windows(4).any(|w| w == b"\r\n\r\n") {
                match s.read(&mut part).await {
                    Ok(n) if n > 0 => request.extend_from_slice(&part[..n]),
                    _ => break,
                }
            }
            let request = String::from_utf8_lossy(&request).to_ascii_lowercase();
            if !head && request.starts_with("head ") {
                let _ = s.write_all(b"HTTP/1.1 405 Method Not Allowed\r\nContent-Length: 0\r\nConnection: close\r\n\r\n").await;
                continue;
            }
            let from = request.split_once("range: bytes=").and_then(|(_, r)| r.split('-').next()).and_then(|n| n.parse::<usize>().ok());
            log.lock().unwrap().push(from);
            let n = file.len();
            let (head, body) = match from {
                None => ("200 OK".to_string(), file),
                Some(f) if f < n => (format!("206 Partial Content\r\nContent-Range: bytes {f}-{}/{n}", n - 1), &file[f..]),
                Some(_) => (format!("416 Range Not Satisfiable\r\nContent-Range: bytes */{n}"), &file[..0]),
            };
            let _ = s.write_all(format!("HTTP/1.1 {head}\r\nContent-Length: {}\r\nConnection: close\r\n\r\n", body.len()).as_bytes()).await;
            let _ = s.write_all(body).await;
        }
    });
    (address, asked)
}

fn options(dir: &Path) -> DownloadOptions {
    DownloadOptions { dir: Some(dir.to_string_lossy().into_owned()), continue_download: true, force_sequential: true, use_head: false, file_allocation: Some("none".into()), ..DownloadOptions::default() }
}

fn command(address: &str, options: &DownloadOptions, session: Option<(u64, u64)>) -> (DownloadCommand, Arc<RwLock<RequestGroup>>) {
    command_named(address, options, session, Some("file.rar"))
}

/// With a `session` it is a download from before, and the file is its own (DL-38).
fn command_named(address: &str, options: &DownloadOptions, session: Option<(u64, u64)>, name: Option<&str>) -> (DownloadCommand, Arc<RwLock<RequestGroup>>) {
    let mut options = options.clone();
    if session.is_some() && options.pathweft_output.is_none() {
        options.pathweft_output = own(options.dir.as_deref().unwrap());
    }
    let options = &options;
    let group = RequestGroup::new(GroupId::new(1), vec![address.to_string()], options.clone());
    if let Some((reached, total)) = session {
        group.update_progress(reached);
        group.set_total_length(total);
    }
    let group = Arc::new(RwLock::new(group));
    let command = DownloadCommand::new_with_group(group.clone(), address, options, None, name).unwrap();
    (command, group)
}

fn own(dir: impl AsRef<Path>) -> Option<String> {
    Some(dir.as_ref().join("file.rar").to_string_lossy().into_owned())
}

async fn download(dir: &Path, address: &str, session: Option<(u64, u64)>) {
    let (mut command, _) = command(address, &options(dir), session);
    tokio::time::timeout(std::time::Duration::from_secs(20), command.execute()).await.expect("no answer").expect("the download fails");
}

fn ready() {
    let _ = rustls::crypto::ring::default_provider().install_default();
}

/// The owner's case: 8 GB reserved, 2.6 GB there, the service stops.
#[tokio::test]
async fn a_file_over_4_gib_goes_on_where_it_stopped() {
    let s = Scratch::new("large");
    let file = s.0.join("file.rar");
    std::fs::write(&file, b"any").unwrap();
    let (total, reached) = (8_023_876_419u64, 2_646_363_474u64);
    let mut c = ControlFile::open_or_create(&ControlFile::control_path_for(&file), total, 1).await.expect("no checkpoint for a large file");
    c.record_completed_prefix(reached);
    c.save().await.unwrap();
    let state = ResumeHelper::new(&file, true).detect(total).await.unwrap();
    assert!(state.should_resume && !state.is_complete);
    assert!(state.start_offset <= reached && reached - state.start_offset < 16 * 1024, "goes on at {}", state.start_offset);

    let mut c = state.control_file.unwrap();
    c.record_completed_prefix(total);
    c.save().await.unwrap();
    assert!(ResumeHelper::new(&file, true).detect(total).await.unwrap().is_complete);
}

#[tokio::test]
async fn reserved_space_the_site_has_nothing_after_starts_over() {
    ready();
    let s = Scratch::new("reserved");
    std::fs::write(s.0.join("file.rar"), [b"ab".as_slice(), &[0; 6]].concat()).unwrap();
    let (address, asked) = site().await;
    // Known metadata skips HEAD; use-head remains enabled for a reusable URL.
    let (mut command, _) = command(&address, &DownloadOptions { use_head: true, ..options(&s.0) }, Some((0, 9)));
    tokio::time::timeout(std::time::Duration::from_secs(20), command.execute()).await.unwrap().unwrap();
    assert_eq!(std::fs::read(s.0.join("file.rar")).unwrap(), FILE);
    assert_eq!(*asked.lock().unwrap(), [Some(8), None]);
}

#[tokio::test]
async fn a_416_on_a_one_use_address_requests_a_fresh_link_without_replaying() {
    ready();
    let s = Scratch::new("spent");
    let file = s.0.join("file.rar");
    std::fs::write(&file, [0; 8]).unwrap();
    let (address, asked) = site().await;
    let (mut command, group) = command(&address, &options(&s.0), Some((8, 0)));
    let result = tokio::time::timeout(std::time::Duration::from_secs(20), command.execute()).await.unwrap();
    assert!(result.unwrap_err().to_string().contains("HTTP error: 416"));
    assert_eq!(*asked.lock().unwrap(), [Some(8)]);
    assert_eq!(std::fs::metadata(&file).unwrap().len(), 0);
    assert_eq!(group.read().unwrap().completed_length(), 0);
}

#[tokio::test]
async fn a_mirror_with_no_checkpoint_starts_with_its_own_prefix() {
    ready();
    let s = Scratch::new("mirror-prefix");
    let file = s.0.join("file.rar");
    std::fs::write(&file, b"xyz").unwrap();
    let (address, asked) = site().await;
    let (mut command, _) = command(&address, &DownloadOptions { always_resume: false, pathweft_output: own(&s.0), ..options(&s.0) }, None);
    tokio::time::timeout(std::time::Duration::from_secs(20), command.execute()).await.unwrap().unwrap();
    assert_eq!(std::fs::read(&file).unwrap(), FILE);
    assert_eq!(*asked.lock().unwrap(), [None]);
}

#[tokio::test]
async fn reserved_space_is_not_a_finished_file() {
    ready();
    let s = Scratch::new("finished");
    std::fs::write(s.0.join("file.rar"), [b"ab".as_slice(), &[0; 6]].concat()).unwrap();
    let (address, asked) = site().await;
    download(&s.0, &address, Some((2, 8))).await;
    assert_eq!(std::fs::read(s.0.join("file.rar")).unwrap(), FILE);
    assert_eq!(asked.lock().unwrap().len(), 1);
}

/// DL-37: the next mirror's file has another size than what is there, or the same. An address that works for one
/// request (HOST-13) is not asked twice: the engine starts from nothing and leaves the new address to the service.
#[tokio::test]
async fn a_mirror_goes_on_only_with_the_same_file() {
    ready();
    let whole: &'static [u8] = (0..40_000u32).map(|n| (n % 251) as u8).collect::<Vec<_>>().leak();
    for (total, one_use) in [(60_000usize, false), (60_000, true), (40_000, true)] {
        let s = Scratch::new(&format!("mirror-{total}-{one_use}"));
        let file = s.0.join("file.rar");
        let mut had = whole[..20_000].to_vec();
        had.resize(total, 0);
        std::fs::write(&file, &had).unwrap();
        let mut c = ControlFile::open_or_create(&ControlFile::control_path_for(&file), total as u64, 1).await.unwrap();
        c.record_completed_prefix(20_000);
        c.save().await.unwrap();
        let (address, asked) = site_of(whole).await;
        // A size known before skips HEAD, so the first request is the download's own.
        let (mut command, group) = command(&address, &DownloadOptions { use_head: !one_use, ..options(&s.0) }, Some((20_000, total as u64)));
        let result = tokio::time::timeout(std::time::Duration::from_secs(20), command.execute()).await.expect("no answer");
        let handed_back = one_use && total != whole.len();
        if handed_back {
            assert!(result.unwrap_err().to_string().contains("HTTP error: 416"));
            assert_eq!(std::fs::metadata(&file).unwrap().len(), 0);
            assert!(!ControlFile::control_path_for(&file).exists(), "the other file's checkpoint is still there");
            assert_eq!(group.read().unwrap().completed_length(), 0);
        } else {
            result.expect("the download fails");
            assert!(std::fs::read(&file).unwrap() == whole, "{total}: the file is not the site's");
        }
        let asked = asked.lock().unwrap();
        assert!(asked[0].is_some_and(|n| n > 0), "it did not try to go on");
        assert_eq!(asked[1..], if total == whole.len() || handed_back { vec![] } else { vec![None] });
    }
}

#[tokio::test]
async fn a_full_size_file_with_zero_session_progress_is_not_finished() {
    ready();
    let s = Scratch::new("zero-session-progress");
    let file = s.0.join("file.rar");
    std::fs::write(&file, [0; 8]).unwrap();
    let (address, asked) = site().await;
    download(&s.0, &address, Some((0, 8))).await;
    assert_eq!(std::fs::read(&file).unwrap(), FILE);
    assert_eq!(*asked.lock().unwrap(), [None]);
}

#[tokio::test]
async fn a_failed_initial_checkpoint_cannot_leave_a_preallocated_output() {
    ready();
    let s = Scratch::new("allocation-checkpoint-failure");
    let file = s.0.join("file.rar");
    // A directory at the sidecar path makes it impossible to reserve the checkpoint.
    std::fs::write(&file, []).unwrap();
    std::fs::create_dir(ControlFile::control_path_for(&file)).unwrap();
    let listener = tokio::net::TcpListener::bind("127.0.0.1:0").await.unwrap();
    let address = format!("http://{}/file.rar", listener.local_addr().unwrap());
    let (mut command, _) = command(&address,
        &DownloadOptions { continue_download: false, allow_overwrite: true, file_allocation: Some("trunc".into()), ..options(&s.0) }, Some((0, 8)));
    let download = tokio::spawn(async move { command.execute().await });
    // The transfer has reached its request (after the allocation decision),
    // but no payload has been offered. Cancel it at this boundary like a stop.
    let received = tokio::time::timeout(std::time::Duration::from_secs(10), listener.accept()).await;
    download.abort();
    let _ = download.await;
    let _connection = received.unwrap().unwrap();
    assert!(std::fs::metadata(&file).map_or(true, |m| m.len() == 0));
}

/// HOST-13: the name came with the only answer the address gives, and a part of that file is there already.
#[tokio::test]
async fn the_answer_that_named_the_file_is_the_download() {
    ready();
    for conditional_get in [false, true] {
        let s = Scratch::new(&format!("named-{conditional_get}"));
        let file = s.0.join("file.rar");
        std::fs::write(&file, b"abc").unwrap();
        let mut c = ControlFile::open_or_create(&ControlFile::control_path_for(&file), FILE.len() as u64, 1).await.unwrap();
        c.record_completed_prefix(3);
        c.save().await.unwrap();
        let (address, asked) = site().await;
        let (mut command, _) = command_named(&address, &DownloadOptions { conditional_get, ..options(&s.0) }, None, None);
        tokio::time::timeout(std::time::Duration::from_secs(20), command.execute()).await.unwrap().unwrap();
        assert_eq!(std::fs::read(&file).unwrap(), FILE);
        assert_eq!(*asked.lock().unwrap(), [None]);
    }
}

#[tokio::test]
async fn a_part_without_a_checkpoint_is_kept() {
    ready();
    let s = Scratch::new("part");
    std::fs::write(s.0.join("file.rar"), b"abc").unwrap();
    let (address, asked) = site().await;
    download(&s.0, &address, Some((3, 8))).await;
    assert_eq!(std::fs::read(s.0.join("file.rar")).unwrap(), FILE);
    assert_eq!(*asked.lock().unwrap(), [Some(3)]);
}

/// HOST-13 (#447): a single-request address that answers 503 with an existing partial leaves the partial and checkpoint untouched and sends no second GET.
#[tokio::test]
async fn single_request_503_keeps_partial_and_sends_one_get() {
    ready();
    let s = Scratch::new("503-partial");
    let file = s.0.join("file.rar");
    let ctrl_path = ControlFile::control_path_for(&file);
    std::fs::write(&file, b"abc").unwrap();
    let mut c = ControlFile::open_or_create(&ctrl_path, FILE.len() as u64, 1).await.unwrap();
    c.record_completed_prefix(3);
    c.save().await.unwrap();
    let ctrl_before = std::fs::read(&ctrl_path).unwrap();

    let listener = tokio::net::TcpListener::bind("127.0.0.1:0").await.unwrap();
    let address = format!("http://{}/file.rar", listener.local_addr().unwrap());
    let hits = Arc::new(std::sync::atomic::AtomicUsize::new(0));
    let log = hits.clone();
    tokio::spawn(async move {
        while let Ok((mut s, _)) = listener.accept().await {
            let mut request = Vec::new();
            let mut part = [0u8; 1024];
            while !request.windows(4).any(|w| w == b"\r\n\r\n") {
                match s.read(&mut part).await {
                    Ok(n) if n > 0 => request.extend_from_slice(&part[..n]),
                    _ => break,
                }
            }
            log.fetch_add(1, std::sync::atomic::Ordering::SeqCst);
            let _ = s
                .write_all(b"HTTP/1.1 503 Service Unavailable\r\nContent-Length: 4\r\nConnection: close\r\n\r\nbusy")
                .await;
        }
    });

    let opts = DownloadOptions {
        max_retries: 1,
        ..options(&s.0)
    };
    let (mut command, _) = command_named(&address, &opts, None, None);
    let err = tokio::time::timeout(std::time::Duration::from_secs(20), command.execute())
        .await
        .unwrap()
        .unwrap_err();
    assert!(err.to_string().contains("503"), "expected 503 error, got: {err}");
    assert_eq!(hits.load(std::sync::atomic::Ordering::SeqCst), 1, "must send only one GET");
    assert_eq!(std::fs::read(&file).unwrap(), b"abc", "partial file must stay untouched");
    assert_eq!(std::fs::read(&ctrl_path).unwrap(), ctrl_before, "checkpoint must stay untouched");
}

/// DL-38 (#598): the name came with the answer, and another file has it: a whole one, or one that was begun.
#[tokio::test]
async fn a_name_from_the_answer_leaves_another_file_alone() {
    ready();
    for (one_use, begun) in [(true, false), (true, true), (false, false), (false, true)] {
        let s = Scratch::new(&format!("another-{one_use}-{begun}"));
        let file = s.0.join("file.rar");
        std::fs::write(&file, b"abc").unwrap();
        if begun {
            let mut c = ControlFile::open_or_create(&ControlFile::control_path_for(&file), 20, 1).await.unwrap();
            c.record_completed_prefix(3);
            c.save().await.unwrap();
        }
        let (address, _) = site().await;
        let (mut command, _) = command_named(&address, &DownloadOptions { use_head: !one_use, ..options(&s.0) }, None, None);
        tokio::time::timeout(std::time::Duration::from_secs(20), command.execute()).await.unwrap().unwrap();
        assert_eq!((std::fs::read(&file).unwrap().as_slice(), std::fs::read(s.0.join("file.1.rar")).unwrap().as_slice()), (b"abc".as_slice(), FILE), "{one_use} {begun}");
        assert_eq!(ControlFile::control_path_for(&file).exists(), begun);
    }
}

/// DL-38 (#598): the size came with the list, and what has the name typed for the file is of another one, or only seems to be this one.
#[tokio::test]
async fn a_typed_name_leaves_another_file_alone() {
    ready();
    // What is there, its checkpoint's total, whether the address is a mirror's.
    for (there, begun, mirror) in [(&b"abc"[..], 0, false), (b"abc", 20, false), (b"abc", 0, true), (b"", 0, false), (b"longer than it", 0, true)] {
        let s = Scratch::new(&format!("typed-{}-{begun}-{mirror}", there.len()));
        let file = s.0.join("file.rar");
        std::fs::write(&file, there).unwrap();
        if begun > 0 {
            let mut c = ControlFile::open_or_create(&ControlFile::control_path_for(&file), begun, 1).await.unwrap();
            c.record_completed_prefix(3);
            c.save().await.unwrap();
        }
        let (address, _) = site().await;
        let (mut command, group) = command(&address, &DownloadOptions { use_head: true, always_resume: !mirror, ..options(&s.0) }, None);
        // As from a list with sizes: nothing has come yet.
        group.read().unwrap().set_total_length(8);
        tokio::time::timeout(std::time::Duration::from_secs(20), command.execute()).await.unwrap().unwrap();
        assert_eq!((std::fs::read(&file).unwrap().as_slice(), std::fs::read(s.0.join("file.1.rar")).unwrap().as_slice()), (there, FILE), "{} {begun} {mirror}", there.len());
        assert_eq!(ControlFile::control_path_for(&file).exists(), begun > 0);
        assert_eq!(group.read().unwrap().options().pathweft_output.as_deref(), Some(&*s.0.join("file.1.rar").to_string_lossy()));
    }
}

/// DL-38 (#606): an answer that says the file is empty, and the name is another file's.
#[tokio::test]
async fn an_empty_file_leaves_another_file_alone() {
    ready();
    for one_use in [true, false] {
        let s = Scratch::new(&format!("empty-{one_use}"));
        let file = s.0.join("file.rar");
        std::fs::write(&file, b"abc").unwrap();
        let (address, _) = site_of(b"").await;
        let (mut command, _) = command_named(&address, &DownloadOptions { use_head: !one_use, ..options(&s.0) }, None, None);
        tokio::time::timeout(std::time::Duration::from_secs(20), command.execute()).await.unwrap().unwrap();
        assert_eq!((std::fs::read(&file).unwrap().as_slice(), std::fs::read(s.0.join("file.1.rar")).unwrap().len()), (&b"abc"[..], 0), "{one_use}");
    }
}

/// DL-38: after a restart only the name that was wanted is known, and that is another file's.
#[tokio::test]
async fn a_numbered_download_goes_on_with_its_own_number() {
    ready();
    let s = Scratch::new("own-number");
    let (file, mine) = (s.0.join("file.rar"), s.0.join("file.1.rar"));
    std::fs::write(&file, b"another").unwrap();
    std::fs::write(&mine, b"abc").unwrap();
    let mut c = ControlFile::open_or_create(&ControlFile::control_path_for(&mine), 8, 1).await.unwrap();
    c.record_completed_prefix(3);
    c.save().await.unwrap();
    let (address, asked) = site().await;
    let (mut command, _) = command(&address, &DownloadOptions { pathweft_output: Some(mine.to_string_lossy().into_owned()), ..options(&s.0) }, Some((3, 8)));
    tokio::time::timeout(std::time::Duration::from_secs(20), command.execute()).await.unwrap().unwrap();
    assert_eq!((std::fs::read(&file).unwrap().as_slice(), std::fs::read(&mine).unwrap().as_slice()), (&b"another"[..], FILE));
    assert_eq!(*asked.lock().unwrap(), [Some(3)]);
    assert!(!s.0.join("file.2.rar").exists());
}

/// DL-38 (#608): the rest comes in chunks, without a length of its own.
#[tokio::test]
async fn a_part_in_chunks_keeps_the_size_of_the_file() {
    ready();
    let s = Scratch::new("chunks");
    let file = s.0.join("file.rar");
    std::fs::write(&file, b"abc").unwrap();
    let mut c = ControlFile::open_or_create(&ControlFile::control_path_for(&file), 8, 1).await.unwrap();
    c.record_completed_prefix(3);
    c.save().await.unwrap();
    let listener = tokio::net::TcpListener::bind("127.0.0.1:0").await.unwrap();
    let address = format!("http://{}/file.rar", listener.local_addr().unwrap());
    let (seen, go_on) = tokio::sync::oneshot::channel::<()>();
    tokio::spawn(async move {
        let (mut stream, _) = listener.accept().await.unwrap();
        let _ = stream.read(&mut [0u8; 4096]).await;
        stream.write_all(b"HTTP/1.1 206 Partial Content\r\nContent-Range: bytes 3-7/8\r\nTransfer-Encoding: chunked\r\nConnection: close\r\n\r\n2\r\nde\r\n").await.unwrap();
        let _ = go_on.await;
        stream.write_all(b"3\r\nfgh\r\n0\r\n\r\n").await.unwrap();
    });
    let (mut command, group) = command(&address, &options(&s.0), Some((3, 8)));
    let running = tokio::spawn(async move { command.execute().await });
    let mut sizes = Vec::new();
    for _ in 0..50 {
        tokio::time::sleep(std::time::Duration::from_millis(10)).await;
        sizes.push(group.read().unwrap().total_length());
    }
    seen.send(()).unwrap();
    tokio::time::timeout(std::time::Duration::from_secs(20), running).await.unwrap().unwrap().unwrap();
    assert!(sizes.iter().all(|size| *size == 8), "{sizes:?}");
    assert_eq!(std::fs::read(&file).unwrap(), FILE);
}
