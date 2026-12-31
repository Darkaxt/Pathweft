//! Pathweft #971: the writer itself leaves the evidence of which files a download has written. Its handles move neither the write time
//! nor the change time of a file, and nobody else can write while one is open: a file with other times or another number is somebody
//! else's, also after a kill in the middle of a write.

use std::collections::{BTreeMap, BTreeSet, HashMap};
use std::fs::{File, OpenOptions};
use std::io::{self, ErrorKind};
use std::ops::Deref;
use std::path::Path;
#[cfg(windows)]
use std::sync::TryLockError;
use std::sync::{Arc, LazyLock, Mutex, MutexGuard, PoisonError};

use serde::{Deserialize, Serialize};

fn lock<T>(mutex: &Mutex<T>) -> MutexGuard<'_, T> {
    mutex.lock().unwrap_or_else(PoisonError::into_inner)
}

/// What is kept of a place. Only whether two are the same is ever asked, and a torrent can have many thousand files.
pub(crate) fn key_of(path: &Path) -> u64 {
    let text = path.to_string_lossy().replace('/', "\\").to_lowercase();
    text.bytes().fold(0xcbf2_9ce4_8422_2325, |hash, byte| {
        (hash ^ u64::from(byte)).wrapping_mul(0x0100_0000_01b3)
    })
}

/// Which file it is, and its times as its writer left them.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
pub(crate) struct Mark {
    /// Volume and number.
    id: (u32, u32, u32),
    written: i64,
    changed: i64,
}

impl Mark {
    /// For the state of a torrent.
    pub(crate) fn numbers(&self) -> [u64; 5] {
        let (volume, high, low) = self.id;
        [volume.into(), high.into(), low.into(), self.written as u64, self.changed as u64]
    }

    pub(crate) fn from_numbers([volume, high, low, written, changed]: [u64; 5]) -> Self {
        Self { id: (volume as u32, high as u32, low as u32), written: written as i64, changed: changed as i64 }
    }

    /// It asks for the attributes only: to open the file for reading would wait for a program that holds it.
    pub(crate) fn at(path: &Path) -> Option<Self> {
        let mut look = OpenOptions::new();
        look.read(true);
        #[cfg(windows)]
        std::os::windows::fs::OpenOptionsExt::access_mode(&mut look, 0x80);
        let file = look.open(path).ok()?;
        file.metadata().ok().filter(std::fs::Metadata::is_file)?;
        Self::of(&file).ok()
    }

    #[cfg(windows)]
    pub(crate) fn of(file: &File) -> io::Result<Self> {
        use std::os::windows::io::AsRawHandle;
        use windows_sys::Win32::Storage::FileSystem::{BY_HANDLE_FILE_INFORMATION, GetFileInformationByHandle};
        let mut info = BY_HANDLE_FILE_INFORMATION::default();
        // SAFETY: the file is open and `info` outlives the call.
        if unsafe { GetFileInformationByHandle(file.as_raw_handle(), &mut info) } == 0 {
            return Err(io::Error::last_os_error());
        }
        let times = windows::times(file)?;
        Ok(Self {
            id: (info.dwVolumeSerialNumber, info.nFileIndexHigh, info.nFileIndexLow),
            written: times.LastWriteTime,
            changed: times.ChangeTime,
        })
    }

    #[cfg(not(windows))]
    pub(crate) fn of(file: &File) -> io::Result<Self> {
        let written = file.metadata()?.modified()?.duration_since(std::time::UNIX_EPOCH);
        let written = written.map_or(0, |since| since.as_nanos() as i64);
        Ok(Self { id: (0, 0, 0), written, changed: 0 })
    }
}

#[cfg(windows)]
mod windows {
    use std::fs::File;
    use std::io;
    use std::os::windows::io::AsRawHandle;

    use windows_sys::Win32::Storage::FileSystem::{
        FILE_BASIC_INFO, FILE_DISPOSITION_INFO, FILE_INFO_BY_HANDLE_CLASS, FileBasicInfo, FileDispositionInfo,
        GetFileInformationByHandleEx, SetFileInformationByHandle,
    };

