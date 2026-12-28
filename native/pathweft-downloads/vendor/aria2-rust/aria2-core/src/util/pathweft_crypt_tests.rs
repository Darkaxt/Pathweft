//! Made-up keys and contents only; the site is this process.

use super::*;
use crate::engine::command::Command;
use crate::engine::http::download_command::DownloadCommand;
use crate::filesystem::disk_writer::{CachedDiskWriter, SeekableDiskWriter};
use crate::request::request_group::{DownloadOptions, DownloadStatus, GroupId};
use rand::seq::SliceRandom;
use sha2::Digest;
use tokio::io::{AsyncReadExt, AsyncWriteExt};

const KIB: usize = 1024;
const KEY: [u8; 16] = [0x10, 0x11, 0x12, 0x13, 0x14, 0x15, 0x16, 0x17, 0x18, 0x19, 0x1a, 0x1b, 0x1c, 0x1d, 0x1e, 0x1f];
const NONCE: [u8; 8] = [0xa0, 0xa1, 0xa2, 0xa3, 0xa4, 0xa5, 0xa6, 0xa7];
/// The check value of `content(400 KiB + 5)`, from another implementation.
const KNOWN: [u8; 8] = [0x62, 0xe0, 0xcc, 0x68, 0xb3, 0xf9, 0xfd, 0x2e];

fn content(size: usize) -> Vec<u8> {
    (0..size).map(|i| (i * 7 + i / 251) as u8).collect()
}

fn sealed(plain: &[u8]) -> Vec<u8> {
    let mut coded = plain.to_vec();
    Cipher::new(&KEY, NONCE, [0; 8], None).apply(0, &mut coded);
    coded
}

/// The value a file's key has for it, by the ends of the pieces written out.
fn check_of(plain: &[u8]) -> [u8; 8] {
    let cipher = Cipher::new(&KEY, NONCE, [0; 8], None);
    let ends = [128, 384, 768, 1280, 1920, 2688, 3584, 4608].map(|k: usize| k * KIB);
    assert!(plain.len() <= ends[7]);
    let (mut whole, mut from) = ([0u8; 16], 0);
    for end in ends {
        if from < plain.len() {
            whole = cipher.encrypt(xor(whole, &cipher.piece(&plain[from..end.min(plain.len())])));
            from = end;
        }
    }
    std::array::from_fn(|i| if i < 4 { whole[i] ^ whole[i + 4] } else { whole[i + 4] ^ whole[i + 8] })
}

async fn passes(path: &Path, total: u64, check: [u8; 8]) -> bool {
    let mut task = FileCheck::new(Arc::new(Cipher::new(&KEY, NONCE, check, None)), path.into(), total);
    while !task.is_finished() {
        task.validate_chunk().await.unwrap();
    }
    task.passed()
}

#[tokio::test]
async fn ranges_in_any_order_give_the_plain_file() {
    let dir = tempfile::tempdir().unwrap();
    let plain = content(400 * KIB + 5);
    let coded = sealed(&plain);
    assert_eq!(hex::encode(sha2::Sha256::digest(&coded)), "158b987a111d998e79a208fd3897011584d0680616968779c3a7fe8cb8b2709b");
    for (name, cache) in [("direct", None), ("cached", Some(64 * KIB as u64))] {
        let path = dir.path().join(name);
        let cipher = Arc::new(Cipher::new(&KEY, NONCE, KNOWN, None));
        let mut writer = CachedDiskWriter::new_with_mmap_bytes(&path, Some(plain.len() as u64), cache, false).with_cipher(Some(cipher));
        let (mut parts, mut at) = (Vec::new(), 0);
        while at < coded.len() {
            let end = (at + 1 + rand::random::<u16>() as usize % 5000).min(coded.len());
            parts.push(at..end);
            at = end;
        }
        parts.shuffle(&mut rand::rng());
        for (n, part) in parts.into_iter().enumerate() {
            let bytes = &coded[part.clone()];
            if n % 2 == 0 {
                writer.write_at(part.start as u64, bytes).await.unwrap();
            } else {
                writer.write_bytes_at(part.start as u64, bytes::Bytes::copy_from_slice(bytes)).await.unwrap();
            }
        }
        writer.flush().await.unwrap();
        assert!(std::fs::read(&path).unwrap() == plain, "{name}");
        assert!(passes(&path, plain.len() as u64, KNOWN).await);
        // A gap that is cleared holds zeros, and what comes after is decrypted again.
        writer.clear_at(7, 30).await.unwrap();
        writer.write_at(37, &coded[37..60]).await.unwrap();
        writer.close().await.unwrap();
        let file = std::fs::read(&path).unwrap();
        assert!(file[7..37] == [0; 30] && file[..7] == plain[..7] && file[37..] == plain[37..]);
        assert!(!passes(&path, plain.len() as u64, KNOWN).await);
    }
}

