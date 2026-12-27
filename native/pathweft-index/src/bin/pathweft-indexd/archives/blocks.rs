//! The file of the search images (SPEC IDX-26), beside the database. A search of
//! everything reads all of them; as rows of the database that took several
//! times as long, nearly all of it in SQLite's page cache, which all
//! connections share behind one lock.
//!
//! Images are only ever added at the end. The database says where each is; what
//! a crash, a restored backup or an older version leaves behind is noticed by
//! the key and the check value of the image, which is then made again from the
//! packed entries. Once most of the file is out of date it is written anew.

use super::{db, lock};
use pathweft_index::query::ImageAt;
use rusqlite::{Connection, OptionalExtension, Transaction};
use std::fs::File;
use std::io;
use std::os::windows::fs::FileExt;
use std::path::{Path, PathBuf};
use std::sync::Mutex;

/// The start of the file; another one when images are written in another way.
const MAGIC: &[u8; 8] = b"PWimage3";
/// A smaller file is not worth writing anew.
const SMALL: u64 = if cfg!(test) { 4 << 10 } else { 16 << 20 };

enum Kept {
    /// It could not be made: searches read the packed entries, and the next
    /// image to be added tries again.
    None,
    File(File),
    /// For a database in memory (tests).
    Memory(Vec<u8>),
}

struct Now {
    kept: Kept,
    number: i64,
    end: u64,
}

pub(super) struct Blocks {
    dir: Option<PathBuf>,
    now: Mutex<Now>,
}

fn path(dir: &Path, number: i64) -> PathBuf {
    dir.join(format!("images-{number}.bin"))
}

fn write(f: &File, mut data: &[u8], mut at: u64) -> io::Result<()> {
    while !data.is_empty() {
        let n = f.seek_write(data, at)?;
        data = &data[n..];
        at += n as u64;
    }
    Ok(())
}

fn read(f: &File, mut buf: &mut [u8], mut at: u64) -> io::Result<()> {
    while !buf.is_empty() {
        let n = f.seek_read(buf, at)?;
        if n == 0 {
            return Err(io::ErrorKind::UnexpectedEof.into());
        }
        buf = &mut buf[n..];
        at += n as u64;
    }
    Ok(())
}

fn create(dir: &Path, number: i64) -> io::Result<File> {
    let f = File::options().read(true).write(true).create(true).truncate(true).open(path(dir, number))?;
    write(&f, MAGIC, 0)?;
    Ok(f)
}

/// The file `number` with its length, if it is one of ours.
fn open(dir: &Path, number: i64) -> io::Result<(File, u64)> {
    let f = File::options().read(true).write(true).open(path(dir, number))?;
    let mut magic = [0; 8];
    read(&f, &mut magic, 0)?;
    let end = f.metadata()?.len();
    if &magic == MAGIC { Ok((f, end)) } else { Err(io::ErrorKind::InvalidData.into()) }
}

pub(super) fn set_number(tx: &Transaction, number: i64) -> Result<(), String> {
    tx.execute("INSERT OR REPLACE INTO meta(key, value) VALUES('images', ?1)", [number]).map(|_| ()).map_err(db)
}

impl Blocks {
    /// Opens the file the database names. Without one a new file is started and
    /// no archive has an image.
    pub(super) fn open(conn: &mut Connection, dir: Option<&Path>) -> Result<Blocks, String> {
        let tx = conn.transaction().map_err(db)?;
        if tx.prepare("SELECT image_at, image_names, image_entries, image_bytes FROM archives LIMIT 1").is_err() {
            for c in ["image_at", "image_names", "image_entries", "image_bytes"] {
                tx.execute_batch(&format!("ALTER TABLE archives ADD COLUMN {c} INT NOT NULL DEFAULT 0;")).map_err(db)?;
            }
        }
        // There is no image without the check values of its rows (`checks`).
        if tx.prepare("SELECT checks FROM archives LIMIT 1").is_err() {
            tx.execute_batch("ALTER TABLE archives ADD COLUMN checks BLOB; UPDATE archives SET image_at = 0;").map_err(db)?;
        }
        let number: Option<i64> = tx.query_row("SELECT value FROM meta WHERE key = 'images'", [], |r| r.get(0)).optional().map_err(db)?;
        let mut number = number.unwrap_or(0);
        let known = dir.and_then(|d| open(d, number).ok());
        let (kept, end) = match (known, dir) {
            (Some((f, end)), _) => (Kept::File(f), end),
            (None, dir) => {
                number += 1;
                set_number(&tx, number)?;
                tx.execute("UPDATE archives SET image_at = 0 WHERE image_at != 0", []).map_err(db)?;
                let kept = match dir {
                    None => Kept::Memory(MAGIC.to_vec()),
                    Some(d) => create(d, number).map_or_else(
                        |e| {
                            crate::log::warning!("the file for search images cannot be written: {e}");
                            Kept::None
                        },
                        Kept::File,
                    ),
                };
                (kept, MAGIC.len() as u64)
            }
        };
        tx.commit().map_err(db)?;
        let b = Blocks { dir: dir.map(Path::to_path_buf), now: Mutex::new(Now { kept, number, end }) };
        b.remove_others();
        Ok(b)
    }

