use std::fs::{File, OpenOptions};
use std::io::{self, Write};
use std::path::{Path, PathBuf};
use std::sync::{Arc, Mutex, mpsc};
use std::time::Duration;
use tracing::Level;
use tracing_subscriber::{
    EnvFilter,
    fmt::{self, format::FmtSpan},
    layer::{Layer, SubscriberExt},
    util::SubscriberInitExt,
};

fn parse_log_level(level_str: &str) -> Level {
    match level_str.to_lowercase().as_str() {
        "trace" => Level::TRACE,
        "debug" => Level::DEBUG,
        "info" | "notice" => Level::INFO,
        "warn" => Level::WARN,
        "error" => Level::ERROR,
        _ => Level::INFO,
    }
}

// ---------------------------------------------------------------------------
// Size-based rotating file writer
// ---------------------------------------------------------------------------

/// A file writer that rotates the log file when its size exceeds `max_size`
/// bytes.
///
/// `tracing_appender` only supports time-based (daily/hourly/etc.) rotation.
/// aria2 exposes `--log-max-size` / `--log-max-files` for size-based rotation,
/// so we provide our own writer and feed it to `tracing_appender::non_blocking`
/// just like a `RollingFileAppender`.
///
/// Rotated files are named `<path>.1`, `<path>.2`, …, up to `max_files` (the
/// most recent rotation is always `.1`). On rotation:
///
/// 1. The active file handle is closed (required on Windows before rename).
/// 2. The oldest rotated file `<path>.<max_files>` is deleted.
/// 3. Every `<path>.<n>` is renamed to `<path>.<n+1>` for `n = max_files-1 … 1`.
/// 4. The active file is renamed to `<path>.1`.
/// 5. A fresh empty active file is opened and `current_size` reset to 0.
///
/// This mirrors `logrotate`'s size-based scheme and keeps at most `max_files`
/// rotated files alongside the single active file.
pub struct SizeRotatingWriter {
    /// `None` only transiently while rotating — the old handle is dropped
    /// before the file is renamed (Windows requires the handle closed).
    file: Option<File>,
    path: PathBuf,
    current_size: u64,
    max_size: u64,
    max_files: usize,
}

impl SizeRotatingWriter {
    /// Open (or create) the log file at `path` in append mode, recording its
    /// current size from the filesystem so rotation resumes correctly across
    /// restarts. `max_files` is clamped to a minimum of 1.
    pub fn new(path: &Path, max_size: u64, max_files: usize) -> io::Result<Self> {
        let file = OpenOptions::new().create(true).append(true).open(path)?;
        let current_size = file.metadata()?.len();
        Ok(Self {
            file: Some(file),
            path: path.to_path_buf(),
            current_size,
            max_size,
            max_files: max_files.max(1),
        })
    }

    /// Build the rotated-file path `<path>.<n>`.
    fn rotated_path(&self, n: usize) -> PathBuf {
        let mut s = self.path.as_os_str().to_os_string();
        s.push(format!(".{}", n));
        PathBuf::from(s)
    }

    /// Close the active file, shift rotated suffixes up by one (dropping the
    /// oldest), move the active file to `.1`, and open a fresh active file.
    fn rotate(&mut self) -> io::Result<()> {
        // Close the current handle so the file can be renamed on Windows.
        if let Some(mut f) = self.file.take() {
            let _ = f.flush();
            // `f` is dropped here, releasing the OS file handle.
        }

        // Drop the oldest rotated file that would fall outside the keep window.
        let _ = std::fs::remove_file(self.rotated_path(self.max_files));

        // Shift .(n) -> .(n+1) for n = max_files-1 .. 1. Missing files are
        // ignored (rename returns an error we discard).
        for n in (1..self.max_files).rev() {
            let from = self.rotated_path(n);
            let to = self.rotated_path(n + 1);
            let _ = std::fs::rename(&from, &to);
        }

        // The active file becomes the most-recent rotation (.1).
        let _ = std::fs::rename(&self.path, self.rotated_path(1));

        // Open a fresh, empty active file.
        let file = OpenOptions::new()
            .create(true)
            .write(true)
            .truncate(true)
            .open(&self.path)?;
        self.file = Some(file);
        self.current_size = 0;
        Ok(())
    }
}

impl Write for SizeRotatingWriter {
    fn write(&mut self, buf: &[u8]) -> io::Result<usize> {
        // Rotate *before* writing if this record would overflow the limit and
        // the current file is non-empty. The `current_size > 0` guard ensures a
        // single record larger than `max_size` still lands in a fresh file
        // rather than forcing an empty rotation on every call.
        if self.current_size > 0 && self.current_size + buf.len() as u64 > self.max_size {
            self.rotate()?;
        }
        let file = self
            .file
            .as_mut()
            .ok_or_else(|| io::Error::other("SizeRotatingWriter has no open file"))?;
        let n = file.write(buf)?;
        self.current_size += n as u64;
        Ok(n)
    }