#[tokio::test]
async fn files_of_every_size_are_checked() {
    let dir = tempfile::tempdir().unwrap();
    let path = dir.path().join("file");
    for size in [0, 1, 16, 17, 128 * KIB - 1, 128 * KIB, 128 * KIB + 1, 3 * 1024 * KIB + 7] {
        let mut plain = content(size);
        let check = check_of(&plain);
        std::fs::write(&path, &plain).unwrap();
        assert!(passes(&path, size as u64, check).await, "{size}");
        assert!(!passes(&path, size as u64 + 1, check).await, "{size}");
        if let Some(last) = plain.last_mut() {
            *last ^= 1;
            std::fs::write(&path, &plain).unwrap();
            assert!(!passes(&path, size as u64, check).await, "{size}");
        }
    }
}

/// A site that sends the ranges it is asked for, and notes the methods and where they began; one byte is a `probe`.
async fn site(file: Vec<u8>) -> (String, Arc<Mutex<Vec<(String, usize)>>>) {
    site_with(file, true).await
}

async fn site_with(file: Vec<u8>, ranges: bool) -> (String, Arc<Mutex<Vec<(String, usize)>>>) {
    crate::http::client_pool::ensure_rustls_provider();
    let listener = tokio::net::TcpListener::bind("127.0.0.1:0").await.unwrap();
    let address = format!("http://{}/file", listener.local_addr().unwrap());
    let asked = Arc::new(Mutex::new(Vec::new()));
    let (log, file) = (asked.clone(), Arc::new(file));
    tokio::spawn(async move {
        while let Ok((mut stream, _)) = listener.accept().await {
            let (log, file) = (log.clone(), file.clone());
            tokio::spawn(async move {
                let (mut request, mut part) = (Vec::new(), [0u8; 1024]);
                while !request.windows(4).any(|w| w == b"\r\n\r\n") {
                    match stream.read(&mut part).await {
                        Ok(n) if n > 0 => request.extend_from_slice(&part[..n]),
                        _ => return,
                    }
                }
                let request = String::from_utf8_lossy(&request).to_ascii_lowercase();
                let mut method = request.split(' ').next().unwrap_or("").to_string();
                let size = file.len();
                let range = request.split_once("range: bytes=").and_then(|(_, r)| r.lines().next()?.trim().split_once('-'));
                let range = range.map(|(a, b)| (a.parse::<usize>().unwrap(), b.parse::<usize>().map_or(size, |b| (b + 1).min(size))));
                if range == Some((0, 1)) && size > 1 {
                    method = "probe".into();
                }
                log.lock().unwrap().push((method.clone(), range.map_or(0, |r| r.0)));
                let range = range.filter(|(from, to)| ranges && from < to);
                let (status, (from, to)) = match range {
                    Some((from, to)) => (format!("206 Partial Content\r\nContent-Range: bytes {from}-{}/{size}", to - 1), (from, to)),
                    None => ("200 OK".into(), (0, size)),
                };
                let head = format!("HTTP/1.1 {status}\r\nContent-Length: {}\r\n{}Connection: close\r\n\r\n", to - from, if ranges { "Accept-Ranges: bytes\r\n" } else { "" });
                let _ = stream.write_all(head.as_bytes()).await;
                if method != "head" {
                    let _ = stream.write_all(&file[from..to]).await;
                }
            });
        }
    });
    (address, asked)
}

/// Takes its cipher back out of the table however the test ends.
struct Lent(u64);

impl Drop for Lent {
    fn drop(&mut self) {
        forget(self.0);
    }
}