    pub(super) fn times(file: &File) -> io::Result<FILE_BASIC_INFO> {
        let mut info = FILE_BASIC_INFO::default();
        let size = size_of::<FILE_BASIC_INFO>() as u32;
        // SAFETY: the file is open and `info` has the size that is told.
        let done = unsafe {
            GetFileInformationByHandleEx(file.as_raw_handle(), FileBasicInfo, (&raw mut info).cast(), size)
        };
        if done == 0 { Err(io::Error::last_os_error()) } else { Ok(info) }
    }

    fn set<T>(file: &File, class: FILE_INFO_BY_HANDLE_CLASS, info: &T) -> io::Result<()> {
        // SAFETY: the file is open and `info` is what this class takes.
        let done = unsafe {
            SetFileInformationByHandle(
                file.as_raw_handle(),
                class,
                std::ptr::from_ref(info).cast(),
                size_of::<T>() as u32,
            )
        };
        if done == 0 { Err(io::Error::last_os_error()) } else { Ok(()) }
    }

    /// 0 leaves a time as it is, -1 keeps it from moving by what this handle does from now on.
    pub(super) fn set_times(file: &File, written: i64, changed: i64) -> io::Result<()> {
        let info = FILE_BASIC_INFO { LastWriteTime: written, ChangeTime: changed, ..FILE_BASIC_INFO::default() };
        set(file, FileBasicInfo, &info)
    }

    pub(super) fn delete(file: &File) -> io::Result<()> {
        set(file, FileDispositionInfo, &FILE_DISPOSITION_INFO { DeleteFile: true })
    }
}

/// What this handle writes moves no time of the file. A drive that does not know this shows it when the file is closed.
pub(crate) fn freeze(file: &File) {
    #[cfg(windows)]
    if let Err(error) = windows::set_times(file, -1, -1) {
        tracing::debug!(%error, "This drive keeps the times of a file itself");
    }
    #[cfg(not(windows))]
    let _ = file;
}

/// Nobody else can write to the file, replace or delete it until it is closed.
fn alone(options: &mut OpenOptions) -> &mut OpenOptions {
    #[cfg(windows)]
    std::os::windows::fs::OpenOptionsExt::share_mode(options, 1);
    options
}

#[derive(Debug, Default)]
struct Handle {
    file: Option<Arc<File>>,
    users: usize,
}

#[derive(Debug, Default)]
struct Entry {
    /// Locked while the file is opened, which can take long.
    handle: Mutex<Handle>,
    /// Never locked for longer than to copy it.
    mark: Mutex<Option<Mark>>,
}

/// The files that one download has written, by their places.
#[derive(Debug, Default)]
pub(crate) struct OwnFiles {
    entries: Mutex<HashMap<u64, Arc<Entry>>>,
    /// Where a writer found another file.
    lost: Mutex<BTreeSet<u64>>,
}

/// Whose files the places are that running torrents have reserved.
static GUARDED: LazyLock<Mutex<HashMap<u64, Arc<OwnFiles>>>> = LazyLock::new(Mutex::default);

fn another() -> io::Error {
    io::Error::new(ErrorKind::AlreadyExists, "another file is there")
}

impl OwnFiles {
    /// From now on every writer that opens this place asks for the evidence.
    pub(crate) fn guard(self: &Arc<Self>, path: &Path) {
        lock(&GUARDED).insert(key_of(path), Arc::clone(self));
    }

    pub(crate) fn unguard(self: &Arc<Self>, path: &Path) {
        let mut guarded = lock(&GUARDED);
        let key = key_of(path);
        if guarded.get(&key).is_some_and(|own| Arc::ptr_eq(own, self)) {
            guarded.remove(&key);
        }
    }

    fn entry(&self, key: u64) -> Arc<Entry> {
        Arc::clone(lock(&self.entries).entry(key).or_default())
    }

    fn known(&self, path: &Path) -> Option<Mark> {
        let entry = lock(&self.entries).get(&key_of(path)).cloned()?;
        *lock(&entry.mark)
    }

    /// Whether the file at this place is the one that was written, and nobody has touched it since.
    pub(crate) fn is_own(&self, path: &Path) -> bool {
        self.own_mark(path).is_some()
    }

