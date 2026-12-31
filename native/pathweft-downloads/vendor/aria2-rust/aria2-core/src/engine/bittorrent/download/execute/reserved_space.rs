//! Files of a torrent that nobody chose take only the space of what was written to them (#855).
//!
//! Versions before 1.1.297 reserved the full size of every file. That space is given back without changing a byte: a
//! block is read as zeros and released through one handle that lets nobody else write (#1007), and only in a file that
//! - belongs to a torrent whose own control file was there when it started,
//! - is not chosen, has exactly the length it has in the torrent and is a plain file under one name,
//! - waits for no piece that it shares with a chosen file,
//! - has no control file of its own and is used by no other running download,
//! - holds nothing but zeros outside the pieces that are checked, begun or chosen,
//! - is still the file that was read, and that nobody has open to write.
//!
//! What is free is told at the start. A piece in it that was checked, begun or chosen since then is safe: with another byte
//! than zero in the block it ends the work on this file, and a block of zeros reads the same after it was released.
//!
//! Each such file is read by one thread with the lowest priority for the disk: once up to its first other byte, so that
//! nothing is released of a file with data, and again block by block. A file that was given back is sparse, so the next
//! start does not read it again.

use std::fs::{File, OpenOptions};
use std::io::{self, Read, Seek, SeekFrom};
use std::ops::Range;
use std::os::windows::{fs::OpenOptionsExt, io::AsRawHandle};
use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicUsize, Ordering};
use std::sync::{Arc, LazyLock, Mutex, MutexGuard, PoisonError, RwLock, Weak, mpsc};

use windows_sys::Win32::Storage::FileSystem::{
    FILE_FLAG_OPEN_REPARSE_POINT, FILE_FLAG_SEQUENTIAL_SCAN, FILE_SHARE_READ,
};
use windows_sys::Win32::System::Threading::{
    GetCurrentThread, SetThreadPriority, THREAD_MODE_BACKGROUND_BEGIN,
};

use crate::engine::active_output_registry::{OutputPathReservation, global_registry};
use crate::engine::bittorrent::download::command::BtDownloadCommand;
use crate::engine::bittorrent::piece::selector::allowed_piece_indices;
use crate::filesystem::control_file::ControlFile;
use crate::filesystem::own_files;
use crate::filesystem::sparse_file::{self, FileState};
use crate::request::request_group::{DownloadStatus, RequestGroup};
use crate::util::rwlock_ext::RwLockRecover;

/// NTFS gives back space in parts of this size.
const LEAST: u64 = 64 * 1024;
/// Others wait no longer than for a block of this size.
const AT_ONCE: u64 = 1024 * 1024;

struct ReservedFile {
    /// Its place in the list of files of the download.
    entry: usize,
    path: PathBuf,
    length: u64,
    /// What no checked, begun or chosen piece covers.
    free: Vec<Range<u64>>,
}

impl ReservedFile {
    /// They end at multiples of their size: space is given back only for whole parts of the file.
    fn blocks(&self) -> impl Iterator<Item = Range<u64>> + '_ {
        self.free.iter().flat_map(|range| {
            let mut from = range.start;
            std::iter::from_fn(move || {
                let block = from..range.end.min((from / AT_ONCE + 1) * AT_ONCE);
                from = block.end;
                (!block.is_empty()).then_some(block)
            })
        })
    }
}

/// A file that was read as zeros.
struct Zeros {
    /// Volume and number.
    id: (u32, u32, u32),
    reader: File,
    buffer: Vec<u8>,
}

fn holds_zeros(file: &mut File, block: &Range<u64>, buffer: &mut [u8]) -> io::Result<bool> {
    let part = &mut buffer[..(block.end - block.start) as usize];
    file.seek(SeekFrom::Start(block.start))?;
    file.read_exact(part)?;
    Ok(part.iter().all(|&byte| byte == 0))
}

struct Job {
    group: Arc<RwLock<RequestGroup>>,
    /// Gone when the run of the torrent is over.
    run: Weak<OutputPathReservation>,
    files: Vec<ReservedFile>,
}