    fn flush(&mut self) -> io::Result<()> {
        match self.file.as_mut() {
            Some(f) => f.flush(),
            None => Ok(()),
        }
    }
}

// ---------------------------------------------------------------------------
// Logging initialization
// ---------------------------------------------------------------------------

/// Build a `tracing_appender` daily-rotation file appender for `path`, keeping
/// at most `log_backup_count` rotated files. Used as the backward-compatible
/// fallback when size-based rotation is not requested (or fails to initialise).
fn build_daily_appender(
    p: &Path,
    log_backup_count: usize,
) -> tracing_appender::rolling::RollingFileAppender {
    let dir = p
        .parent()
        .map(|d| d.to_string_lossy().to_string())
        .unwrap_or_else(|| ".".to_string());
    let stem = p
        .file_name()
        .map(|n| n.to_string_lossy().to_string())
        .unwrap_or_else(|| "aria2.log".to_string());

    use tracing_appender::rolling::Rotation;
    tracing_appender::rolling::Builder::new()
        .rotation(Rotation::DAILY)
        .filename_prefix(&stem)
        .max_log_files(log_backup_count)
        .build(&dir)
        .unwrap_or_else(|_| tracing_appender::rolling::daily(&dir, &stem))
}

/// The level for everything, with the network libraries kept at warnings: at debug level `h2` writes a line for
/// every packet of an HTTP/2 download.
pub fn level_filter(level: Level) -> EnvFilter {
    let name = level.to_string().to_lowercase();
    let mut filter = EnvFilter::from_default_env().add_directive(level.into());
    for part in [
        format!("aria2={name}"),
        format!("aria2_core={name}"),
        "hyper=warn".to_string(),
        "reqwest=warn".to_string(),
        "h2=warn".to_string(),
    ] {
        filter = filter.add_directive(part.parse().unwrap());
    }
    filter
}

/// Closes admission and waits up to five seconds for the accepted lines to drain.
pub fn close() {
    let log = FILE_LOG.lock().unwrap().take();
    if let Some(log) = log {
        log.finish();
    }
}

static FILE_LOG: Mutex<Option<FileLog>> = Mutex::new(None);

#[derive(Clone)]
pub struct BackgroundWriter(Arc<Mutex<Option<mpsc::SyncSender<Vec<u8>>>>>);

impl Write for BackgroundWriter {
    fn write(&mut self, buf: &[u8]) -> io::Result<usize> {
        if let Some(sender) = self.0.lock().unwrap().as_ref() {
            // Like the original non-blocking appender, discard new lines when full.
            let _ = sender.try_send(buf.to_vec());
        }
        Ok(buf.len())
    }

    fn flush(&mut self) -> io::Result<()> { Ok(()) }
}

impl<'a> fmt::MakeWriter<'a> for BackgroundWriter {
    type Writer = Self;
    fn make_writer(&'a self) -> Self { self.clone() }
}

struct FileLog {
    writer: BackgroundWriter,
    drained: mpsc::Receiver<io::Result<()>>,
}

impl FileLog {
    fn finish(self) {
        self.writer.0.lock().unwrap().take();
        match self.drained.recv_timeout(Duration::from_secs(5)) {
            Ok(Ok(())) => (),
            Ok(Err(e)) => eprintln!("File logging failed: {e}"),
            Err(mpsc::RecvTimeoutError::Timeout) => eprintln!("File logging did not drain within five seconds; queued lines may be lost"),
            Err(mpsc::RecvTimeoutError::Disconnected) => eprintln!("File logging worker stopped unexpectedly"),
        }
    }
}

/// Pathweft (#469): a sign-in typed into an address (`https://name:password@host`) stays in memory; no line of the log keeps it.
fn without_sign_ins(line: &[u8]) -> std::borrow::Cow<'_, [u8]> {
    // Quotes and other punctuation may be part of a password; only these end the part of an address that can hold one.
    let ends = |b: &u8| b.is_ascii_whitespace() || b"/?#".contains(b);
    let (mut kept, mut from, mut at) = (Vec::new(), 0, 0);
    while let Some(found) = line[at..].windows(3).position(|w| w == b"://") {
        at += found + 3;
        let end = line[at..].iter().position(ends).map_or(line.len(), |n| at + n);
        if let Some(sign) = line[at..end].iter().rposition(|b| *b == b'@') {
            kept.extend_from_slice(&line[from..at]);
            from = at + sign + 1;
        }
    }
    if from == 0 {
        return line.into();
    }
    kept.extend_from_slice(&line[from..]);
    kept.into()
}

