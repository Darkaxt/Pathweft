//! Which files on the disk are a torrent's own, asked right before they are deleted (#996). The `claimed` of a list is not proof: the file
//! can have been replaced since, or have got another name. The proof is the mark that the engine's writer left.

use super::*;
use std::collections::HashMap;

pub(super) const OTHER: &str = "another file lies there now";
pub(super) const UNPROVEN: &str = "it is not proven to be this download's own file";

/// A file as it was looked at. With the same id it is the same file; with the same size and times nobody wrote to it either: a program can
/// put the write time back, and moves the change time with that.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(in crate::links) struct Stamp {
    id: Option<(u32, u64)>,
    length: u64,
    written: u64,
    created: u64,
    changed: i64,
}

impl Stamp {
    /// None when nothing lies there. An error: it cannot be looked at.
    pub(super) fn of(place: &Path) -> std::io::Result<Option<Self>> {
        use std::os::windows::fs::OpenOptionsExt;
        use windows_sys::Win32::Storage::FileSystem::FILE_READ_ATTRIBUTES;
        match std::fs::File::options().access_mode(FILE_READ_ATTRIBUTES).open(place) {
            Ok(file) => Ok(Some(Self::of_open(&file)?.0)),
            Err(e) if e.kind() == std::io::ErrorKind::NotFound => Ok(None),
            Err(e) => Err(e),
        }
    }

    /// Of the file behind this handle, with the number of names it has on the disk.
    fn of_open(file: &std::fs::File) -> std::io::Result<(Self, u32)> {
        use std::os::windows::fs::MetadataExt;
        use std::os::windows::io::AsRawHandle;
        use windows_sys::Win32::Storage::FileSystem::{
            BY_HANDLE_FILE_INFORMATION, FILE_BASIC_INFO, FileBasicInfo, GetFileInformationByHandle, GetFileInformationByHandleEx,
        };
        let m = file.metadata()?;
        let (mut info, mut basic) = (BY_HANDLE_FILE_INFORMATION::default(), FILE_BASIC_INFO::default());
        // SAFETY: the open file owns the handle, and both structures are writable and of the size that is told.
        let told = unsafe {
            GetFileInformationByHandle(file.as_raw_handle(), &mut info) != 0
                && GetFileInformationByHandleEx(file.as_raw_handle(), FileBasicInfo, (&raw mut basic).cast(), size_of::<FILE_BASIC_INFO>() as u32) != 0
        };
        if !told {
            return Err(std::io::Error::last_os_error());
        }
        let index = (u64::from(info.nFileIndexHigh) << 32) | u64::from(info.nFileIndexLow);
        let id = (index != 0).then_some((info.dwVolumeSerialNumber, index));
        Ok((Self { id, length: m.file_size(), written: m.last_write_time(), created: m.creation_time(), changed: basic.ChangeTime }, info.nNumberOfLinks))
    }

    pub(super) fn id(&self) -> Option<(u32, u64)> {
        self.id
    }
}

/// Deletes the file when the handle that deletes it shows that it is `ours`; nobody can write or replace it meanwhile. The engine may hold
/// it for another moment. False: nothing lies there. Otherwise the reason why it stays.
pub(super) async fn delete_only(place: &Path, ours: impl Fn(&Stamp) -> bool) -> Result<bool, String> {
    use std::os::windows::fs::OpenOptionsExt;
    use std::os::windows::io::AsRawHandle;
    use windows_sys::Win32::Storage::FileSystem::{
        DELETE, FILE_DISPOSITION_INFO, FILE_FLAG_OPEN_REPARSE_POINT, FILE_READ_ATTRIBUTES, FILE_SHARE_READ, FileDispositionInfo, SetFileInformationByHandle,
    };
    let mut tries = 0;
    let file = loop {
        match std::fs::File::options().access_mode(DELETE | FILE_READ_ATTRIBUTES).share_mode(FILE_SHARE_READ).custom_flags(FILE_FLAG_OPEN_REPARSE_POINT).open(place) {
            Ok(file) => break file,
            Err(e) if e.kind() == std::io::ErrorKind::NotFound => return Ok(false),
            Err(e) if tries >= 50 => return Err(format!("it could not be opened to delete it ({e})")),
            Err(_) => tries += 1,
        }
        tokio::time::sleep(Duration::from_millis(100)).await;
    };
    match Stamp::of_open(&file) {
        Ok((there, 1)) if ours(&there) => {}
        Ok((there, _)) if ours(&there) => return Err("it has another name on the disk too".into()),
        Ok(_) => return Err(OTHER.into()),
        Err(_) => return Err("it cannot be looked at".into()),
    }
    let gone = FILE_DISPOSITION_INFO { DeleteFile: true };
    // SAFETY: the open file owns the handle, and the structure is the one this call reads.
    if unsafe { SetFileInformationByHandle(file.as_raw_handle(), FileDispositionInfo, (&raw const gone).cast(), size_of::<FILE_DISPOSITION_INFO>() as u32) } == 0 {
        return Err(format!("it could not be deleted ({})", std::io::Error::last_os_error()));
    }
    Ok(true)
}

/// A file that the engine wrote: where it has it now, and how its writer left it.
#[derive(Debug, Clone, PartialEq, Eq)]
pub(super) struct Proven {
    pub place: PathBuf,
    pub id: (u32, u64),
    written: i64,
    changed: i64,
}