fn lend(gid: u64, check: [u8; 8], size: Option<usize>) -> Lent {
    set(gid, Arc::new(Cipher::new(&KEY, NONCE, check, size.map(|n| n as u64))));
    Lent(gid)
}

fn options(dir: &Path) -> DownloadOptions {
    DownloadOptions {
        dir: Some(dir.to_string_lossy().into_owned()),
        continue_download: true,
        force_sequential: true,
        file_allocation: Some("none".into()),
        pathweft_encrypted: true,
        ..DownloadOptions::default()
    }
}

async fn download(gid: u64, address: &str, options: &DownloadOptions) -> (Result<()>, Arc<RwLock<RequestGroup>>) {
    let group = Arc::new(RwLock::new(RequestGroup::new(GroupId::new(gid), vec![address.into()], options.clone())));
    let mut command = DownloadCommand::new_with_group(group.clone(), address, options, None, Some("file")).unwrap();
    let result = tokio::time::timeout(std::time::Duration::from_secs(20), command.execute()).await.expect("no answer");
    (result, group)
}

#[tokio::test]
async fn one_connection_goes_on_in_the_middle_of_a_block() {
    let dir = tempfile::tempdir().unwrap();
    let plain = content(300 * KIB + 3);
    let (address, asked) = site(sealed(&plain)).await;
    let _lent = lend(0xa117_0001, check_of(&plain), None);
    std::fs::write(dir.path().join("file"), &plain[..21]).unwrap();
    download(0xa117_0001, &address, &options(dir.path())).await.0.unwrap();
    assert!(std::fs::read(dir.path().join("file")).unwrap() == plain);
    assert!(asked.lock().unwrap().contains(&("get".into(), 21)));
}

#[tokio::test]
async fn several_connections_give_the_plain_file() {
    let dir = tempfile::tempdir().unwrap();
    let plain = content(4 * 1024 * KIB + 9);
    let (address, asked) = site(sealed(&plain)).await;
    let _lent = lend(0xa117_0002, check_of(&plain), Some(plain.len()));
    download(0xa117_0002, &address, &several(dir.path())).await.0.unwrap();
    assert!(std::fs::read(dir.path().join("file")).unwrap() == plain);
    // Its size is known, so each request is for a part of the file.
    let asked = asked.lock().unwrap();
    assert!(asked.iter().all(|(method, _)| method == "get") && asked.iter().any(|(_, from)| *from > 0), "{asked:?}");
}

fn several(dir: &Path) -> DownloadOptions {
    DownloadOptions {
        force_sequential: false,
        use_head: true,
        split: Some(4),
        max_connection_per_server: Some(4),
        min_split_size: Some(1024 * KIB as u64),
        ..options(dir)
    }
}

#[tokio::test]
async fn a_server_without_ranges_sends_the_whole_file() {
    let dir = tempfile::tempdir().unwrap();
    let plain = content(4 * 1024 * KIB + 9);
    let (address, _) = site_with(sealed(&plain), false).await;
    let _lent = lend(0xa117_0005, check_of(&plain), Some(plain.len()));
    download(0xa117_0005, &address, &several(dir.path())).await.0.unwrap();
    assert!(std::fs::read(dir.path().join("file")).unwrap() == plain);
}

#[tokio::test]
async fn an_empty_file_is_made_and_an_empty_answer_is_no_file() {
    let dir = tempfile::tempdir().unwrap();
    let (address, _) = site(Vec::new()).await;
    let _lent = lend(0xa117_0006, check_of(&[]), Some(0));
    download(0xa117_0006, &address, &options(dir.path())).await.0.unwrap();
    assert_eq!(std::fs::metadata(dir.path().join("file")).unwrap().len(), 0);

    let dir = tempfile::tempdir().unwrap();
    let plain = content(300 * KIB);
    let _lent = lend(0xa117_0007, check_of(&plain), Some(plain.len()));
    let (result, group) = download(0xa117_0007, &address, &options(dir.path())).await;
    // It may be asked for again; it is not a wrong file.
    assert!(matches!(result, Err(Aria2Error::Recoverable(_))), "{result:?}");
    assert_ne!(group.recover().status(), DownloadStatus::Complete);
}