/// The engine never waits for disk writes. When 128,000 lines wait, further ones are dropped.
pub fn in_background(mut file: Box<dyn Write + Send>) -> BackgroundWriter {
    let (sender, receiver) = mpsc::sync_channel::<Vec<u8>>(128_000);
    let (ack, drained) = mpsc::channel();
    let writer = BackgroundWriter(Arc::new(Mutex::new(Some(sender))));
    std::thread::spawn(move || {
        let mut result = Ok(());
        for line in receiver {
            let written = file.write_all(&without_sign_ins(&line));
            result = result.and(written);
        }
        let result = result.and(file.flush());
        drop(file);
        let _ = ack.send(result);
    });
    let previous = FILE_LOG.lock().unwrap().replace(FileLog { writer: writer.clone(), drained });
    if let Some(previous) = previous {
        previous.finish();
    }
    writer
}

/// Initialize the logging subsystem with optional file output.
///
/// Sets up `tracing-subscriber` with console output and optionally writes to a
/// log file. When `log_max_size` is `Some(bytes)`, file output uses
/// [`SizeRotatingWriter`] (size-based rotation, keeping `log_max_files` rotated
/// copies, falling back to `log_backup_count` when `log_max_files` is `None`).
/// When `log_max_size` is `None`, the legacy daily time-based rotation is used
/// (controlled by `log_backup_count`).
#[allow(clippy::too_many_arguments)]
pub fn init_logging(
    log_level: &str,
    console_log_level: &str,
    log_file: Option<&str>,
    log_backup_count: usize,
    log_max_size: Option<u64>,
    log_max_files: Option<usize>,
) {
    let file_level = parse_log_level(log_level);
    let console_level = parse_log_level(console_log_level);

    let enable_file_logging = log_file.is_some_and(|f| f != "-");

    if enable_file_logging {
        let path = log_file.unwrap();
        let p = std::path::Path::new(path);

        // Size-based rotation when a max size is configured; otherwise fall
        // back to daily time-based rotation for backward compatibility.
        let file_writer: Box<dyn Write + Send> = match log_max_size {
            Some(max_size) => match SizeRotatingWriter::new(
                p,
                max_size,
                log_max_files.unwrap_or(log_backup_count),
            ) {
                Ok(writer) => Box::new(writer),
                Err(e) => {
                    eprintln!(
                        "[aria2] size-rotating log writer init failed ({e}); using daily rotation"
                    );
                    Box::new(build_daily_appender(p, log_backup_count))
                }
            },
            None => Box::new(build_daily_appender(p, log_backup_count)),
        };

        let file_filter = level_filter(file_level);

        let console_filter = level_filter(console_level);

        let console_layer = fmt::layer()
            .with_span_events(FmtSpan::CLOSE)
            .with_target(false)
            .with_writer(std::io::stderr)
            .with_filter(console_filter);

        let file_layer = fmt::Layer::new()
            .with_span_events(FmtSpan::CLOSE)
            .with_target(false)
            .with_ansi(false)
            .with_writer(in_background(file_writer))
            .with_filter(file_filter);

        let _ = tracing_subscriber::registry()
            .with(console_layer)
            .with(file_layer)
            .try_init();
    } else {
        let env_filter = level_filter(console_level);

        let _ = tracing_subscriber::registry()
            .with(env_filter)
            .with(
                fmt::layer()
                    .with_span_events(FmtSpan::CLOSE)
                    .with_target(false)
                    .with_writer(std::io::stderr),
            )
            .try_init();
    }

    tracing::info!("Log system initialization complete");
}

#[cfg(test)]
mod tests {
    use super::{SizeRotatingWriter, parse_log_level, without_sign_ins};
    use std::io::Write;
    use std::path::{Path, PathBuf};
    use tempfile::tempdir;
    use tracing::Level;

    /// Read a file as a string, returning an empty string if it does not exist.
    fn read_file(path: &Path) -> String {
        std::fs::read_to_string(path).unwrap_or_default()
    }

    /// Build the rotated-file path `<path>.<n>` (mirrors `SizeRotatingWriter`).
    fn rotated(path: &Path, n: usize) -> PathBuf {
        let mut s = path.as_os_str().to_os_string();
        s.push(format!(".{}", n));
        PathBuf::from(s)
    }

