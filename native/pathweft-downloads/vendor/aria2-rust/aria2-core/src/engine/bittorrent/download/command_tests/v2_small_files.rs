//! Issue #763 regression tests: version 2 and hybrid torrents with piece
//! length 1 MiB and files of 1 byte, 20 KiB, 600 KiB, 1 MiB, and 2.5 MiB
//! downloaded end-to-end from a real local BitTorrent peer.

use std::collections::BTreeMap;
use std::net::SocketAddr;
use std::sync::Arc;

use aria2_protocol::bittorrent::bencode::codec::BencodeValue;
use aria2_protocol::bittorrent::torrent::merkle::{file_root, piece_root};
use aria2_protocol::bittorrent::torrent::parser::TorrentMeta;
use sha1::{Digest, Sha1};
use tokio::io::{AsyncReadExt, AsyncWriteExt};
use tokio::net::TcpListener;

use crate::engine::bittorrent::download::command::BtDownloadCommand;
use crate::engine::command::Command;
use crate::request::request_group::{DownloadOptions, GroupId};

const PIECE_LEN: usize = 1024 * 1024; // 1 MiB
// Sorted lexicographically so `v1_files` and `wire_pieces` match the sorted
// BEP 52 `file tree` dictionary order.
const FILE_SPECS: [(&str, usize); 5] = [
    ("one_byte.bin", 1),
    ("one_mib.bin", PIECE_LEN),
    ("six_hundred_kib.bin", 600 * 1024),
    ("twenty_kib.bin", 20 * 1024),
    ("two_and_half_mib.bin", 2 * PIECE_LEN + 512 * 1024),
];

fn make_file_bytes(seed: u8, len: usize) -> Vec<u8> {
    (0..len)
        .map(|i| seed.wrapping_add((i.wrapping_mul(31) >> 4) as u8))
        .collect()
}

fn build_torrent(tracker_url: &str, hybrid: bool) -> Built {
    let file_contents: Vec<Vec<u8>> = FILE_SPECS
        .iter()
        .enumerate()
        .map(|(idx, &(_, len))| make_file_bytes((idx as u8 + 1) * 17, len))
        .collect();

    let mut file_tree = BTreeMap::new();
    let mut piece_layers = BTreeMap::new();
    let mut v1_files = Vec::new();
    let mut wire_pieces: Vec<Vec<u8>> = Vec::new();
    let mut v1_sha1_bytes = Vec::new();

    for ((name, len), data) in FILE_SPECS.iter().zip(file_contents.iter()) {
        let mut attr = BTreeMap::new();
        attr.insert(b"length".to_vec(), BencodeValue::Int(*len as i64));

        if *len <= PIECE_LEN {
            let root = file_root(data);
            attr.insert(b"pieces root".to_vec(), BencodeValue::Bytes(root.to_vec()));
            let mut piece_buf = data.clone();
            if hybrid {
                let pad = PIECE_LEN - *len;
                piece_buf.resize(PIECE_LEN, 0);
                v1_sha1_bytes.extend_from_slice(&Sha1::digest(&piece_buf));
                v1_files.push(bencode_v1_file(vec![(*name).to_string()], *len));
                if pad > 0 {
                    v1_files.push(bencode_v1_file(
                        vec![".pad".to_string(), pad.to_string()],
                        pad,
                    ));
                }
            }
            wire_pieces.push(piece_buf);
        } else {
            let mut layer_bytes = Vec::new();
            for chunk in data.chunks(PIECE_LEN) {
                let pr = piece_root(chunk, PIECE_LEN).unwrap();
                layer_bytes.extend_from_slice(&pr);
                // The last file of the torrent: no padding after it.
                if hybrid {
                    v1_sha1_bytes.extend_from_slice(&Sha1::digest(chunk));
                }
                wire_pieces.push(chunk.to_vec());
            }
            // Three pieces: #829.
            let root = file_root(data);
            attr.insert(b"pieces root".to_vec(), BencodeValue::Bytes(root.to_vec()));
            piece_layers.insert(root.to_vec(), BencodeValue::Bytes(layer_bytes));
            if hybrid {
                v1_files.push(bencode_v1_file(vec![(*name).to_string()], *len));
            }
        }

        let mut leaf = BTreeMap::new();
        leaf.insert(Vec::new(), BencodeValue::Dict(attr));
        file_tree.insert(name.as_bytes().to_vec(), BencodeValue::Dict(leaf));
    }

    let mut info = BTreeMap::new();
    info.insert(b"file tree".to_vec(), BencodeValue::Dict(file_tree));
    info.insert(b"meta version".to_vec(), BencodeValue::Int(2));
    info.insert(
        b"name".to_vec(),
        BencodeValue::Bytes(if hybrid {
            b"hyb763".to_vec()
        } else {
            b"v2763".to_vec()
        }),
    );
    info.insert(
        b"piece length".to_vec(),
        BencodeValue::Int(PIECE_LEN as i64),
    );
    if hybrid {
        info.insert(b"files".to_vec(), BencodeValue::List(v1_files));
        info.insert(b"pieces".to_vec(), BencodeValue::Bytes(v1_sha1_bytes));
    }

    let mut root = BTreeMap::new();
    root.insert(
        b"announce".to_vec(),
        BencodeValue::Bytes(tracker_url.as_bytes().to_vec()),
    );
    root.insert(b"info".to_vec(), BencodeValue::Dict(info));
    root.insert(b"piece layers".to_vec(), BencodeValue::Dict(piece_layers));

    (
        BencodeValue::Dict(root).encode(),
        file_contents,
        wire_pieces,
    )
}