impl Proven {
    /// An entry of `pathweftClaimed`, with its index. The numbers alone, as an earlier engine gave them, prove nothing.
    fn read(told: &Value) -> Option<(usize, Self)> {
        let text = |name: &str| told[name].as_str().filter(|t| !t.is_empty());
        let mut id = text("id")?.split('-');
        let (volume, high, low) = (id.next()?.parse().ok()?, id.next()?.parse::<u32>().ok()?, id.next()?.parse::<u32>().ok()?);
        let index = usize::try_from(told["index"].as_u64()?).ok().filter(|n| *n > 0 && id.next().is_none())?;
        let id = (volume, (u64::from(high) << 32) | u64::from(low));
        Some((index, Self { place: PathBuf::from(text("path")?.replace('/', "\\")), id, written: text("written")?.parse().ok()?, changed: text("changed")?.parse().ok()? }))
    }

    pub(super) fn is(&self, there: &Stamp) -> bool {
        there.id == Some(self.id) && i64::try_from(there.written) == Ok(self.written) && there.changed == self.changed
    }
}

/// What the engine said of the files of a download, by their numbers. A list that was read before says only where they were: they can have
/// got another name since (#996).
#[derive(Debug, Default)]
pub(in crate::links) struct Evidence(HashMap<usize, Proven>);

impl Evidence {
    pub(super) fn of(&self, index: usize) -> Option<&Proven> {
        self.0.get(&index)
    }
}

impl Links {
    /// The files that are this download's own at this moment. None when the engine has forgotten it.
    pub(super) async fn claimed_now(&self, gid: &str) -> Result<Option<Evidence>, &'static str> {
        const UNSAID: &str = "the engine did not say whether it is still its own file";
        match self.rpc.call_checked("aria2.tellStatus", vec![json!(gid), json!(["pathweftClaimed"])]).await {
            Ok(d) => Ok(Some(Evidence(d["pathweftClaimed"].as_array().ok_or(UNSAID)?.iter().filter_map(Proven::read).collect()))),
            Err(CallError::Rejected(e)) if not_there(&e) => Ok(None),
            Err(_) => Err(UNSAID),
        }
    }

    /// Before the engine lets the files go: afterwards it may know nothing of them any more. An answer that is lost proves nothing.
    pub(in crate::links) async fn evidence(&self, gid: &str) -> Evidence {
        self.claimed_now(gid).await.ok().flatten().unwrap_or_default()
    }
}

/// What the engine says of a file that it left as it is now; nothing when there is none.
#[cfg(test)]
pub(in crate::links) fn claim_of(index: usize, place: &Path) -> Option<Value> {
    let there = Stamp::of(place).unwrap()?;
    let (volume, number) = there.id.unwrap();
    Some(json!({ "index": index, "path": place, "id": format!("{volume}-{}-{}", number >> 32, number as u32), "written": there.written.to_string(), "changed": there.changed.to_string() }))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn an_entry_is_read_whole_or_not_at_all() {
        let whole = json!({ "index": 2, "path": "D:/x/n2.1.bin", "id": "7-1-5", "written": "-3", "changed": "9" });
        let (index, p) = Proven::read(&whole).unwrap();
        assert_eq!((index, p), (2, Proven { place: r"D:\x\n2.1.bin".into(), id: (7, (1 << 32) + 5), written: -3, changed: 9 }));
        for (name, wrong) in [("index", json!(0)), ("path", json!("")), ("id", json!("7-5")), ("id", json!("7-1-5-2")), ("written", Value::Null), ("changed", json!(9))] {
            let mut told = whole.clone();
            told[name] = wrong;
            assert_eq!(Proven::read(&told), None, "{told}");
        }
        assert_eq!(Proven::read(&json!(2)), None, "the shape of before");
    }

    /// Whatever somebody else does to the file, also with its write time put back, it is no longer the one the engine left.
    #[tokio::test]
    async fn a_file_goes_only_through_a_handle_that_shows_it_is_the_one() {
        let dir = std::env::temp_dir().join(format!("pathweft-handle-{}", rand::random::<u64>()));
        std::fs::create_dir(&dir).unwrap();
        let place = dir.join("1.bin");
        let left = || Proven::read(&claim_of(1, &place).unwrap()).unwrap().1;
        std::fs::write(&place, "ours").unwrap();
        let ours = left();
        // Somebody may still write to it: the last look is not possible.
        let writer = std::fs::File::options().append(true).open(&place).unwrap();
        assert!(delete_only(&place, |f| ours.is(f)).await.unwrap_err().contains("could not be opened"));
        drop(writer);
        let before = std::fs::metadata(&place).unwrap().modified().unwrap();
        std::fs::write(&place, "else").unwrap();
        std::fs::File::options().write(true).open(&place).unwrap().set_modified(before).unwrap();
        assert_eq!(delete_only(&place, |f| ours.is(f)).await, Err(OTHER.to_string()), "written to");
        std::fs::remove_file(&place).unwrap();
        std::fs::write(&place, "ours").unwrap();
        assert_eq!(delete_only(&place, |f| ours.is(f)).await, Err(OTHER.to_string()), "replaced");
        std::fs::hard_link(&place, dir.join("2.bin")).unwrap();
        let linked = left();
        assert!(delete_only(&place, |f| linked.is(f)).await.unwrap_err().contains("another name"));
        assert_eq!(std::fs::read(&place).unwrap(), b"ours");
        std::fs::remove_file(dir.join("2.bin")).unwrap();
        let ours = left();
        assert_eq!(delete_only(&place, |f| ours.is(f)).await, Ok(true));
        assert_eq!(delete_only(&place, |f| ours.is(f)).await, Ok(false));
        std::fs::remove_dir_all(&dir).unwrap();
    }
}