    /// Files of before, or from a stop while one was written anew.
    fn remove_others(&self) {
        let Some(dir) = &self.dir else { return };
        let own = path(dir, lock(&self.now).number);
        for f in std::fs::read_dir(dir).into_iter().flatten().flatten() {
            let name = f.file_name();
            let name = name.to_string_lossy();
            if name.starts_with("images-") && name.ends_with(".bin") && f.path() != own {
                let _ = std::fs::remove_file(f.path());
            }
        }
    }

    /// For tests, with a database in memory: its data.
    #[cfg(test)]
    pub(super) fn change(&self, f: impl FnOnce(&mut Vec<u8>)) {
        if let Kept::Memory(m) = &mut lock(&self.now).kept {
            f(m);
        }
    }

    pub(super) fn len(&self) -> u64 {
        lock(&self.now).end
    }

    /// Adds an image; it counts once the database says where it is.
    pub(super) fn add(&self, names: &[u8], entries: &[u8], key: u64) -> io::Result<ImageAt> {
        let mut now = lock(&self.now);
        if let (Kept::None, Some(d)) = (&now.kept, &self.dir) {
            // Nothing points into a file of this number (issue 593).
            now.kept = Kept::File(create(d, now.number)?);
            now.end = MAGIC.len() as u64;
        }
        let at = now.end;
        let middle = at + names.len() as u64;
        match &mut now.kept {
            Kept::None => return Err(io::ErrorKind::NotFound.into()),
            Kept::File(f) => {
                write(f, names, at)?;
                write(f, entries, middle)?;
            }
            Kept::Memory(m) => {
                m.extend_from_slice(names);
                m.extend_from_slice(entries);
            }
        }
        now.end = middle + entries.len() as u64;
        Ok(ImageAt { at, names: names.len() as u32, entries: entries.len() as u32, key })
    }

    /// For one thread: Windows lets only one at a time read through a handle.
    pub(super) fn reader(&self) -> Reader<'_> {
        let own = self.dir.as_ref().and_then(|d| File::open(path(d, lock(&self.now).number)).ok());
        Reader { own, blocks: self }
    }

    /// Whether most of the file is out of date when `live` bytes are in use.
    pub(super) fn wasteful(&self, live: u64) -> bool {
        self.len() > SMALL && live < self.len() / 2
    }

    /// Copies the images `live` into a new file, and says where they are there.
    pub(super) fn copy(&self, live: &[(i64, ImageAt)]) -> io::Result<Copied> {
        let number = lock(&self.now).number + 1;
        let (mut from, mut buf) = (self.reader(), Vec::new());
        let kept = match &self.dir {
            Some(d) => Kept::File(create(d, number)?),
            None => Kept::Memory(MAGIC.to_vec()),
        };
        let to = Blocks { dir: None, now: Mutex::new(Now { kept, number, end: MAGIC.len() as u64 }) };
        let mut places = Vec::with_capacity(live.len());
        for (id, a) in live {
            // One that cannot be read is made again.
            let Ok(data) = from.read(a.at, a.len(), &mut buf) else { continue };
            let (names, entries) = data.split_at(a.names as usize);
            places.push((*id, to.add(names, entries, a.key)?));
        }
        Ok(Copied { now: to.now.into_inner().unwrap(), places })
    }

    /// Reads from the new file from now on; to be called while no search runs.
    pub(super) fn switch(&self, c: Copied) {
        *lock(&self.now) = c.now;
        self.remove_others();
    }
}

pub(super) struct Copied {
    now: Now,
    pub(super) places: Vec<(i64, ImageAt)>,
}

impl Copied {
    pub(super) fn number(&self) -> i64 {
        self.now.number
    }
}

pub(super) struct Reader<'a> {
    own: Option<File>,
    blocks: &'a Blocks,
}

impl Reader<'_> {
    /// Reads into `buf`, which only grows.
    pub(super) fn read<'b>(&mut self, at: u64, len: usize, buf: &'b mut Vec<u8>) -> io::Result<&'b [u8]> {
        if buf.len() < len {
            // Not more than there is, whatever the database says.
            if len as u64 > self.blocks.len() {
                return Err(io::ErrorKind::UnexpectedEof.into());
            }
            buf.resize(len, 0);
        }
        let to = &mut buf[..len];
        if let Some(f) = &self.own {
            read(f, to, at)?;
        } else if let Kept::Memory(m) = &lock(&self.blocks.now).kept {
            to.copy_from_slice(m.get(at as usize..).and_then(|m| m.get(..len)).ok_or(io::ErrorKind::UnexpectedEof)?);
        } else {
            return Err(io::ErrorKind::NotFound.into());
        }
        Ok(to)
    }
}
