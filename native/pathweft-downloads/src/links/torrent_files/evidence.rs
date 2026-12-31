//! Which files on the disk are a torrent's own, asked right before they are deleted (#996). The `claimed` of a list is not proof: the file
//! can have been replaced since.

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

    fn is_same_file(&self, other: &Self) -> bool {
        self.id == other.id && (self.id.is_some() || self.created == other.created)
    }
}

/// Deletes the file that was looked at, through the handle that shows it is still that one; nobody can write or replace it meanwhile. The
/// engine may hold it for another moment. Otherwise the reason why it stays.
pub(super) async fn delete_only(place: &Path, ours: &Stamp) -> Result<(), String> {
    use std::os::windows::fs::OpenOptionsExt;
    use std::os::windows::io::AsRawHandle;
    use windows_sys::Win32::Storage::FileSystem::{
        DELETE, FILE_DISPOSITION_INFO, FILE_FLAG_OPEN_REPARSE_POINT, FILE_READ_ATTRIBUTES, FILE_SHARE_READ, FileDispositionInfo, SetFileInformationByHandle,
    };
    let mut tries = 0;
    let file = loop {
        match std::fs::File::options().access_mode(DELETE | FILE_READ_ATTRIBUTES).share_mode(FILE_SHARE_READ).custom_flags(FILE_FLAG_OPEN_REPARSE_POINT).open(place) {
            Ok(file) => break file,
            Err(e) if e.kind() == std::io::ErrorKind::NotFound => return Ok(()),
            Err(e) if tries >= 50 => return Err(format!("it could not be opened to delete it ({e})")),
            Err(_) => tries += 1,
        }
        tokio::time::sleep(Duration::from_millis(100)).await;
    };
    match Stamp::of_open(&file) {
        Ok((there, 1)) if there == *ours => {}
        Ok((there, _)) if there == *ours => return Err("it has another name on the disk too".into()),
        Ok(_) => return Err(OTHER.into()),
        Err(_) => return Err("it cannot be looked at".into()),
    }
    let gone = FILE_DISPOSITION_INFO { DeleteFile: true };
    // SAFETY: the open file owns the handle, and the structure is the one this call reads.
    if unsafe { SetFileInformationByHandle(file.as_raw_handle(), FileDispositionInfo, (&raw const gone).cast(), size_of::<FILE_DISPOSITION_INFO>() as u32) } == 0 {
        return Err(format!("it could not be deleted ({})", std::io::Error::last_os_error()));
    }
    Ok(())
}

/// What the engine said of the files of a download, and what lay at their places then.
#[derive(Default)]
pub(in crate::links) struct Evidence(HashMap<usize, (bool, Option<Stamp>)>);

impl Evidence {
    /// The file that may be deleted there. `there`: the look at its place. `now`: what the engine says of its number after that look and the
    /// last write; None when it has forgotten the download. Ok(None): nothing lies there.
    pub(super) fn allows(&self, f: &TorrentFile, there: std::io::Result<Option<Stamp>>, now: Option<&BTreeSet<usize>>) -> Result<Option<Stamp>, &'static str> {
        let Some(there) = there.map_err(|_| "it cannot be looked at")? else { return Ok(None) };
        let claimed = now.is_some_and(|all| all.contains(&f.index));
        let ours = match self.0.get(&f.index) {
            // Not written since it is the proven one. One that was still written to is proven by the engine once more.
            Some((true, Some(was))) => there == *was || claimed && there.is_same_file(was),
            // It was made since.
            Some((_, None)) => claimed,
            Some((false, Some(_))) | None => return Err(UNPROVEN),
        };
        if ours { Ok(Some(there)) } else { Err(OTHER) }
    }
}