static QUEUE: LazyLock<Option<mpsc::Sender<Job>>> = LazyLock::new(|| {
    let (sender, jobs) = mpsc::channel::<Job>();
    std::thread::Builder::new()
        .name("reserved-space".into())
        .spawn(move || {
            // SAFETY: it changes only this thread, whose handle is always valid.
            unsafe { SetThreadPriority(GetCurrentThread(), THREAD_MODE_BACKGROUND_BEGIN) };
            for job in jobs {
                job.give_back();
            }
        })
        .ok()
        .map(|_| sender)
});

static RELEASING: Mutex<()> = Mutex::new(());
static WAITING: AtomicUsize = AtomicUsize::new(0);

/// While this is held no file is being given back: a run that starts does not find one closed to it.
pub(super) fn nothing_is_released() -> MutexGuard<'static, ()> {
    WAITING.fetch_add(1, Ordering::SeqCst);
    let alone = RELEASING.lock().unwrap_or_else(PoisonError::into_inner);
    WAITING.fetch_sub(1, Ordering::SeqCst);
    alone
}

/// The lock is not fair: without this a start could wait for all blocks of a file instead of one.
fn after_those_who_wait() -> MutexGuard<'static, ()> {
    while WAITING.load(Ordering::SeqCst) > 0 {
        std::thread::yield_now();
    }
    RELEASING.lock().unwrap_or_else(PoisonError::into_inner)
}

impl BtDownloadCommand {
    /// At the start, and when all chosen pieces are there for the files that waited for a shared piece.
    pub(super) fn give_back_reserved_space(&self) {
        let files = self.reserved_files().unwrap_or_default();
        if files.is_empty() {
            return;
        }
        if let (Some(queue), Some(run)) = (&*QUEUE, &self.output_path_reservation) {
            // It fails only without the thread, and then nothing is given back.
            let _ = queue.send(Job {
                group: Arc::clone(&self.group),
                run: Arc::downgrade(run),
                files,
            });
        }
    }

    fn reserved_files(&self) -> Option<Vec<ReservedFile>> {
        let layout = self.multi_file_layout.as_ref()?;
        let checkpoint = self.checkpoint.as_ref().filter(|c| c.was_there())?;
        let group = self.group.recover();
        let (checked, context) = (group.get_bt_bitfield()?, group.get_download_context()?);
        let piece_length = u64::from(layout.piece_length());
        let pieces = layout.total_pieces();
        let chosen = allowed_piece_indices(&context, piece_length, pieces)?;

        let mut keep = (0..pieces as usize)
            .map(|p| {
                checked
                    .get(p / 8)
                    .is_some_and(|b| b & (0x80 >> (p % 8)) != 0)
            })
            .collect::<Vec<_>>();
        let mut awaited = vec![false; keep.len()];
        for piece in chosen.into_iter().map(|piece| piece as usize) {
            awaited[piece] = !keep[piece];
            keep[piece] = true;
        }
        for piece in checkpoint.in_flight_pieces() {
            if let Some(kept) = keep.get_mut(piece.index as usize) {
                *kept = true;
            }
        }

        let files = (0..layout.num_files()).filter_map(|index| {
            let file = layout.get_file_info(index)?;
            let entry = context.get_file_entries().get(index)?;
            if entry.is_requested() {
                return None;
            }
            let path = PathBuf::from(entry.effective_path());
            let own = file.start_piece as usize..=file.end_piece as usize;
            if file.length < LEAST || awaited.get(own.clone())?.contains(&true) {
                return None;
            }
            let start =
                u64::from(file.start_piece) * piece_length + u64::from(file.start_offset_in_piece);
            let mut free = Vec::<Range<u64>>::new();
            for piece in own.filter(|&piece| !keep[piece]) {
                let from = (piece as u64 * piece_length).saturating_sub(start);
                let to = ((piece as u64 + 1) * piece_length - start).min(file.length);
                match free.last_mut() {
                    Some(last) if last.end == from => last.end = to,
                    _ => free.push(from..to),
                }
            }
            free.retain(|range| range.end - range.start >= LEAST);
            (!free.is_empty()).then(|| ReservedFile {
                entry: index,
                path,
                length: file.length,
                free,
            })
        });
        Some(files.collect())
    }
}