    /// The same, with the evidence that was compared.
    pub(crate) fn own_mark(&self, path: &Path) -> Option<Mark> {
        self.known(path).filter(|mark| Mark::at(path) == Some(*mark))
    }

    /// `marks`: from the state beside the torrent, which can be newer than the session, or be left without one. True when the file is
    /// still as its writer left it.
    pub(crate) fn recall(&self, path: &Path, marks: &BTreeMap<u64, Mark>) -> bool {
        let Some(mark) = marks.get(&key_of(path)) else { return false };
        let is_own = Mark::at(path) == Some(*mark);
        if is_own {
            *lock(&self.entry(key_of(path)).mark) = Some(*mark);
        }
        is_own
    }

    fn open(&self, path: &Path) -> io::Result<OwnFile> {
        let entry = self.entry(key_of(path));
        let mut handle = lock(&entry.handle);
        let file = match &handle.file {
            Some(file) => Arc::clone(file),
            None => {
                let file = Arc::new(self.open_or_make(path, &entry)?);
                handle.file = Some(Arc::clone(&file));
                file
            }
        };
        handle.users += 1;
        drop(handle);
        Ok(OwnFile { file: Some(file), entry: Some(entry) })
    }

    fn open_or_make(&self, path: &Path, entry: &Entry) -> io::Result<File> {
        let left = *lock(&entry.mark);
        if let Some(left) = left {
            match alone(OpenOptions::new().read(true).write(true)).open(path) {
                Ok(file) if Mark::of(&file)? == left => {
                    freeze(&file);
                    return Ok(file);
                }
                Ok(_) => return Err(self.lose(path)),
                Err(error) if error.kind() != ErrorKind::NotFound => return Err(error),
                Err(_) => {}
            }
        }
        match alone(OpenOptions::new().read(true).write(true).create_new(true)).open(path) {
            Ok(file) => {
                *lock(&entry.mark) = Some(Mark::of(&file)?);
                freeze(&file);
                Ok(file)
            }
            Err(_) if path.is_file() => Err(self.lose(path)),
            // A folder, or a drive that does not answer.
            Err(error) => Err(io::Error::other(error)),
        }
    }

    fn lose(&self, path: &Path) -> io::Error {
        lock(&self.lost).insert(key_of(path));
        another()
    }

    /// The places where a writer has found another file since the last call.
    pub(crate) fn take_lost(&self) -> BTreeSet<u64> {
        std::mem::take(&mut lock(&self.lost))
    }

    /// Somebody has allowed to write into the file that is there.
    pub(crate) fn accept(&self, path: &Path) -> io::Result<()> {
        let entry = self.entry(key_of(path));
        let _handle = lock(&entry.handle);
        let mark = Mark::of(&alone(OpenOptions::new().read(true).write(true)).open(path)?)?;
        *lock(&entry.mark) = Some(mark);
        Ok(())
    }

    /// Somebody has allowed to replace the file that is there.
    pub(crate) fn make_room(&self, path: &Path) -> io::Result<()> {
        let entry = self.entry(key_of(path));
        let _handle = lock(&entry.handle);
        std::fs::remove_file(path)
    }

    /// The file is complete: it gets the time of this moment.
    pub(crate) fn finish(&self, path: &Path) -> io::Result<()> {
        if self.known(path).is_none() || !path.is_file() {
            return Ok(());
        }
        let file = self.open(path)?;
        #[cfg(windows)]
        {
            const FROM_1601_TO_1970: u64 = 11_644_473_600;
            let now = std::time::SystemTime::now().duration_since(std::time::UNIX_EPOCH).unwrap_or_default();
            let now = (now.as_secs() + FROM_1601_TO_1970) * 10_000_000 + u64::from(now.subsec_nanos() / 100);
            windows::set_times(&file, now as i64, 0)?;
            freeze(&file);
        }
        #[cfg(not(windows))]
        file.set_modified(std::time::SystemTime::now())?;
        if let Some(entry) = &file.entry {
            *lock(&entry.mark) = Some(Mark::of(&file)?);
        }
        Ok(())
    }

