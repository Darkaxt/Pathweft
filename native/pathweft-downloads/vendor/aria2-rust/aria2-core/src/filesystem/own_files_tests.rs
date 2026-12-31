use std::io::Write;
use std::os::windows::fs::FileExt;
use std::time::Duration;

use super::*;

fn a_moment() {
    std::thread::sleep(Duration::from_millis(30));
}

fn write(own: &OwnFiles, path: &Path, at: u64, bytes: &[u8]) -> io::Result<()> {
    own.open(path)?.seek_write(bytes, at).map(drop)
}

/// What everything here stands on: Windows leaves both times alone for a handle that asks for it, and for no other one.
#[test]
fn a_frozen_handle_moves_no_time_and_another_one_does() {
    let dir = tempfile::tempdir().unwrap();
    let path = dir.path().join("file");
    std::fs::write(&path, b"begun").unwrap();
    let before = Mark::at(&path).unwrap();
    a_moment();
    let file = OpenOptions::new().read(true).write(true).open(&path).unwrap();
    freeze(&file);
    file.seek_write(&[1; 70_000], 0).unwrap();
    file.set_len(200_000).unwrap();
    file.sync_all().unwrap();
    assert_eq!(Mark::of(&file).unwrap(), before);
    drop(file);
    assert_eq!(Mark::at(&path).unwrap(), before, "after it was closed");
    a_moment();
    OpenOptions::new().write(true).open(&path).unwrap().write_all(b"x").unwrap();
    let after = Mark::at(&path).unwrap();
    assert!(after.written != before.written && after.changed != before.changed);
}

#[test]
fn a_file_stays_own_until_somebody_else_writes_it_or_puts_another_there() {
    let dir = tempfile::tempdir().unwrap();
    let path = dir.path().join("file");
    let own = OwnFiles::default();
    write(&own, &path, 0, b"one").unwrap();
    a_moment();
    // As after a kill: only what was saved is known.
    let own = OwnFiles::with_marks(own.marks());
    write(&own, &path, 3, b"two").unwrap();
    assert!(own.is_own(&path));
    own.finish(&path).unwrap();
    assert!(own.is_own(&path));
    let done = Mark::at(&path).unwrap();
    a_moment();

    // It puts the write time back.
    let time = std::fs::metadata(&path).unwrap().modified().unwrap();
    let mut other = OpenOptions::new().write(true).open(&path).unwrap();
    other.write_all(b"evil").unwrap();
    other.set_modified(time).unwrap();
    drop(other);
    assert_eq!(Mark::at(&path).unwrap().written, done.written);
    assert!(!own.is_own(&path));
    assert!(write(&own, &path, 0, b"no").is_err());
    assert!(!own.delete(&path).unwrap());
    assert_eq!(own.take_lost(), BTreeSet::from([key_of(&path)]));
    assert_eq!(std::fs::read(&path).unwrap(), b"evilwo");

    std::fs::remove_file(&path).unwrap();
    write(&own, &path, 0, b"new").unwrap();
    assert!(own.delete(&path).unwrap());
    assert!(!path.exists());
}

/// #1004: a disk that does not answer holds the writer, and nobody who saves the list.
#[test]
fn the_evidence_is_there_while_a_file_is_being_opened() {
    let dir = tempfile::tempdir().unwrap();
    let path = dir.path().join("file");
    let own = OwnFiles::default();
    write(&own, &path, 0, b"one").unwrap();
    let entry = own.entry(key_of(&path));
    let _opening = lock(&entry.handle);
    std::fs::remove_file(&path).unwrap();
    assert_eq!(own.marks().len(), 1);
}

#[test]
fn a_name_is_taken_only_when_it_is_free_and_nobody_else_writes_meanwhile() {
    let dir = tempfile::tempdir().unwrap();
    let path = dir.path().join("file");
    std::fs::write(&path, b"").unwrap();
    let own = OwnFiles::default();
    assert!(own.open(&path).is_err(), "an empty file is somebody's too");
    assert!(!own.delete(&path).unwrap());
    own.accept(&path).unwrap();
    let (one, two) = (own.open(&path).unwrap(), own.open(&path).unwrap());
    let write = || OpenOptions::new().write(true).open(&path);
    assert!(write().is_err());
    assert!(own.delete(&path).is_err() && std::fs::remove_file(&path).is_err());
    drop(one);
    assert!(write().is_err());
    assert!(File::open(&path).is_ok(), "reading is free");
    drop(two);
    let other = write().unwrap();
    assert!(own.open(&path).is_err(), "somebody has it open to write");
    drop(other);
    assert!(own.open(&path).is_ok());
}

/// #1007: each of them would find the file closed to it.
#[test]
fn whoever_needs_a_file_waits_while_somebody_has_it_for_a_moment() {
    let dir = tempfile::tempdir().unwrap();
    let path = dir.path().join("file");
    let own = Arc::new(OwnFiles::default());
    write(&own, &path, 0, b"one").unwrap();
    own.guard(&path);
    type Step = fn(&OwnFiles, &Path) -> io::Result<()>;
    let steps: [Step; 3] =
        [|_, path| open_for_writing(path).map(drop), |own, path| own.accept(path), |own, path| own.make_room(path)];
    for step in steps {
        std::thread::scope(|scope| {
            let (has_it, wait) = std::sync::mpsc::channel();
            let (own, path) = (&own, &path);
            let other = scope.spawn(move || {
                wait.recv().unwrap();
                step(own, path)
            });
            while_nobody_opens(path, || {
                let _file = alone(OpenOptions::new().read(true).write(true)).open(path)?;
                has_it.send(()).unwrap();
                a_moment();
                Ok(())
            })
            .unwrap();
            other.join().unwrap().unwrap();
        });
    }
    assert!(!path.exists());
    own.unguard(&path);
}