impl Job {
    fn give_back(&self) {
        for file in &self.files {
            let released = self.unused(file).and_then(|zeros| match zeros {
                Some(mut zeros) => self.release(file, &mut zeros),
                None => Ok(false),
            });
            match released {
                Ok(true) => {
                    let bytes = file.free.iter().map(|r| r.end - r.start).sum::<u64>();
                    tracing::info!(path = %file.path.display(), bytes, "Gave back the space reserved for a file that is not chosen");
                }
                Ok(false) => {}
                Err(error) if error.kind() == io::ErrorKind::NotFound => {}
                Err(error) => {
                    tracing::debug!(path = %file.path.display(), %error, "Gave back no more of a file that is not chosen");
                }
            }
        }
    }

    /// The download goes on or is complete, and the file is still not chosen.
    fn applies_to(&self, file: &ReservedFile) -> bool {
        let group = self.group.recover();
        matches!(
            group.status(),
            DownloadStatus::Active | DownloadStatus::Complete
        ) && group.get_download_context().is_some_and(|context| {
            context
                .get_file_entries()
                .get(file.entry)
                .is_some_and(|entry| {
                    !entry.is_requested() && Path::new(&entry.effective_path()) == file.path
                })
        })
    }

    /// A file that holds only zeros where nothing was checked, begun or chosen.
    fn unused(&self, file: &ReservedFile) -> io::Result<Option<Zeros>> {
        if !self.applies_to(file) || ControlFile::control_path_for(&file.path).exists() {
            return Ok(None);
        }
        let mut reader = OpenOptions::new()
            .read(true)
            .custom_flags(FILE_FLAG_OPEN_REPARSE_POINT | FILE_FLAG_SEQUENTIAL_SCAN)
            .open(&file.path)?;
        let state = FileState::of(&reader)?;
        if !state.is_plain(file.length) || !sparse_file::is_supported(&reader) {
            return Ok(None);
        }
        let mut buffer = vec![0; AT_ONCE as usize];
        for block in file.blocks() {
            if !holds_zeros(&mut reader, &block, &mut buffer)? || !self.applies_to(file) {
                return Ok(None);
            }
        }
        Ok(Some(Zeros {
            id: state.id(),
            reader,
            buffer,
        }))
    }

    /// False when it stopped before the end.
    fn release(&self, file: &ReservedFile, zeros: &mut Zeros) -> io::Result<bool> {
        for block in file.blocks() {
            if !self.release_block(file, zeros, &block)? {
                return Ok(false);
            }
        }
        Ok(true)
    }

