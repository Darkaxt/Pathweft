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

async fn download(dir: &Path, address: &str, session: Option<(u64, u64)>) {
    let options = DownloadOptions { dir: Some(dir.to_string_lossy().into_owned()), continue_download: true, force_sequential: true, use_head: false, ..DownloadOptions::default() };
    let group = RequestGroup::new(GroupId::new(1), vec![address.to_string()], options.clone());
    if let Some((reached, total)) = session {
        group.update_progress(reached);
        group.set_total_length(total);
    }
    let mut command = DownloadCommand::new_with_group(Arc::new(RwLock::new(group)), address, &options, None, Some("file.rar")).unwrap();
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
    download(&s.0, &address, None).await;
    assert_eq!(std::fs::read(s.0.join("file.rar")).unwrap(), FILE);
    assert_eq!(*asked.lock().unwrap(), [Some(8), None]);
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

/// DL-37: the next mirror's file has another size than what is there, or the same.
#[tokio::test]
async fn a_mirror_goes_on_only_with_the_same_file() {
    ready();
    let whole: &'static [u8] = (0..40_000u32).map(|n| (n % 251) as u8).collect::<Vec<_>>().leak();
    for total in [60_000usize, 40_000] {
        let s = Scratch::new(&format!("mirror-{total}"));
        let file = s.0.join("file.rar");
        let mut had = whole[..20_000].to_vec();
        had.resize(total, 0);
        std::fs::write(&file, &had).unwrap();
        let mut c = ControlFile::open_or_create(&ControlFile::control_path_for(&file), total as u64, 1).await.unwrap();
        c.record_completed_prefix(20_000);
        c.save().await.unwrap();
        let (address, asked) = site_of(whole).await;
        download(&s.0, &address, None).await;
        assert!(std::fs::read(&file).unwrap() == whole, "{total}: the file is not the site's");
        let asked = asked.lock().unwrap();
        assert!(asked[0].is_some_and(|n| n > 0), "it did not try to go on");
        assert_eq!(asked[1..], if total == whole.len() { vec![] } else { vec![None] });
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
