//! AMB-34: what the engine did and when, one JSON line for each event, in a few files of limited size. It never gets pictures,
//! window titles, addresses or keys: whoever writes an event sees to that.
use serde_json::{json, Value};
use std::{
    fs::{self, File, OpenOptions},
    io::{self, Write},
    os::windows::fs::OpenOptionsExt,
    path::PathBuf,
    sync::{Mutex, PoisonError},
    time::{Instant, SystemTime, UNIX_EPOCH},
};
use windows_sys::Win32::{
    Security::Cryptography::{BCryptGenRandom, BCRYPT_USE_SYSTEM_PREFERRED_RNG},
    Storage::FileSystem::{FILE_FLAG_WRITE_THROUGH, FILE_SHARE_DELETE, FILE_SHARE_READ},
    System::Threading::GetCurrentThreadId,
};

extern "system" {
    fn GetTickCount64() -> u64;
}

pub struct Log {
    began: Instant,
    session: String,
    inner: Mutex<Inner>,
}

#[derive(Default)]
struct Inner {
    /// `None`: nothing is written.
    path: Option<PathBuf>,
    most: u64,
    files: u32,
    file: Option<(File, u64)>,
    count: u64,
    error: Option<String>,
}

impl Log {
    pub fn new(path: PathBuf) -> Self {
        Self::with(path, 4 << 20, 8)
    }

    fn with(path: PathBuf, most: u64, files: u32) -> Self {
        Self { began: Instant::now(), session: session_id(), inner: Mutex::new(Inner { path: Some(path), most, files, ..Inner::default() }) }
    }

    pub fn none() -> Self {
        Self { began: Instant::now(), session: String::new(), inner: Mutex::default() }
    }

    pub fn error(&self) -> Option<String> {
        self.inner.lock().unwrap_or_else(PoisonError::into_inner).error.clone()
    }

    /// A log that cannot be written keeps nobody from his work; the reason is kept for the status.
    pub fn write(&self, event: &str, data: Value) {
        let mut inner = self.inner.lock().unwrap_or_else(PoisonError::into_inner);
        if inner.path.is_none() {
            return;
        }
        inner.count += 1;
        // SAFETY: plain OS queries with no pointers
        let (tid, uptime_ms) = unsafe { (GetCurrentThreadId(), GetTickCount64()) };
        let line = json!({
            "utc": utc(SystemTime::now()),
            "elapsed_ms": self.began.elapsed().as_millis() as u64,
            "pid": std::process::id(),
            "tid": tid,
            "uptime_ms": uptime_ms,
            "session": self.session,
            "sequence": inner.count,
            "build": env!("CARGO_PKG_VERSION"),
            "event": event,
            "data": data,
        });
        let done = inner.append(format!("{line}\n").as_bytes());
        inner.error = done.err().map(|e| e.to_string());
        if inner.error.is_some() {
            inner.file = None; // opened again for the next event
        }
    }
}

impl Inner {
    fn open(&self) -> io::Result<(File, u64)> {
        let path = self.path.as_ref().ok_or(io::ErrorKind::NotFound)?;
        if let Some(folder) = path.parent() {
            fs::create_dir_all(folder)?;
        }
        let mut how = OpenOptions::new();
        how.append(true).create(true).share_mode(FILE_SHARE_READ | FILE_SHARE_DELETE).custom_flags(FILE_FLAG_WRITE_THROUGH);
        let file = how.open(path)?;
        let size = file.metadata()?.len();
        Ok((file, size))
    }

    fn append(&mut self, line: &[u8]) -> io::Result<()> {
        let (mut file, mut size) = match self.file.take() {
            Some(open) => open,
            None => self.open()?,
        };
        if size > 0 && size + line.len() as u64 > self.most {
            drop(file);
            self.turn()?;
            (file, size) = self.open()?;
        }
        file.write_all(line)?;
        self.file = Some((file, size + line.len() as u64));
        Ok(())
    }

    /// `x` becomes `x.1`, that `x.2` and so on; the oldest goes.
    fn turn(&self) -> io::Result<()> {
        let path = self.path.as_ref().ok_or(io::ErrorKind::NotFound)?;
        let numbered = |n: u32| match n {
            0 => path.clone(),
            n => PathBuf::from(format!("{}.{n}", path.display())),
        };
        for n in (1..self.files).rev() {
            match fs::rename(numbered(n - 1), numbered(n)) {
                Err(e) if e.kind() != io::ErrorKind::NotFound => return Err(e),
                _ => {}
            }
        }
        Ok(())
    }
}