fn bencode_v1_file(path: Vec<String>, len: usize) -> BencodeValue {
    let mut d = BTreeMap::new();
    d.insert(b"length".to_vec(), BencodeValue::Int(len as i64));
    d.insert(
        b"path".to_vec(),
        BencodeValue::List(
            path.into_iter()
                .map(|c| BencodeValue::Bytes(c.into_bytes()))
                .collect(),
        ),
    );
    BencodeValue::Dict(d)
}

/// The pieces the peer was asked for.
type Asked = Arc<std::sync::Mutex<std::collections::BTreeSet<usize>>>;

async fn spawn_seed_peer(
    info_hash: [u8; 20],
    pieces: Arc<Vec<Vec<u8>>>,
    asked: Asked,
) -> (SocketAddr, tokio::task::JoinHandle<()>) {
    let listener = TcpListener::bind("127.0.0.1:0").await.unwrap();
    let addr = listener.local_addr().unwrap();
    let handle = tokio::spawn(async move {
        // The engine asks for an encrypted connection first; this peer only knows the plain one that follows.
        let (mut stream, _) = loop {
            let Ok((mut stream, peer)) = listener.accept().await else {
                return;
            };
            let mut hs = [0u8; 68];
            if stream.read_exact(&mut hs).await.is_ok()
                && hs.starts_with(b"\x13BitTorrent protocol")
            {
                break (stream, peer);
            }
        };
        let mut reply = [0u8; 68];
        reply[0] = 19;
        reply[1..20].copy_from_slice(b"BitTorrent protocol");
        reply[28..48].copy_from_slice(&info_hash);
        reply[48..68].copy_from_slice(b"-PW0001-000000000001");
        if stream.write_all(&reply).await.is_err() {
            return;
        }

        // Send Bitfield (all pieces set) + Unchoke.
        let num_pieces = pieces.len();
        let mut bf = vec![0u8; num_pieces.div_ceil(8)];
        for i in 0..num_pieces {
            bf[i / 8] |= 1 << (7 - (i % 8));
        }
        let bf_len = (1 + bf.len()) as u32;
        let _ = stream.write_all(&bf_len.to_be_bytes()).await;
        let _ = stream.write_all(&[5u8]).await;
        let _ = stream.write_all(&bf).await;
        let _ = stream.write_all(&1u32.to_be_bytes()).await;
        let _ = stream.write_all(&[1u8]).await; // Unchoke

        loop {
            let mut len_buf = [0u8; 4];
            if stream.read_exact(&mut len_buf).await.is_err() {
                break;
            }
            let msg_len = u32::from_be_bytes(len_buf) as usize;
            if msg_len == 0 {
                continue;
            }
            let mut payload = vec![0u8; msg_len];
            if stream.read_exact(&mut payload).await.is_err() {
                break;
            }
            if payload[0] == 6 && payload.len() == 13 {
                let index = u32::from_be_bytes(payload[1..5].try_into().unwrap()) as usize;
                let begin = u32::from_be_bytes(payload[5..9].try_into().unwrap()) as usize;
                let length = u32::from_be_bytes(payload[9..13].try_into().unwrap()) as usize;
                asked.lock().unwrap().insert(index);
                if let Some(piece) = pieces.get(index)
                    && let Some(slice) = piece.get(begin..begin + length)
                {
                    let out_len = (9 + slice.len()) as u32;
                    let mut header = Vec::with_capacity(13);
                    header.extend_from_slice(&out_len.to_be_bytes());
                    header.push(7u8); // Piece
                    header.extend_from_slice(&(index as u32).to_be_bytes());
                    header.extend_from_slice(&(begin as u32).to_be_bytes());
                    if stream.write_all(&header).await.is_err()
                        || stream.write_all(slice).await.is_err()
                    {
                        break;
                    }
                }
            }
        }
    });
    (addr, handle)
}

