//! #878: the path of a file on an SFTP server and what the server says are not in the log.

use super::*;
use crate::dns::dns_cache::DnsCache;
use aria2_protocol::sftp::packet::{
    SSH_FX_FAILURE, SSH_FX_PERMISSION_DENIED, SftpFileAttrs, SftpPacket,
};
use russh::server::{self, Auth, Msg, Session};
use russh::{Channel, ChannelId};
use std::sync::Mutex;
use tokio::io::{AsyncReadExt, AsyncWriteExt};

const KEY: &str = "mArKeR878";

/// One check after the other: a download beside it takes lines away from the one that reads the log.
static ALONE: tokio::sync::Mutex<()> = tokio::sync::Mutex::const_new(());

struct Rng;

impl russh::keys::ssh_key::rand_core::TryRng for Rng {
    type Error = std::convert::Infallible;

    fn try_next_u32(&mut self) -> Result<u32, Self::Error> {
        let mut bytes = [0; 4];
        self.try_fill_bytes(&mut bytes)?;
        Ok(u32::from_ne_bytes(bytes))
    }

    fn try_next_u64(&mut self) -> Result<u64, Self::Error> {
        let mut bytes = [0; 8];
        self.try_fill_bytes(&mut bytes)?;
        Ok(u64::from_ne_bytes(bytes))
    }

    fn try_fill_bytes(&mut self, dest: &mut [u8]) -> Result<(), Self::Error> {
        getrandom::fill(dest).expect("OS random source failed");
        Ok(())
    }
}

impl russh::keys::ssh_key::rand_core::TryCryptoRng for Rng {}

#[derive(Default)]
struct Client {
    channel: Option<Channel<Msg>>,
}

impl server::Handler for Client {
    type Error = Box<dyn std::error::Error + Send + Sync>;

    async fn auth_password(&mut self, _user: &str, _password: &str) -> Result<Auth, Self::Error> {
        Ok(Auth::Accept)
    }

    async fn channel_open_session(
        &mut self,
        channel: Channel<Msg>,
        reply: server::ChannelOpenHandle,
        _session: &mut Session,
    ) -> Result<(), Self::Error> {
        self.channel = Some(channel);
        reply.accept().await;
        Ok(())
    }

    async fn subsystem_request(
        &mut self,
        id: ChannelId,
        _name: &str,
        session: &mut Session,
    ) -> Result<(), Self::Error> {
        session.channel_success(id)?;
        let channel = self.channel.take().expect("an open channel");
        tokio::spawn(serve(channel.into_stream()));
        Ok(())
    }
}

/// What it does depends on the name of the file.
async fn serve(mut stream: russh::ChannelStream<Msg>) {
    let (mut buffer, mut opened) = (Vec::new(), String::new());
    loop {
        let packet = match SftpPacket::decode(&buffer) {
            Ok((packet, length)) => {
                buffer.drain(..length);
                packet
            }
            Err(_) => {
                let mut more = [0; 4096];
                match stream.read(&mut more).await {
                    Ok(length) if length > 0 => buffer.extend(&more[..length]),
                    _ => return,
                }
                continue;
            }
        };
        let refuses = |request_id, code| SftpPacket::Status {
            request_id,
            code,
            message: format!("not /{KEY}, see http://127.0.0.1/{KEY}"),
            language: "en".into(),
        };
        let answer = match packet {
            SftpPacket::Init { .. } => SftpPacket::Version {
                version: 3,
                extensions: Vec::new(),
            },
            SftpPacket::Stat { request_id, path } if path.contains("closed") => {
                refuses(request_id, SSH_FX_PERMISSION_DENIED)
            }
            SftpPacket::Stat { request_id, path } => {
                let mode = if path.contains("folder") {
                    0o040_755
                } else {
                    0o100_644
                };
                opened = path;
                SftpPacket::Attrs {
                    request_id,
                    attrs: SftpFileAttrs::full(4, 0, 0, mode, 0, 0),
                }
            }
            SftpPacket::Open { request_id, .. } => SftpPacket::Handle {
                request_id,
                handle: b"handle".to_vec(),
            },
            SftpPacket::Read { request_id, .. } if opened.contains("broken") => {
                refuses(request_id, SSH_FX_FAILURE)
            }
            SftpPacket::Read { request_id, .. } => SftpPacket::Data {
                request_id,
                data: b"data".to_vec(),
            },
            SftpPacket::Close { request_id, .. } => refuses(request_id, SSH_FX_FAILURE),
            other => panic!("unexpected {other:?}"),
        };
        let bytes = answer.encode().expect("an answer");
        if stream.write_all(&bytes).await.is_err() {
            return;
        }
    }
}

/// The address of a server on this PC and the fingerprint of its key, so that no list of known
/// servers is read or written.
async fn sftp_server() -> (String, String) {
    let key = russh::keys::PrivateKey::random(&mut Rng, russh::keys::ssh_key::Algorithm::Ed25519)
        .expect("a key");
    let fingerprint = key
        .public_key()
        .fingerprint(russh::keys::ssh_key::HashAlg::Sha256)
        .to_string();
    let config = Arc::new(server::Config {
        keys: vec![key],
        ..Default::default()
    });
    let listener = tokio::net::TcpListener::bind("127.0.0.1:0").await.unwrap();
    let address = listener.local_addr().unwrap();
    tokio::spawn(async move {
        while let Ok((stream, _)) = listener.accept().await {
            let config = Arc::clone(&config);
            tokio::spawn(async move {
                if let Ok(running) = server::run_stream(config, stream, Client::default()).await {
                    let _ = running.await;
                }
            });
        }
    });
    (
        format!("sftp://somebody:secret@{address}/{KEY}"),
        fingerprint,
    )
}

