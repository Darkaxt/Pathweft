use super::*;

#[tokio::test]
async fn prepared_get_uses_preemptive_credentials_for_filename_metadata() {
    use tokio::io::{AsyncReadExt, AsyncWriteExt};
    use tokio::net::TcpListener;

    let listener = TcpListener::bind("127.0.0.1:0")
        .await
        .expect("bind authenticated filename fixture");
    let address = listener
        .local_addr()
        .expect("read authenticated filename fixture address");
    let server = tokio::spawn(async move {
        let (mut stream, _) = listener
            .accept()
            .await
            .expect("accept authenticated filename request");
        let mut request = Vec::new();
        loop {
            let mut chunk = [0u8; 1024];
            let bytes = stream
                .read(&mut chunk)
                .await
                .expect("read authenticated filename request");
            assert!(bytes > 0, "authenticated request ended before its headers");
            request.extend_from_slice(&chunk[..bytes]);
            if request.windows(4).any(|window| window == b"\r\n\r\n") {
                break;
            }
        }
        let request = String::from_utf8_lossy(&request);
        assert!(request.starts_with("GET /download HTTP/1.1\r\n"));
        assert!(
            request
                .lines()
                .any(|line| line.eq_ignore_ascii_case("authorization: Basic dXNlcjpwYXNz")),
            "request did not contain preemptive credentials: {request}"
        );
        stream
            .write_all(
                b"HTTP/1.1 200 OK\r\nContent-Length: 4\r\nContent-Disposition: attachment; filename=auth.txt\r\nConnection: close\r\n\r\ndata",
            )
            .await
            .expect("write authenticated GET response");
    });

    let directory = tempfile::tempdir().expect("create authenticated output directory");
    let options = DownloadOptions {
        allow_overwrite: true,
        dir: Some(directory.path().to_string_lossy().into_owned()),
        force_sequential: true,
        http_user: Some("user".to_string()),
        http_passwd: Some("pass".to_string()),
        ..DownloadOptions::default()
    };
    let uri = format!("http://{address}/download");
    let mut command = DownloadCommand::new(GroupId::new(1006), &uri, &options, None, None)
        .expect("create authenticated filename command");

    tokio::time::timeout(Duration::from_secs(5), command.execute())
        .await
        .expect("authenticated filename download should not hang")
        .expect("authenticated filename download should complete");

    assert_eq!(
        std::fs::read(directory.path().join("auth.txt")).expect("read authenticated filename"),
        b"data"
    );
    server
        .await
        .expect("authenticated filename fixture should finish");
}

#[tokio::test]
async fn sequential_resume_from_split_checkpoint_stops_at_first_gap() {
    use crate::filesystem::control_file::ControlFile;
    use tokio::io::AsyncWriteExt;
    use tokio::net::TcpListener;

    let listener = TcpListener::bind("127.0.0.1:0")
        .await
        .expect("bind split checkpoint fixture");
    let address = listener
        .local_addr()
        .expect("read split checkpoint fixture address");
    let expected: Vec<u8> = (0..1000).map(|index| (index % 251) as u8).collect();
    let response_body = expected[100..].to_vec();
    let server = tokio::spawn(async move {
        let (mut stream, _) = listener
            .accept()
            .await
            .expect("accept split checkpoint request");
        let request = read_http_request(&mut stream).await;
        assert!(
            request
                .lines()
                .any(|line| line.eq_ignore_ascii_case("range: bytes=100-")),
            "sequential resume must stop at the first unfinished piece: {request:?}"
        );

        let mut response = format!(
            "HTTP/1.1 206 Partial Content\r\nContent-Length: {}\r\nContent-Range: bytes 100-999/1000\r\nAccept-Ranges: bytes\r\nConnection: close\r\n\r\n",
            response_body.len()
        )
        .into_bytes();
        response.extend_from_slice(&response_body);
        stream
            .write_all(&response)
            .await
            .expect("write split checkpoint response");
    });

    let directory = tempfile::tempdir().expect("create split checkpoint output directory");
    let output = directory.path().join("split-gap.bin");
    tokio::fs::write(&output, &expected)
        .await
        .expect("create split checkpoint output");
    let control_path = ControlFile::control_path_for(&output);
    let mut control = ControlFile::open_or_create_with_piece_length(&control_path, 1000, 100)
        .await
        .expect("create split control file");
    control.mark_piece_done(0);
    control.mark_piece_done(2);
    control.save().await.expect("save split control file");

    let options = DownloadOptions {
        continue_download: true,
        dir: Some(directory.path().to_string_lossy().into_owned()),
        force_sequential: true,
        ..DownloadOptions::default()
    };
    let uri = format!("http://{address}/split-gap.bin");
    let mut command = DownloadCommand::new(
        GroupId::new(1017),
        &uri,
        &options,
        directory.path().to_str(),
        Some("split-gap.bin"),
    )
    .expect("create sequential split checkpoint command");

    tokio::time::timeout(Duration::from_secs(5), command.execute())
        .await
        .expect("split checkpoint resume should not hang")
        .expect("split checkpoint resume should complete");

    assert_eq!(tokio::fs::read(&output).await.unwrap(), expected);
    server
        .await
        .expect("split checkpoint fixture should finish");
}