async fn spawn_compact_tracker(peer_addr: SocketAddr) -> (String, tokio::task::JoinHandle<()>) {
    let listener = TcpListener::bind("127.0.0.1:0").await.unwrap();
    let tracker_addr = listener.local_addr().unwrap();
    let url = format!("http://{tracker_addr}/announce");
    let handle = tokio::spawn(async move {
        let mut compact = Vec::with_capacity(6);
        if let SocketAddr::V4(v4) = peer_addr {
            compact.extend_from_slice(&v4.ip().octets());
            compact.extend_from_slice(&v4.port().to_be_bytes());
        }
        let mut body_dict = BTreeMap::new();
        body_dict.insert(b"interval".to_vec(), BencodeValue::Int(60));
        body_dict.insert(b"peers".to_vec(), BencodeValue::Bytes(compact));
        let body = BencodeValue::Dict(body_dict).encode();

        while let Ok((mut stream, _)) = listener.accept().await {
            let mut req = [0u8; 1024];
            let _ = stream.read(&mut req).await;
            let resp = format!(
                "HTTP/1.1 200 OK\r\nContent-Length: {}\r\nConnection: close\r\n\r\n",
                body.len()
            );
            let _ = stream.write_all(resp.as_bytes()).await;
            let _ = stream.write_all(&body).await;
        }
    });
    (url, handle)
}

type Built = (Vec<u8>, Vec<Vec<u8>>, Vec<Vec<u8>>);

