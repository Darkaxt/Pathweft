//! DL-42: a log file on a disk that makes writes wait does not hold the threads that log.

use std::io::Write;
use std::sync::mpsc::{Receiver, RecvTimeoutError, Sender, channel};
use std::time::Duration;

/// A file whose first write waits until the test lets it go.
struct Slow {
    go: Option<Receiver<()>>,
    written: Sender<Vec<u8>>,
}

impl Write for Slow {
    fn write(&mut self, line: &[u8]) -> std::io::Result<usize> {
        if let Some(go) = self.go.take() {
            let _ = go.recv_timeout(Duration::from_secs(10));
        }
        let _ = self.written.send(line.to_vec());
        Ok(line.len())
    }

    fn flush(&mut self) -> std::io::Result<()> {
        Ok(())
    }
}

#[test]
fn a_log_write_that_waits_holds_nobody_and_loses_nothing() {
    let (go, wait) = channel();
    let (written, lines) = channel();
    let mut log = aria2_core::log::in_background(Box::new(Slow { go: Some(wait), written }));
    let (done, all_in) = channel();
    std::thread::spawn(move || {
        for n in 0..1000 {
            log.write_all(format!("{n}\n").as_bytes()).unwrap();
        }
        done.send(()).unwrap();
    });
    all_in.recv_timeout(Duration::from_secs(10)).expect("logging waited for the disk");
    assert!(lines.try_recv().is_err(), "the disk was not held");

    let (closing, close_started) = channel();
    let (closed, close_done) = channel();
    std::thread::spawn(move || {
        closing.send(()).unwrap();
        aria2_core::log::close();
        closed.send(()).unwrap();
    });
    close_started.recv_timeout(Duration::from_secs(5)).unwrap();
    // The old guard timed out after one second even with a small queue.
    let premature = close_done.recv_timeout(Duration::from_millis(1500));
    go.send(()).unwrap();
    assert_eq!(premature, Err(RecvTimeoutError::Timeout));
    close_done.recv_timeout(Duration::from_secs(5)).unwrap();
    let text: Vec<u8> = (0..1000).flat_map(|_| lines.try_recv().unwrap()).collect();
    let expected: String = (0..1000).map(|n| format!("{n}\n")).collect();
    assert_eq!(String::from_utf8(text).unwrap(), expected);
}