#[tokio::test]
async fn unverified_206_restarts_once_from_zero_and_mismatched_one_use_returns_416() {
    use crate::filesystem::control_file::ControlFile;
    use std::sync::Arc;
    use std::sync::atomic::{AtomicUsize, Ordering};
    use tokio::io::AsyncWriteExt;
    use tokio::net::TcpListener;

    // 1. Reusable mirror (use_head=true): 206 with incomplete Content-Range restarts once from zero.
    let listener = TcpListener::bind("127.0.0.1:0").await.unwrap();
    let address = listener.local_addr().unwrap();
    let full_body = b"0123456789abcdefghij".to_vec();
    let body_for_server = full_body.clone();
    let server = tokio::spawn(async move {
        // Request 1: HEAD (returns no Content-Length so total stays unknown until GET)
        let (mut s0, _) = listener.accept().await.unwrap();
        let req0 = read_http_request(&mut s0).await;
        assert!(req0.starts_with("HEAD "), "expected HEAD first: {req0:?}");
        s0.write_all(b"HTTP/1.1 200 OK\r\nAccept-Ranges: bytes\r\nConnection: close\r\n\r\n")
            .await
            .unwrap();
        // Request 2: ranged GET -> 206 with unverifiable total ('*')
        let (mut s1, _) = listener.accept().await.unwrap();
        let req1 = read_http_request(&mut s1).await;
        assert!(
            req1.lines().any(|l| l.eq_ignore_ascii_case("range: bytes=10-")),
            "expected Range: bytes=10-, got {req1:?}"
        );
        s1.write_all(b"HTTP/1.1 206 Partial Content\r\nContent-Range: bytes 10-19/*\r\nContent-Length: 10\r\nConnection: close\r\n\r\nabcdefghij")
            .await
            .unwrap();
        // Request 3: fresh GET from zero -> 200 OK with full file
        let (mut s2, _) = listener.accept().await.unwrap();
        let req2 = read_http_request(&mut s2).await;
        assert!(
            !req2.lines().any(|l| l.to_ascii_lowercase().starts_with("range:")),
            "fresh restart must not send Range: {req2:?}"
        );
        let mut resp = format!(
            "HTTP/1.1 200 OK\r\nContent-Length: {}\r\nConnection: close\r\n\r\n",
            body_for_server.len()
        )
        .into_bytes();
        resp.extend_from_slice(&body_for_server);
        s2.write_all(&resp).await.unwrap();
    });

    let dir = tempfile::tempdir().unwrap();
    let output = dir.path().join("restart.bin");
    tokio::fs::write(&output, &full_body[..10]).await.unwrap();
    let control_path = ControlFile::control_path_for(&output);
    let mut control = ControlFile::open_or_create_with_piece_length(&control_path, 20, 10)
        .await
        .unwrap();
    control.mark_piece_done(0);
    control.save().await.unwrap();

    let options = DownloadOptions {
        continue_download: true,
        always_resume: false,
        use_head: true,
        split: Some(1),
        dir: Some(dir.path().to_string_lossy().into_owned()),
        pathweft_output: Some(output.to_string_lossy().into_owned()),
        force_sequential: true,
        ..DownloadOptions::default()
    };
    let uri = format!("http://{address}/restart.bin");
    let mut cmd = DownloadCommand::new(GroupId::new(1018), &uri, &options, dir.path().to_str(), Some("restart.bin")).unwrap();
    tokio::time::timeout(Duration::from_secs(5), cmd.execute()).await.unwrap().unwrap();
    assert_eq!(tokio::fs::read(&output).await.unwrap(), full_body);
    server.await.unwrap();

    // 2. One-use address (use_head=false): mismatched 206 total returns HTTP 416 with zero bytes kept, no retry.
    let listener2 = TcpListener::bind("127.0.0.1:0").await.unwrap();
    let address2 = listener2.local_addr().unwrap();
    let hits = Arc::new(AtomicUsize::new(0));
    let hits_server = Arc::clone(&hits);
    let server2 = tokio::spawn(async move {
        let (mut s, _) = listener2.accept().await.unwrap();
        hits_server.fetch_add(1, Ordering::SeqCst);
        let _ = read_http_request(&mut s).await;
        s.write_all(b"HTTP/1.1 206 Partial Content\r\nContent-Range: bytes 10-19/50\r\nContent-Length: 10\r\nConnection: close\r\n\r\nabcdefghij")
            .await
            .unwrap();
    });

    let dir2 = tempfile::tempdir().unwrap();
    let output2 = dir2.path().join("oneuse.bin");
    tokio::fs::write(&output2, &full_body[..10]).await.unwrap();
    let control_path2 = ControlFile::control_path_for(&output2);
    let mut control2 = ControlFile::open_or_create_with_piece_length(&control_path2, 20, 10)
        .await
        .unwrap();
    control2.mark_piece_done(0);
    control2.save().await.unwrap();

    let options2 = DownloadOptions {
        continue_download: true,
        always_resume: false,
        use_head: false,
        split: Some(1),
        dir: Some(dir2.path().to_string_lossy().into_owned()),
        pathweft_output: Some(output2.to_string_lossy().into_owned()),
        force_sequential: true,
        ..DownloadOptions::default()
    };
    let uri2 = format!("http://{address2}/oneuse.bin");
    let mut cmd2 = DownloadCommand::new(GroupId::new(1019), &uri2, &options2, dir2.path().to_str(), Some("oneuse.bin")).unwrap();
    let err = tokio::time::timeout(Duration::from_secs(5), cmd2.execute())
        .await
        .unwrap()
        .unwrap_err();
    assert!(err.to_string().contains("HTTP error: 416"), "expected HTTP error: 416, got {err}");
    assert_eq!(hits.load(Ordering::SeqCst), 1);
    assert!(tokio::fs::read(&output2).await.unwrap().is_empty());
    assert!(!control_path2.exists());
    server2.await.unwrap();
}