    #[test]
    fn no_line_keeps_a_sign_in() {
        let clean = |line: &str| String::from_utf8(without_sign_ins(line.as_bytes()).into_owned()).unwrap();
        assert_eq!(
            clean("GET https://me:p@ss@a.example/f?x=1 uris=[\"ftp://me@b.example\"] http://c.example/me@d\n"),
            "GET https://a.example/f?x=1 uris=[\"ftp://b.example\"] http://c.example/me@d\n"
        );
        assert_eq!(clean("from=http://http://me:pw@a.example"), "from=http://http://a.example");
        for typed in ["it's", "a\"b", "!$&'()*+,;=", "<x>`y`", "b\\c"] {
            assert_eq!(clean(&format!("[\"https://b.example\",\"https://me:{typed}@a.example/f\"]")), "[\"https://b.example\",\"https://a.example/f\"]");
        }
        assert_eq!(clean("mail me@a.example, no address"), "mail me@a.example, no address");
    }

    #[test]
    fn parse_log_level_recognizes_all_levels() {
        assert_eq!(parse_log_level("trace"), Level::TRACE);
        assert_eq!(parse_log_level("TRACE"), Level::TRACE);
        assert_eq!(parse_log_level("debug"), Level::DEBUG);
        assert_eq!(parse_log_level("info"), Level::INFO);
        assert_eq!(parse_log_level("notice"), Level::INFO);
        assert_eq!(parse_log_level("warn"), Level::WARN);
        assert_eq!(parse_log_level("error"), Level::ERROR);
        // Unknown levels fall back to INFO.
        assert_eq!(parse_log_level("bogus"), Level::INFO);
    }

    #[test]
    fn no_rotation_when_under_threshold() {
        let dir = tempdir().unwrap();
        let path = dir.path().join("app.log");
        {
            let mut w = SizeRotatingWriter::new(&path, 100, 3).unwrap();
            w.write_all(b"small record").unwrap();
            w.flush().unwrap();
        }
        assert_eq!(read_file(&path), "small record");
        // Nothing rotated yet.
        assert!(!rotated(&path, 1).exists());
    }

    #[test]
    fn rotate_when_exceeding_max_size() {
        let dir = tempdir().unwrap();
        let path = dir.path().join("app.log");
        {
            let mut w = SizeRotatingWriter::new(&path, 10, 3).unwrap();
            // 5 bytes: 0 + 5 = 5, not > 10, no rotation.
            w.write_all(b"first").unwrap();
            w.flush().unwrap();
            // 5 + 6 = 11 > 10 with non-empty file -> rotate, then write.
            w.write_all(b"second").unwrap();
            w.flush().unwrap();
        }
        // Active file holds the record written after rotation.
        assert_eq!(read_file(&path), "second");
        // The pre-rotation content moved to .1.
        assert_eq!(read_file(&rotated(&path, 1)), "first");
    }

    #[test]
    fn keeps_at_most_max_files_rotated_files() {
        let dir = tempdir().unwrap();
        let path = dir.path().join("app.log");
        {
            let mut w = SizeRotatingWriter::new(&path, 5, 3).unwrap();
            // Seed the active file with 4 bytes (4 <= 5, no rotation).
            w.write_all(b"seed").unwrap();
            w.flush().unwrap();
            // Each 6-byte record forces a rotation (current non-empty + overflow).
            for i in 0..5u8 {
                let rec = [b'A' + i; 6];
                w.write_all(&rec).unwrap();
                w.flush().unwrap();
            }
        }
        // max_files = 3: only .1, .2, .3 may exist.
        assert!(rotated(&path, 1).exists());
        assert!(rotated(&path, 2).exists());
        assert!(rotated(&path, 3).exists());
        assert!(!rotated(&path, 4).exists());
        // The active file holds the most recent record.
        assert_eq!(
            read_file(&path),
            String::from_utf8(vec![b'A' + 4; 6]).unwrap()
        );
    }

    #[test]
    fn append_to_existing_file_resumes_size() {
        let dir = tempdir().unwrap();
        let path = dir.path().join("app.log");
        // Pre-create a file with 8 bytes.
        std::fs::write(&path, b"12345678").unwrap();
        {
            let mut w = SizeRotatingWriter::new(&path, 10, 3).unwrap();
            // current_size is read from metadata (= 8). A 5-byte write would
            // reach 13 > 10, so rotation fires immediately, moving the existing
            // 8 bytes to .1 before writing the new record.
            w.write_all(b"abcde").unwrap();
            w.flush().unwrap();
        }
        assert_eq!(read_file(&path), "abcde");
        assert_eq!(read_file(&rotated(&path, 1)), "12345678");
    }
}