    /// Deletes the file when it is still the one that was written. False: it is another one, and stays.
    pub(crate) fn delete(&self, path: &Path) -> io::Result<bool> {
        let entry = self.entry(key_of(path));
        let handle = lock(&entry.handle);
        let Some(left) = *lock(&entry.mark) else { return Ok(false) };
        if handle.file.is_some() {
            return Err(io::Error::new(ErrorKind::ResourceBusy, "the file is still being written"));
        }
        let mut options = OpenOptions::new();
        options.read(true);
        // DELETE and the right to look at the attributes.
        #[cfg(windows)]
        std::os::windows::fs::OpenOptionsExt::access_mode(&mut options, 0x0001_0080);
        let file = alone(&mut options).open(path)?;
        if Mark::of(&file)? != left {
            return Ok(false);
        }
        #[cfg(windows)]
        windows::delete(&file)?;
        #[cfg(not(windows))]
        std::fs::remove_file(path)?;
        *lock(&entry.mark) = None;
        Ok(true)
    }

    /// For the session. It looks at no file.
    pub(crate) fn marks(&self) -> BTreeMap<u64, Mark> {
        let entries: Vec<_> = lock(&self.entries).iter().map(|(key, entry)| (*key, Arc::clone(entry))).collect();
        entries.into_iter().filter_map(|(key, entry)| Some((key, (*lock(&entry.mark))?))).collect()
    }

    pub(crate) fn with_marks(marks: BTreeMap<u64, Mark>) -> Self {
        let entry = |mark| Arc::new(Entry { mark: Mutex::new(Some(mark)), ..Entry::default() });
        let entries = marks.into_iter().map(|(key, mark)| (key, entry(mark))).collect();
        Self { entries: Mutex::new(entries), ..Self::default() }
    }
}

/// A file that is open for writing. Of one with evidence there is a single handle, whoever writes.
#[derive(Debug)]
pub(crate) struct OwnFile {
    /// None only while it is dropped.
    file: Option<Arc<File>>,
    entry: Option<Arc<Entry>>,
}

impl Deref for OwnFile {
    type Target = File;

    fn deref(&self) -> &File {
        self.file.as_deref().expect("it is open until it is dropped")
    }
}

impl Drop for OwnFile {
    fn drop(&mut self) {
        let Some(entry) = self.entry.take() else { return };
        let mut handle = lock(&entry.handle);
        handle.users -= 1;
        if handle.users == 0 {
            // Nobody else could write until now: when a time has moved all the same, the drive did it.
            if let Some(mark) = self.file.as_deref().and_then(|file| Mark::of(file).ok()) {
                *lock(&entry.mark) = Some(mark);
            }
            self.file = None;
            handle.file = None;
        }
    }
}

/// Opens the file for writing, or makes it. At a place that a torrent has reserved only its own file is opened.
pub(crate) fn open_for_writing(path: &Path) -> io::Result<OwnFile> {
    let own = lock(&GUARDED).get(&key_of(path)).cloned();
    match own {
        Some(own) => own.open(path),
        None => {
            let file = OpenOptions::new().create(true).truncate(false).read(true).write(true).open(path)?;
            Ok(OwnFile { file: Some(Arc::new(file)), entry: None })
        }
    }
}

/// `work` has the file to itself for a moment (#1007): a writer of the torrent that comes meanwhile waits instead of failing. It does not
/// itself wait for one that is just opening the file, as that can take long.
#[cfg(windows)]
pub(crate) fn while_nobody_opens<T>(path: &Path, work: impl FnOnce() -> io::Result<T>) -> io::Result<T> {
    let own = lock(&GUARDED).get(&key_of(path)).cloned();
    let entry = own.map(|own| own.entry(key_of(path)));
    let _handle = match entry.as_ref().map(|entry| entry.handle.try_lock()) {
        Some(Err(TryLockError::WouldBlock)) => return Err(ErrorKind::ResourceBusy.into()),
        Some(Err(TryLockError::Poisoned(handle))) => Some(handle.into_inner()),
        Some(Ok(handle)) => Some(handle),
        None => None,
    };
    work()
}

#[cfg(all(test, windows))]
#[path = "own_files_tests.rs"]
mod tests;
