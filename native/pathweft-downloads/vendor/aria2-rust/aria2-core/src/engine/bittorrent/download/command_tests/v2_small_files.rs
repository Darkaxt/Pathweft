//! Issue #763 regression tests: version 2 and hybrid torrents with piece
//! length 1 MiB and files of 1 byte, 20 KiB, 600 KiB, 1 MiB, and 2.5 MiB
//! downloaded end-to-end from a real local BitTorrent peer.

use std::collections::BTreeMap;
use std::net::SocketAddr;
use std::sync::Arc;

use aria2_protocol::bencode::{BencodeValue, encode};
use aria2_protocol::bittorrent::torrent::merkle::{file_root, piece_root, root_from_piece_layer};
use aria2_protocol::bittorrent::torrent::parser::TorrentMeta;
use sha1::{Digest, Sha1};
use tokio::io::{AsyncReadExt, AsyncWriteExt};
use tokio::net::TcpListener;

use crate::engine::bittorrent::download::command::BtDownloadCommand;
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

fn build_torrent(tracker_url: &str, hybrid: bool) -> (Vec<u8>, Vec<Vec<u8>>, Vec<Vec<u8>>) {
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
        attr.insert(b"length".to_vec(), BencodeValue::Integer(*len as i64));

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
            let mut layer_hashes = Vec::new();
            let mut layer_bytes = Vec::new();
            let chunks: Vec<&[u8]> = data.chunks(PIECE_LEN).collect();
            for (ci, chunk) in chunks.iter().enumerate() {
                let pr = piece_root(chunk, PIECE_LEN).unwrap();
                layer_hashes.push(pr);
                layer_bytes.extend_from_slice(&pr);
                let mut piece_buf = chunk.to_vec();
                if hybrid {
                    if ci + 1 < chunks.len() {
                        v1_sha1_bytes.extend_from_slice(&Sha1::digest(&piece_buf));
                    } else {
                        // Last file in torrent: no trailing pad needed.
                        v1_sha1_bytes.extend_from_slice(&Sha1::digest(&piece_buf));
                    }
                }
                wire_pieces.push(piece_buf);
            }
            let root = root_from_piece_layer(&layer_hashes).unwrap();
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
    info.insert(b"meta version".to_vec(), BencodeValue::Integer(2));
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
        BencodeValue::Integer(PIECE_LEN as i64),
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
        encode(&BencodeValue::Dict(root)),
        file_contents,
        wire_pieces,
    )
}

fn bencode_v1_file(path: Vec<String>, len: usize) -> BencodeValue {
    let mut d = BTreeMap::new();
    d.insert(b"length".to_vec(), BencodeValue::Integer(len as i64));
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

async fn spawn_seed_peer(
    info_hash: [u8; 20],
    pieces: Arc<Vec<Vec<u8>>>,
) -> (SocketAddr, tokio::task::JoinHandle<()>) {
    let listener = TcpListener::bind("127.0.0.1:0").await.unwrap();
    let addr = listener.local_addr().unwrap();
    let handle = tokio::spawn(async move {
        let Ok((mut stream, _)) = listener.accept().await else {
            return;
        };
        let mut hs = [0u8; 68];
        if stream.read_exact(&mut hs).await.is_err() {
            return;
        }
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
        body_dict.insert(b"interval".to_vec(), BencodeValue::Integer(60));
        body_dict.insert(b"peers".to_vec(), BencodeValue::Bytes(compact));
        let body = encode(&BencodeValue::Dict(body_dict));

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

async fn run_v2_or_hybrid_download(hybrid: bool) {
    let tmp = tempfile::tempdir().unwrap();
    let dl_dir = tmp.path().join("dl");
    let part_dir = tmp.path().join("parts");
    std::fs::create_dir_all(&dl_dir).unwrap();

    // Build once with placeholder tracker to learn the network_info_hash,
    // then rebuild with the real local tracker URL (announce is outside `info`).
    let (tmp_bytes, file_contents, wire_pieces) =
        build_torrent("http://127.0.0.1:1/announce", hybrid);
    let meta = TorrentMeta::parse(&tmp_bytes).unwrap();
    let network_hash = meta.network_info_hash();

    let (peer_addr, peer_task) = spawn_seed_peer(network_hash, Arc::new(wire_pieces)).await;
    let (tracker_url, tracker_task) = spawn_compact_tracker(peer_addr).await;
    let (torrent_bytes, _, _) = build_torrent(&tracker_url, hybrid);

    let mut options = DownloadOptions::default();
    options.dir = Some(dl_dir.to_string_lossy().into_owned());
    options.pathweft_part_dir = Some(part_dir.to_string_lossy().into_owned());
    options.seed_time = Some(0.0);
    options.enable_dht = false;
    options.enable_dht6 = false;
    options.bt_enable_lpd = false;
    options.enable_peer_exchange = false;
    options.enable_public_trackers = false;
    options.file_allocation = Some("none".to_string());

    let mut cmd = BtDownloadCommand::new(
        GroupId::new(if hybrid { 7631 } else { 7632 }),
        &torrent_bytes,
        &options,
        Some(&dl_dir.to_string_lossy()),
    )
    .unwrap();

    tokio::time::timeout(std::time::Duration::from_secs(30), cmd.execute())
        .await
        .expect("v2/hybrid download timed out")
        .expect("v2/hybrid download failed");

    peer_task.abort();
    tracker_task.abort();

    let root_name = if hybrid { "hyb763" } else { "v2763" };
    for ((name, _), expected) in FILE_SPECS.iter().zip(file_contents.iter()) {
        let actual = std::fs::read(dl_dir.join(root_name).join(name)).unwrap();
        assert_eq!(actual.len(), expected.len(), "size mismatch for {name}");
        assert_eq!(actual, *expected, "content mismatch for {name}");
    }
}

#[tokio::test]
async fn issue_763_v2_only_small_and_large_files_download_from_peer() {
    run_v2_or_hybrid_download(false).await;
}

#[tokio::test]
async fn issue_763_hybrid_small_and_large_files_download_from_peer() {
    run_v2_or_hybrid_download(true).await;
}