#[tokio::test]
async fn a_size_that_does_not_fit_the_key_is_refused_before_anything_is_asked() {
    let (address, asked) = site(Vec::new()).await;
    for (check, size) in [([0; 8], 300 * KIB), (check_of(&content(300 * KIB)), 0)] {
        let dir = tempfile::tempdir().unwrap();
        let _lent = lend(0xa117_0008, check, Some(size));
        let (result, group) = download(0xa117_0008, &address, &options(dir.path())).await;
        assert!(result.unwrap_err().to_string().contains("does not fit the key"), "{size}");
        assert_ne!(group.recover().status(), DownloadStatus::Complete);
        assert_eq!(std::fs::read_dir(dir.path()).unwrap().count(), 0);
    }
    assert!(asked.lock().unwrap().is_empty());
}

/// HOST-13: the name comes with the file itself.
#[tokio::test]
async fn a_file_without_a_name_is_asked_for_once() {
    let dir = tempfile::tempdir().unwrap();
    let plain = content(4 * 1024 * KIB + 9);
    let (address, asked) = site(sealed(&plain)).await;
    let _lent = lend(0xa117_0009, check_of(&plain), Some(plain.len()));
    let options = several(dir.path());
    let group = Arc::new(RwLock::new(RequestGroup::new(GroupId::new(0xa117_0009), vec![address.clone()], options.clone())));
    let mut command = DownloadCommand::new_with_group(group, &address, &options, None, None).unwrap();
    tokio::time::timeout(std::time::Duration::from_secs(20), command.execute()).await.expect("no answer").unwrap();
    assert_eq!(asked.lock().unwrap().as_slice(), [("get".to_string(), 0)]);
    let file = std::fs::read_dir(dir.path()).unwrap().next().unwrap().unwrap().path();
    assert!(std::fs::read(file).unwrap() == plain);
}

#[test]
fn the_longest_limit_of_a_marked_download_counts() {
    let answer = |status: u16, left: &str| reqwest::Response::from(http::Response::builder().status(status).header("x-mega-time-left", left).body("").unwrap());
    note_limit(&answer(509, "7000"), false);
    note_limit(&answer(503, "7000"), true);
    note_limit(&answer(509, "soon"), true);
    assert_eq!(limit_left(), 0);
    note_limit(&answer(509, "5000"), true);
    note_limit(&answer(509, "60"), true);
    assert!((4990..=5000).contains(&limit_left()), "{}", limit_left());
}

#[tokio::test]
async fn without_its_key_nothing_is_asked_or_written() {
    let dir = tempfile::tempdir().unwrap();
    let (address, asked) = site(sealed(&content(100))).await;
    let (result, _) = download(0xa117_0003, &address, &options(dir.path())).await;
    assert!(result.unwrap_err().to_string().contains("its key is missing"));
    assert!(asked.lock().unwrap().is_empty());
    assert_eq!(std::fs::read_dir(dir.path()).unwrap().count(), 0);
}

#[tokio::test]
async fn a_file_that_does_not_match_is_not_complete() {
    let dir = tempfile::tempdir().unwrap();
    let plain = content(300 * KIB);
    let (address, asked) = site(sealed(&plain)).await;
    let _lent = lend(0xa117_0004, [1; 8], None);
    let (result, group) = download(0xa117_0004, &address, &options(dir.path())).await;
    assert!(matches!(result, Err(Aria2Error::Checksum(_))));
    assert_ne!(group.recover().status(), DownloadStatus::Complete);
    // Whole already at the next start: it is checked, not taken for finished, and nothing is asked.
    asked.lock().unwrap().clear();
    let _lent = lend(0xa117_0004, [1; 8], Some(plain.len()));
    let known = DownloadOptions { use_head: true, ..options(dir.path()) };
    assert!(matches!(download(0xa117_0004, &address, &known).await.0, Err(Aria2Error::Checksum(_))));
    assert!(asked.lock().unwrap().is_empty(), "{:?}", asked.lock().unwrap());
    let _lent = lend(0xa117_0004, check_of(&plain), Some(plain.len()));
    download(0xa117_0004, &address, &known).await.0.unwrap();
}