/// Downloads what `build` describes from a local peer into a folder that `prepare` got ready. Gives
/// the folder, what belongs into the files and the pieces the peer was asked for.
async fn fetch(
    gid: u64,
    build: impl Fn(&str) -> Built,
    set: impl FnOnce(&mut DownloadOptions),
    prepare: impl FnOnce(&std::path::Path, &[Vec<u8>]),
) -> (tempfile::TempDir, Vec<Vec<u8>>, Vec<usize>) {
    let tmp = tempfile::tempdir().unwrap();
    let dl_dir = tmp.path().to_path_buf();

    // Build once with placeholder tracker to learn the network_info_hash,
    // then rebuild with the real local tracker URL (announce is outside `info`).
    let (tmp_bytes, file_contents, wire_pieces) = build("http://127.0.0.1:1/announce");
    let meta = TorrentMeta::parse(&tmp_bytes).unwrap();
    let network_hash = meta.network_info_hash();

    let asked = Asked::default();
    let (peer_addr, peer_task) =
        spawn_seed_peer(network_hash, Arc::new(wire_pieces), Arc::clone(&asked)).await;
    let (tracker_url, tracker_task) = spawn_compact_tracker(peer_addr).await;
    let (torrent_bytes, _, _) = build(&tracker_url);

    let mut options = DownloadOptions::default();
    options.dir = Some(dl_dir.to_string_lossy().into_owned());
    options.seed_time = Some(0.0);
    options.enable_dht = false;
    options.enable_dht6 = false;
    options.bt_enable_lpd = false;
    options.enable_peer_exchange = false;
    options.enable_public_trackers = false;
    options.file_allocation = Some("none".to_string());
    set(&mut options);
    prepare(&dl_dir, &file_contents);

    let mut cmd = BtDownloadCommand::new(
        GroupId::new(gid),
        &torrent_bytes,
        &options,
        Some(&dl_dir.to_string_lossy()),
    )
    .unwrap();

    tokio::time::timeout(std::time::Duration::from_secs(30), cmd.execute())
        .await
        .expect("the download timed out")
        .expect("the download failed");

    peer_task.abort();
    tracker_task.abort();
    let asked = asked.lock().unwrap().iter().copied().collect();
    (tmp, file_contents, asked)
}

fn root_name(hybrid: bool) -> &'static str {
    if hybrid { "hyb763" } else { "v2763" }
}

/// Damages the middle one of the three pieces of the last file, the last ones of seven.
fn damage(folder: &std::path::Path) {
    let damaged = folder.join("two_and_half_mib.bin");
    let mut data = std::fs::read(&damaged).unwrap();
    data[PIECE_LEN + 5] ^= 1;
    std::fs::write(&damaged, data).unwrap();
}

/// With `on_disk` the files are there and are checked first; one piece is damaged.
async fn run_v2_or_hybrid_download(hybrid: bool, on_disk: bool) {
    let (tmp, file_contents, asked) = fetch(
        7631 + u64::from(hybrid) + 2 * u64::from(on_disk),
        |tracker| build_torrent(tracker, hybrid),
        |options| {
            options.check_integrity = on_disk;
            // The download did not write them itself (#979).
            options.allow_overwrite = on_disk;
        },
        |dir, contents| {
            if on_disk {
                write_files(&dir.join(root_name(hybrid)), contents);
                damage(&dir.join(root_name(hybrid)));
            }
        },
    )
    .await;
    if on_disk {
        assert_eq!(asked, [5]);
    }
    for ((name, _), expected) in FILE_SPECS.iter().zip(file_contents.iter()) {
        let actual = std::fs::read(tmp.path().join(root_name(hybrid)).join(name)).unwrap();
        assert_eq!(actual.len(), expected.len(), "size mismatch for {name}");
        assert_eq!(actual, *expected, "content mismatch for {name}");
    }
}

/// The same files in a version 1 torrent, one after the other in its pieces.
fn build_v1_torrent(tracker_url: &str) -> Built {
    let (_, contents, _) = build_torrent(tracker_url, false);
    let pieces: Vec<Vec<u8>> =
        contents.concat().chunks(PIECE_LEN).map(<[u8]>::to_vec).collect();
    let files = FILE_SPECS.map(|(name, len)| bencode_v1_file(vec![name.to_string()], len));
    let hashes = pieces.iter().flat_map(|piece| Sha1::digest(piece).to_vec()).collect();
    let info = BTreeMap::from([
        (b"files".to_vec(), BencodeValue::List(files.to_vec())),
        (b"name".to_vec(), BencodeValue::Bytes(b"v1830".to_vec())),
        (b"piece length".to_vec(), BencodeValue::Int(PIECE_LEN as i64)),
        (b"pieces".to_vec(), BencodeValue::Bytes(hashes)),
    ]);
    let root = BTreeMap::from([
        (b"announce".to_vec(), BencodeValue::Bytes(tracker_url.as_bytes().to_vec())),
        (b"info".to_vec(), BencodeValue::Dict(info)),
    ]);
    (BencodeValue::Dict(root).encode(), contents, pieces)
}