#[derive(Clone, Default)]
struct Said(Arc<Mutex<Vec<u8>>>);

impl std::io::Write for Said {
    fn write(&mut self, bytes: &[u8]) -> std::io::Result<usize> {
        self.0.lock().unwrap().extend(bytes);
        Ok(bytes.len())
    }

    fn flush(&mut self) -> std::io::Result<()> {
        Ok(())
    }
}

/// Lets the engine fetch it; "none" when that went well.
async fn error_of(group: Arc<std::sync::RwLock<RequestGroup>>) -> String {
    let (completed, mut completion) = tokio::sync::mpsc::unbounded_channel();
    let services = super::tests::dependencies(Arc::new(tokio::sync::Mutex::new(DnsCache::new())));
    spawn_download_task(group, services, 0, completed).expect("it starts");
    let (_, _, result) =
        tokio::time::timeout(std::time::Duration::from_secs(20), completion.recv())
            .await
            .expect("it ends")
            .expect("its result");
    match result {
        TaskResult::Success => "none".to_string(),
        TaskResult::Failed(error) | TaskResult::FailedWithContext { error, .. } => {
            error.to_string()
        }
        TaskResult::Cancelled => panic!("it was cancelled"),
    }
}

/// #915: the file of a list over SFTP is written under the name of the list, not of the address, also after a restart.
#[tokio::test]
async fn a_restored_list_file_over_sftp_is_written_under_the_name_of_the_list() {
    use crate::session::session_serializer::{
        group_to_entry, load_from_file, save_to_file_with_entries,
    };

    let _alone = ALONE.lock().await;
    let (server, fingerprint) = sftp_server().await;
    let out = tempfile::tempdir().unwrap();
    let options = || DownloadOptions {
        dir: Some(out.path().to_string_lossy().into_owned()),
        ssh_host_key_md: Some(format!("sha-256={fingerprint}")),
        max_retries: 1,
        ..DownloadOptions::default()
    };
    let before = RequestGroup::new(
        GroupId::new(9150),
        vec![format!("{server}/whole-by-address.bin")],
        options(),
    );
    before.set_output_name("list.bin");
    let kept = tempfile::tempdir().unwrap();
    let session = kept.path().join("session.txt");
    let entry = group_to_entry(&before).expect("it is saved");
    save_to_file_with_entries(&session, &[entry]).await.unwrap();

    let saved = load_from_file(&session).await.unwrap().remove(0);
    assert!(!saved.options.contains_key("out"), "{:?}", saved.options);
    let restored = RequestGroup::new(GroupId::new(9150), saved.uris.clone(), options());
    restored.set_output_name(saved.options["aria2-rust-output-name"].clone());

    assert_eq!(error_of(Arc::new(std::sync::RwLock::new(restored))).await, "none");
    let written: Vec<_> =
        std::fs::read_dir(out.path()).unwrap().map(|file| file.unwrap().file_name()).collect();
    assert_eq!(written, ["list.bin"]);
    assert_eq!(std::fs::read(out.path().join("list.bin")).unwrap(), b"data");
}

#[tokio::test]
async fn no_line_of_the_log_holds_the_path_or_the_words_of_an_sftp_server() {
    let _alone = ALONE.lock().await;
    let said = Said::default();
    let written = said.clone();
    let _heard = tracing::subscriber::set_default(
        tracing_subscriber::fmt()
            .with_max_level(tracing::Level::INFO)
            .with_ansi(false)
            .with_writer(move || written.clone())
            .finish(),
    );
    let (server, fingerprint) = sftp_server().await;
    let out = tempfile::tempdir().unwrap();

    let mut errors = Vec::new();
    for (number, name) in ["folder", "closed", "broken", "whole"]
        .into_iter()
        .enumerate()
    {
        let options = DownloadOptions {
            dir: Some(out.path().to_string_lossy().into_owned()),
            ssh_host_key_md: Some(format!("sha-256={fingerprint}")),
            max_retries: 1,
            ..DownloadOptions::default()
        };
        let group = Arc::new(std::sync::RwLock::new(RequestGroup::new(
            GroupId::new(8780 + number as u64),
            vec![format!("{server}/{name}-{KEY}.bin")],
            options,
        )));
        errors.push(error_of(group).await);
    }

    // Whoever asked still hears all of it. That the first is no regular file is told as "not found".
    let [folder, closed, broken, whole] = &errors[..] else {
        unreachable!()
    };
    assert_eq!(folder, "Recoverable error: Resource not found");
    assert!(closed.contains(&format!("{KEY}/closed")), "{closed}");
    assert!(broken.contains(KEY), "{broken}");
    assert_eq!(whole, "none");

    let log = String::from_utf8(said.0.lock().unwrap().clone()).unwrap();
    let told: Vec<&str> = log
        .lines()
        .filter(|line| line.contains(KEY) || line.contains("somebody") || line.contains("secret"))
        .collect();
    assert!(told.is_empty(), "the log holds:\n{}", told.join("\n"));
    for kept in [
        "error=Permission denied",
        "error=SFTP request failed (4)",
        "error=Download failed (4)",
        "closing remote file: SFTP request failed (4)",
    ] {
        assert!(log.contains(kept), "{kept} is not in:\n{log}");
    }
}