    fn release_block(
        &self,
        file: &ReservedFile,
        zeros: &mut Zeros,
        block: &Range<u64>,
    ) -> io::Result<bool> {
        // Whoever waits for the lock does not wait for the drive as well: after this the block is in memory.
        if !holds_zeros(&mut zeros.reader, block, &mut zeros.buffer)? {
            return Ok(false);
        }
        let _alone = after_those_who_wait();
        if !self.applies_to(file) {
            return Ok(false);
        }
        // The run keeps other downloads away from its files. After it the file has to be free.
        let _claim = if self.run.strong_count() > 0 {
            None
        } else {
            match global_registry().reserve_exact_paths([file.path.clone()]) {
                Ok(claim) => Some(claim),
                Err(_) => return Ok(false),
            }
        };
        own_files::while_nobody_opens(&file.path, || {
            // It opens only if nobody has the file open to write, and nobody can until it is closed.
            let mut writer: File = OpenOptions::new()
                .read(true)
                .write(true)
                .share_mode(FILE_SHARE_READ)
                .custom_flags(FILE_FLAG_OPEN_REPARSE_POINT)
                .open(&file.path)?;
            let state = FileState::of(&writer)?;
            if state.id() != zeros.id || !state.is_plain_or_sparse(file.length) {
                return Ok(false);
            }
            // #971: the file stays as its writer left it.
            own_files::freeze(&writer);
            // #1007: no time tells of what the engine itself wrote since the file was read, only the bytes do.
            if !holds_zeros(&mut writer, block, &mut zeros.buffer)? {
                return Ok(false);
            }
            sparse_file::mark(writer.as_raw_handle())?;
            sparse_file::release(&writer, block)?;
            Ok(true)
        })
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::download::{DownloadContext, file_entry::FileEntry};
    use crate::request::request_group::{DownloadOptions, GroupId};
    use crate::filesystem::own_files::{Mark, OwnFiles, open_for_writing};
    use std::io::Write;
    use std::os::windows::fs::FileExt;

    const LENGTH: u64 = 2 * AT_ONCE + LEAST;

    /// A running download with one file that is not chosen and holds only zeros.
    fn reserved(dir: &Path) -> (Job, Arc<OutputPathReservation>) {
        let path = dir.join("left-out.bin");
        std::fs::write(&path, vec![0; LENGTH as usize]).unwrap();
        let entry = FileEntry::new(path.to_string_lossy().into_owned(), LENGTH, 0, Vec::new());
        entry.set_requested_live(false);
        let mut context = DownloadContext::new_default();
        context.set_file_entries(vec![entry]);
        let mut group =
            RequestGroup::new(GroupId::new(855), Vec::new(), DownloadOptions::default());
        group.set_download_context(Arc::new(context));
        group.start().unwrap();
        let run = global_registry().reserve_exact_paths([path.clone()]);
        let run = Arc::new(run.unwrap_or_else(|path| panic!("{} is taken", path.display())));
        let job = Job {
            group: Arc::new(RwLock::new(group)),
            run: Arc::downgrade(&run),
            files: vec![ReservedFile {
                entry: 0,
                path,
                length: LENGTH,
                free: std::iter::once(0..LENGTH).collect(),
            }],
        };
        (job, run)
    }

    fn is_sparse(job: &Job) -> bool {
        let file = File::open(&job.files[0].path).unwrap();
        !FileState::of(&file).unwrap().is_plain(LENGTH)
    }

    fn choose(job: &Job, chosen: bool) {
        let context = job.group.recover().get_download_context().unwrap();
        context.get_file_entries()[0].set_requested_live(chosen);
    }

    #[test]
    fn a_file_that_is_chosen_meanwhile_stays() {
        let dir = tempfile::tempdir().unwrap();
        let (job, _run) = reserved(dir.path());
        let mut zeros = job.unused(&job.files[0]).unwrap().unwrap();
        choose(&job, true);
        assert!(!job.release(&job.files[0], &mut zeros).unwrap());
        job.give_back();
        assert!(!is_sparse(&job));
        choose(&job, false);
        job.give_back();
        assert!(is_sparse(&job));
    }

    #[test]
    fn a_file_that_was_written_meanwhile_stays() {
        let dir = tempfile::tempdir().unwrap();
        let (job, _run) = reserved(dir.path());
        let mut zeros = job.unused(&job.files[0]).unwrap().unwrap();
        let open = || {
            OpenOptions::new()
                .write(true)
                .open(&job.files[0].path)
                .unwrap()
        };
        let mut other = open();
        let block = job.files[0].blocks().next().unwrap();
        let released = job.release_block(&job.files[0], &mut zeros, &block);
        assert!(released.is_err(), "it is open");
        other.write_all(b"x").unwrap();
        drop(other);
        assert!(!job.release(&job.files[0], &mut zeros).unwrap());
        assert_eq!(std::fs::read(&job.files[0].path).unwrap()[0], b'x');

        // Zeros again, but another program has it open.
        open().write_all(&[0]).unwrap();
        let other = open();
        job.give_back();
        assert!(!is_sparse(&job));
        drop(other);
        job.give_back();
        assert!(is_sparse(&job));
    }

    /// #1007: the engine's own writer leaves both times of the file as they were.
    #[test]
    fn a_piece_that_the_engine_wrote_meanwhile_stays() {
        for blocks_before in [0, 1] {
            let dir = tempfile::tempdir().unwrap();
            let (job, run) = reserved(dir.path());
            let own = Arc::new(OwnFiles::default());
            let Ok(run) = Arc::try_unwrap(run) else {
                panic!("nobody else has it")
            };
            let run = Arc::new(run.guarded_by(Arc::clone(&own)));
            let job = Job {
                run: Arc::downgrade(&run),
                ..job
            };
            let file = &job.files[0];
            own.accept(&file.path).unwrap();
            let mark = Mark::at(&file.path).unwrap();
            let mut zeros = job.unused(file).unwrap().unwrap();
            for block in file.blocks().take(blocks_before) {
                assert!(job.release_block(file, &mut zeros, &block).unwrap());
            }

            choose(&job, true);
            let writer = open_for_writing(&file.path).unwrap();
            let piece = [7; 5000];
            writer.seek_write(&piece, AT_ONCE + LEAST).unwrap();
            drop(writer);
            choose(&job, false);
            assert_eq!(Mark::at(&file.path), Some(mark), "no time tells of it");

            let released = file
                .blocks()
                .skip(blocks_before)
                .try_fold(true, |all, block| {
                    Ok::<_, io::Error>(all && job.release_block(file, &mut zeros, &block)?)
                });
            assert!(!released.unwrap());
            assert!(!job.release(file, &mut zeros).unwrap());
            let mut expected = vec![0; LENGTH as usize];
            expected[(AT_ONCE + LEAST) as usize..][..piece.len()].copy_from_slice(&piece);
            assert!(std::fs::read(&file.path).unwrap() == expected);
            assert!(own.is_own(&file.path));
        }
    }

    /// #1007
    #[test]
    fn the_writer_opens_a_file_that_is_being_given_back() {
        let dir = tempfile::tempdir().unwrap();
        let (job, run) = reserved(dir.path());
        let own = Arc::new(OwnFiles::default());
        let Ok(run) = Arc::try_unwrap(run) else {
            panic!("nobody else has it")
        };
        let run = Arc::new(run.guarded_by(Arc::clone(&own)));
        let job = Job {
            run: Arc::downgrade(&run),
            ..job
        };
        let path = job.files[0].path.clone();
        own.accept(&path).unwrap();
        let mut zeros = job.unused(&job.files[0]).unwrap().unwrap();
        let opened = std::thread::spawn(move || {
            for _ in 0..500 {
                open_for_writing(&path).map(drop)?;
                std::thread::yield_now();
            }
            io::Result::Ok(())
        });
        let mut blocks = 0;
        while !opened.is_finished() || blocks == 0 {
            for block in job.files[0].blocks() {
                // It fails while the writer has the file.
                blocks += usize::from(
                    job.release_block(&job.files[0], &mut zeros, &block)
                        .unwrap_or(false),
                );
            }
        }
        opened.join().unwrap().unwrap();
    }

    #[test]
    fn a_file_of_zeros_is_given_back_whole() {
        let dir = tempfile::tempdir().unwrap();
        let (mut job, _run) = reserved(dir.path());
        // As with pieces that do not begin where a block does.
        job.files[0].free = vec![5..AT_ONCE + 5, AT_ONCE + LEAST + 5..LENGTH];
        let blocks = job.files[0].blocks().collect::<Vec<_>>();
        assert_eq!(
            blocks,
            [
                5..AT_ONCE,
                AT_ONCE..AT_ONCE + 5,
                AT_ONCE + LEAST + 5..2 * AT_ONCE,
                2 * AT_ONCE..LENGTH
            ]
        );
        job.files[0].free = std::iter::once(0..LENGTH).collect();
        job.give_back();
        let path = &job.files[0].path;
        assert!(std::fs::read(path).unwrap() == vec![0; LENGTH as usize]);
        assert_eq!(taken(path), 0);
    }

    fn taken(path: &Path) -> u64 {
        use std::os::windows::ffi::OsStrExt;
        use windows_sys::Win32::Storage::FileSystem::GetCompressedFileSizeW;
        let name = path.as_os_str().encode_wide().chain([0]).collect::<Vec<_>>();
        let mut high = 0;
        // SAFETY: the name ends with 0 and `high` outlives the call.
        let low = unsafe { GetCompressedFileSizeW(name.as_ptr(), &mut high) };
        u64::from(high) << 32 | u64::from(low)
    }

    #[test]
    fn a_file_that_another_download_uses_after_this_run_stays() {
        let dir = tempfile::tempdir().unwrap();
        let (job, run) = reserved(dir.path());
        drop(run);
        let path = job.files[0].path.clone();
        let Ok(other) = global_registry().reserve_exact_paths([path]) else {
            panic!("the run is over")
        };
        job.give_back();
        assert!(!is_sparse(&job));
        drop(other);
        job.give_back();
        assert!(is_sparse(&job));
    }

    #[test]
    fn a_paused_download_gives_nothing_back() {
        let dir = tempfile::tempdir().unwrap();
        let (job, _run) = reserved(dir.path());
        job.group.recover_mut().pause().unwrap();
        job.give_back();
        assert!(!is_sparse(&job));
    }
}