/// #830: after a restart the chosen files are checked although one that was not chosen is not there.
#[tokio::test]
async fn a_file_that_was_not_chosen_does_not_stop_the_check_at_the_start() {
    let restarted = async |gid, root: &str, build: &dyn Fn(&str) -> Built, left_out: usize| {
        let chosen: Vec<usize> = (0..FILE_SPECS.len()).filter(|n| *n != left_out).collect();
        let select: Vec<String> = chosen.iter().map(|n| (n + 1).to_string()).collect();
        let (tmp, contents, asked) = fetch(
            gid,
            build,
            |options| {
                options.check_integrity = true;
                options.allow_overwrite = true;
                options.select_file = Some(select.join(","));
            },
            |dir, contents| {
                write_files(&dir.join(root), contents);
                if left_out != 4 {
                    damage(&dir.join(root));
                }
                std::fs::remove_file(dir.join(root).join(FILE_SPECS[left_out].0)).unwrap();
            },
        )
        .await;
        for n in chosen {
            let actual = std::fs::read(tmp.path().join(root).join(FILE_SPECS[n].0)).unwrap();
            assert!(actual == contents[n], "{root}: {}", FILE_SPECS[n].0);
        }
        asked
    };
    // The second of its pieces reaches into the file that is not there.
    assert_eq!(restarted(8303, "v1830", &build_v1_torrent, 4).await, [1]);
    // Every file has pieces of its own; only the damaged one is fetched.
    for (gid, hybrid) in [(8304, false), (8305, true)] {
        let build = |tracker: &str| build_torrent(tracker, hybrid);
        assert_eq!(restarted(gid, root_name(hybrid), &build, 1).await, [5]);
    }
}

fn write_files(folder: &std::path::Path, contents: &[Vec<u8>]) {
    std::fs::create_dir_all(folder).unwrap();
    for ((name, _), data) in FILE_SPECS.iter().zip(contents) {
        std::fs::write(folder.join(name), data).unwrap();
    }
}

#[tokio::test]
async fn issue_763_v2_only_small_and_large_files_download_from_peer() {
    run_v2_or_hybrid_download(false, false).await;
}

#[tokio::test]
async fn issue_763_hybrid_small_and_large_files_download_from_peer() {
    run_v2_or_hybrid_download(true, false).await;
}

/// #830: of files that are there only the damaged piece is fetched.
#[tokio::test]
async fn existing_v2_files_are_checked_at_the_start() {
    run_v2_or_hybrid_download(false, true).await;
}

#[tokio::test]
async fn existing_hybrid_files_are_checked_at_the_start() {
    run_v2_or_hybrid_download(true, true).await;
}

/// #830: a hybrid piece needs both hashes at the start too, as when it is received.
#[tokio::test]
async fn the_check_at_the_start_wants_both_hashes_of_a_hybrid_piece() {
    let (torrent, contents, _) = build_torrent("http://127.0.0.1:1/announce", true);
    let root = file_root(&contents[0]);
    let at = torrent
        .windows(root.len())
        .position(|part| part == root)
        .unwrap();
    let mut other = torrent.clone();
    other[at] ^= 1;
    for (gid, torrent, right) in [(8301, torrent, true), (8302, other, false)] {
        let dir = tempfile::tempdir().unwrap();
        write_files(&dir.path().join("hyb763"), &contents);
        let options = DownloadOptions {
            check_integrity: true,
            hash_check_only: true,
            enable_dht: false,
            ..DownloadOptions::default()
        };
        let folder = dir.path().to_string_lossy().into_owned();
        let mut cmd =
            BtDownloadCommand::new(GroupId::new(gid), &torrent, &options, Some(&folder)).unwrap();
        let checked = cmd.execute().await;
        assert_eq!(checked.is_ok(), right, "{checked:?}");
    }
}