impl Links {
    /// The numbers of the files that are this download's own at this moment. None when the engine has forgotten it.
    pub(super) async fn claimed_now(&self, gid: &str) -> Result<Option<BTreeSet<usize>>, &'static str> {
        match self.rpc.call_checked("aria2.tellStatus", vec![json!(gid), json!(["pathweftClaimed"])]).await {
            Ok(d) => Ok(Some(d["pathweftClaimed"].as_array().into_iter().flatten().filter_map(|n| usize::try_from(n.as_u64()?).ok()).collect())),
            Err(CallError::Rejected(e)) if not_there(&e) => Ok(None),
            Err(_) => Err("the engine did not say whether it is still its own file"),
        }
    }

    /// Before the engine lets the files go: afterwards it may know nothing of them any more. An answer that is lost proves nothing.
    pub(in crate::links) async fn evidence(&self, gid: &str, files: &[&TorrentFile]) -> Evidence {
        // The look comes first: what is put there after it is not what it saw.
        let there: Vec<(usize, Option<Stamp>)> = files.iter().filter_map(|f| Some((f.index, Stamp::of(&f.place).ok()?))).collect();
        let Ok(Some(claimed)) = self.claimed_now(gid).await else { return Evidence::default() };
        Evidence(there.into_iter().map(|(n, stamp)| (n, (claimed.contains(&n), stamp))).collect())
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn only_the_file_that_was_proven_may_go() {
        let dir = std::env::temp_dir().join(format!("pathweft-proof-{}", rand::random::<u64>()));
        std::fs::create_dir(&dir).unwrap();
        let place = dir.join("1.bin");
        let f = TorrentFile { index: 1, place: place.clone(), ..Default::default() };
        let (ours, none) = (BTreeSet::from([1]), BTreeSet::new());
        let allows = |proof: &Evidence, now| proof.allows(&f, Stamp::of(&place), now);
        let seen = |claimed| Evidence(HashMap::from([(1, (claimed, Stamp::of(&place).unwrap()))]));
        std::fs::write(&place, "ours").unwrap();
        let (proof, foreign) = (seen(true), seen(false));
        assert!(allows(&proof, None).unwrap().is_some(), "the engine has forgotten it, and nobody wrote to it");
        assert!(allows(&foreign, Some(&ours)) == Err(UNPROVEN) && allows(&Evidence::default(), Some(&ours)) == Err(UNPROVEN));
        // The last write came after the look.
        std::fs::write(&place, "ours, whole").unwrap();
        assert!(allows(&proof, Some(&ours)).unwrap().is_some());
        assert!(allows(&proof, None).is_err() && allows(&proof, Some(&none)).is_err());
        // Somebody writes the same number of bytes and puts the write time back.
        let proof = seen(true);
        let before = std::fs::metadata(&place).unwrap().modified().unwrap();
        std::fs::write(&place, "another one").unwrap();
        std::fs::File::options().write(true).open(&place).unwrap().set_modified(before).unwrap();
        assert_eq!(allows(&proof, None), Err(OTHER));
        // Another file with the name, the size and the times of ours.
        let proof = seen(true);
        let times = std::fs::metadata(&place).unwrap();
        let other = dir.join("other");
        std::fs::write(&other, "not of ours").unwrap();
        {
            use std::os::windows::fs::FileTimesExt;
            let times = std::fs::FileTimes::new().set_modified(times.modified().unwrap()).set_created(times.created().unwrap());
            std::fs::File::options().write(true).open(&other).unwrap().set_times(times).unwrap();
        }
        std::fs::rename(&other, &place).unwrap();
        assert!(allows(&proof, None).is_err() && allows(&proof, Some(&ours)).is_err());
        std::fs::remove_file(&place).unwrap();
        assert_eq!(allows(&proof, None), Ok(None));
        std::fs::remove_dir_all(&dir).unwrap();
    }

    #[tokio::test]
    async fn a_file_goes_only_through_a_handle_that_shows_it_is_the_one() {
        let dir = std::env::temp_dir().join(format!("pathweft-handle-{}", rand::random::<u64>()));
        std::fs::create_dir(&dir).unwrap();
        let place = dir.join("1.bin");
        let look = || Stamp::of(&place).unwrap().unwrap();
        std::fs::write(&place, "ours").unwrap();
        let ours = look();
        // Somebody may still write to it: the last look is not possible.
        let writer = std::fs::File::options().append(true).open(&place).unwrap();
        assert!(delete_only(&place, &ours).await.unwrap_err().contains("could not be opened"));
        drop(writer);
        std::fs::remove_file(&place).unwrap();
        std::fs::write(&place, "else").unwrap();
        assert_eq!(delete_only(&place, &ours).await, Err(OTHER.to_string()));
        std::fs::hard_link(&place, dir.join("2.bin")).unwrap();
        assert!(delete_only(&place, &look()).await.unwrap_err().contains("another name"));
        assert_eq!(std::fs::read(&place).unwrap(), b"else");
        std::fs::remove_file(dir.join("2.bin")).unwrap();
        delete_only(&place, &look()).await.unwrap();
        assert!(!place.exists());
        std::fs::remove_dir_all(&dir).unwrap();
    }
}