#[tokio::test]
async fn one_use_416_with_saved_checkpoint_resets_progress_and_sends_one_request() {
    use crate::filesystem::control_file::ControlFile;
    use std::sync::Arc;
    use std::sync::atomic::{AtomicUsize, Ordering};
    use tokio::io::AsyncWriteExt;
    use tokio::net::TcpListener;

    let listener = TcpListener::bind("127.0.0.1:0").await.unwrap();
    let address = listener.local_addr().unwrap();
    let hits = Arc::new(AtomicUsize::new(0));
    let hits_server = Arc::clone(&hits);
    let server = tokio::spawn(async move {
        let (mut s, _) = listener.accept().await.unwrap();
        hits_server.fetch_add(1, Ordering::SeqCst);
        let req = read_http_request(&mut s).await;
        assert!(req.lines().any(|l| l.eq_ignore_ascii_case("range: bytes=10-")));
        s.write_all(b"HTTP/1.1 416 Range Not Satisfiable\r\nContent-Length: 0\r\nConnection: close\r\n\r\n")
            .await
            .unwrap();
    });

    let dir = tempfile::tempdir().unwrap();
    let output = dir.path().join("cp416.bin");
    tokio::fs::write(&output, b"0123456789").await.unwrap();
    let control_path = ControlFile::control_path_for(&output);
    let mut control = ControlFile::open_or_create_with_piece_length(&control_path, 20, 10)
        .await
        .unwrap();
    control.mark_piece_done(0);
    control.save().await.unwrap();

    let options = DownloadOptions {
        continue_download: true,
        always_resume: false,
        use_head: false,
        split: Some(1),
        dir: Some(dir.path().to_string_lossy().into_owned()),
        pathweft_output: Some(output.to_string_lossy().into_owned()),
        force_sequential: true,
        ..DownloadOptions::default()
    };
    let uri = format!("http://{address}/cp416.bin");
    let mut cmd = DownloadCommand::new(GroupId::new(1020), &uri, &options, dir.path().to_str(), Some("cp416.bin")).unwrap();
    let err = tokio::time::timeout(Duration::from_secs(5), cmd.execute())
        .await
        .unwrap()
        .unwrap_err();
    assert!(err.to_string().contains("HTTP error: 416"), "expected HTTP error: 416, got {err}");
    assert_eq!(hits.load(Ordering::SeqCst), 1);
    assert!(tokio::fs::read(&output).await.unwrap().is_empty());
    assert!(!control_path.exists());
    server.await.unwrap();
}