/// Random session mark for correlating lines from one run.
fn session_id() -> String {
    let mut bytes = [0u8; 16];
    // SAFETY: the size matches the array
    let status = unsafe { BCryptGenRandom(std::ptr::null_mut(), bytes.as_mut_ptr(), bytes.len() as u32, BCRYPT_USE_SYSTEM_PREFERRED_RNG) };
    if status == 0 {
        return bytes.iter().map(|b| format!("{b:02x}")).collect();
    }
    let since = SystemTime::now().duration_since(UNIX_EPOCH).unwrap_or_default().as_nanos();
    format!("{:08x}{:024x}", std::process::id(), since)
}

/// Like 2026-01-31T09:05:00.123Z.
pub(crate) fn utc(at: SystemTime) -> String {
    let since = at.duration_since(UNIX_EPOCH).unwrap_or_default();
    let (days, second) = ((since.as_secs() / 86400) as i64, since.as_secs() % 86400);
    // after Howard Hinnant, http://howardhinnant.github.io/date_algorithms.html (civil_from_days)
    let z = days + 719_468;
    let (era, of_era) = (z / 146_097, z % 146_097);
    let year_of_era = (of_era - of_era / 1460 + of_era / 36_524 - of_era / 146_096) / 365;
    let of_year = of_era - (365 * year_of_era + year_of_era / 4 - year_of_era / 100);
    let shifted = (5 * of_year + 2) / 153;
    let (day, month) = (of_year - (153 * shifted + 2) / 5 + 1, if shifted < 10 { shifted + 3 } else { shifted - 9 });
    let year = year_of_era + era * 400 + i64::from(month <= 2);
    let (hour, minute, second, ms) = (second / 3600, second / 60 % 60, second % 60, since.subsec_millis());
    format!("{year:04}-{month:02}-{day:02}T{hour:02}:{minute:02}:{second:02}.{ms:03}Z")
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::time::Duration;

    #[test]
    fn times_are_told_in_utc() {
        let at = |s: u64, ms: u64| utc(UNIX_EPOCH + Duration::from_millis(s * 1000 + ms));
        assert_eq!(at(0, 0), "1970-01-01T00:00:00.000Z");
        assert_eq!(at(951_782_399, 7), "2000-02-28T23:59:59.007Z");
        assert_eq!(at(951_782_400, 0), "2000-02-29T00:00:00.000Z");
        assert_eq!(at(1_767_225_599, 999), "2025-12-31T23:59:59.999Z");
        assert_eq!(at(1_767_225_600, 0), "2026-01-01T00:00:00.000Z");
    }

    #[test]
    fn the_log_keeps_a_few_files_of_limited_size() {
        let folder = std::env::temp_dir().join(format!("pathweft-lights-log-{}", std::process::id()));
        let path = folder.join("inside").join("events.jsonl");
        {
            let log = Log::with(path.clone(), 600, 3);
            for n in 0..40 {
                log.write("test", json!({ "n": n }));
            }
            assert_eq!(log.error(), None);
        }
        // another start goes on in the same file
        let log = Log::with(path.clone(), 600, 3);
        log.write("last", json!({}));
        let mut names: Vec<_> = fs::read_dir(path.parent().unwrap()).unwrap().map(|f| f.unwrap()).collect();
        names.sort_by_key(|f| f.file_name());
        assert_eq!(names.len(), 3);
        // the folder tells an old size of a file that is still open, so each file is asked
        assert!(names.iter().all(|f| (1..=600).contains(&fs::metadata(f.path()).unwrap().len())));
        let text = fs::read_to_string(&path).unwrap();
        let last: Value = serde_json::from_str(text.lines().last().unwrap()).unwrap();
        assert_eq!((last["event"].as_str(), last["sequence"].as_u64()), (Some("last"), Some(1)));
        drop(log);
        fs::remove_dir_all(&folder).unwrap();
    }

    #[test]
    fn a_log_that_cannot_be_written_says_so_and_goes_on() {
        let folder = std::env::temp_dir().join(format!("pathweft-lights-log-refused-{}", std::process::id()));
        let path = folder.join("events.jsonl");
        fs::create_dir_all(&path).unwrap();
        let log = Log::new(path.clone());
        log.write("one", json!({}));
        assert!(log.error().is_some());
        fs::remove_dir(&path).unwrap();
        log.write("two", json!({}));
        assert_eq!(log.error(), None);
        drop(log);
        fs::remove_dir_all(&folder).unwrap();
        Log::none().write("nowhere", json!({}));
    }
}
