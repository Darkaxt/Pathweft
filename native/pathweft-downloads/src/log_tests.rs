//! DL-42: a log file on a disk that makes writes wait does not hold the threads that log.

use std::io::Write;
use std::sync::mpsc::{Receiver, Sender, channel};
use std::time::{Duration, Instant};

/// A file whose first write waits until the test lets it go.
struct Slow {
    go: Option<Receiver<()>>,
    written: Sender<Vec<u8>>,
}

impl Write for Slow {
    fn write(&mut self, line: &[u8]) -> std::io::Result<usize> {
        if let Some(go) = self.go.take() {
            let _ = go.recv();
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

    go.send(()).unwrap();
    let since = Instant::now();
    let text: Vec<u8> = (0..1000).flat_map(|_| lines.recv_timeout(Duration::from_secs(10)).unwrap()).collect();
    let expected: String = (0..1000).map(|n| format!("{n}\n")).collect();
    assert_eq!(String::from_utf8(text).unwrap(), expected);
    assert!(since.elapsed() < Duration::from_secs(10));
    aria2_core::log::close();
}