#[tokio::test]
async fn single_connection_and_no_head_downloads_never_send_range_probe() {
    use crate::filesystem::control_file::ControlFile;
    use std::sync::Arc;
    use std::sync::atomic::{AtomicUsize, Ordering};
    use tokio::io::AsyncWriteExt;
    use tokio::net::TcpListener;

    // 1. Large resume with known total (use_head=false, split=1): only the single payload GET is sent.
    let total: usize = (crate::constants::CONCURRENT_MIN_FILE_SIZE as usize) + 1024;
    let done: usize = 64 * 1024;
    let remaining = vec![b'x'; total - done];
    let listener = TcpListener::bind("127.0.0.1:0").await.unwrap();
    let address = listener.local_addr().unwrap();
    let hits = Arc::new(AtomicUsize::new(0));
    let hits_server = Arc::clone(&hits);
    let rem_server = remaining.clone();
    let server = tokio::spawn(async move {
        let (mut s, _) = listener.accept().await.unwrap();
        hits_server.fetch_add(1, Ordering::SeqCst);
        let req = read_http_request(&mut s).await;
        assert!(req.starts_with("GET "), "expected GET: {req:?}");
        assert!(
            req.lines().any(|l| l.eq_ignore_ascii_case(&format!("range: bytes={done}-"))),
            "expected resume Range header, got {req:?}"
        );
        let mut resp = format!(
            "HTTP/1.1 206 Partial Content\r\nContent-Range: bytes {done}-{}/{total}\r\nContent-Length: {}\r\nConnection: close\r\n\r\n",
            total - 1,
            rem_server.len()
        )
        .into_bytes();
        resp.extend_from_slice(&rem_server);
        s.write_all(&resp).await.unwrap();
    });

    let dir = tempfile::tempdir().unwrap();
    let output = dir.path().join("large.bin");
    tokio::fs::write(&output, vec![b'a'; done]).await.unwrap();
    let control_path = ControlFile::control_path_for(&output);
    let mut control = ControlFile::open_or_create_with_piece_length(&control_path, total as u64, done as u32)
        .await
        .unwrap();
    control.mark_piece_done(0);
    control.save().await.unwrap();

    let options = DownloadOptions {
        continue_download: true,
        use_head: false,
        split: Some(1),
        dir: Some(dir.path().to_string_lossy().into_owned()),
        ..DownloadOptions::default()
    };
    let uri = format!("http://{address}/large.bin");
    let mut cmd = DownloadCommand::new(GroupId::new(1021), &uri, &options, dir.path().to_str(), Some("large.bin")).unwrap();
    tokio::time::timeout(Duration::from_secs(5), cmd.execute()).await.unwrap().unwrap();
    assert_eq!(hits.load(Ordering::SeqCst), 1);
    server.await.unwrap();

    // 2. Unnamed file (use_head=false, split=1): only the single payload GET is sent.
    let listener2 = TcpListener::bind("127.0.0.1:0").await.unwrap();
    let address2 = listener2.local_addr().unwrap();
    let hits2 = Arc::new(AtomicUsize::new(0));
    let hits2_server = Arc::clone(&hits2);
    let server2 = tokio::spawn(async move {
        let (mut s, _) = listener2.accept().await.unwrap();
        hits2_server.fetch_add(1, Ordering::SeqCst);
        let req = read_http_request(&mut s).await;
        assert!(req.starts_with("GET "), "expected GET: {req:?}");
        s.write_all(b"HTTP/1.1 200 OK\r\nContent-Disposition: attachment; filename=unnamed.bin\r\nConnection: close\r\n\r\nhello")
            .await
            .unwrap();
    });

    let dir2 = tempfile::tempdir().unwrap();
    let options2 = DownloadOptions {
        allow_overwrite: true,
        use_head: false,
        split: Some(1),
        dir: Some(dir2.path().to_string_lossy().into_owned()),
        ..DownloadOptions::default()
    };
    let uri2 = format!("http://{address2}/download");
    let mut cmd2 = DownloadCommand::new(GroupId::new(1022), &uri2, &options2, None, None).unwrap();
    tokio::time::timeout(Duration::from_secs(5), cmd2.execute()).await.unwrap().unwrap();
    assert_eq!(hits2.load(Ordering::SeqCst), 1);
    assert_eq!(tokio::fs::read(dir2.path().join("unnamed.bin")).await.unwrap(), b"hello");
    server2.await.unwrap();
}
