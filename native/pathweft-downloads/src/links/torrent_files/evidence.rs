//! Which files on the disk are a torrent's own, asked right before they are deleted (#996). The `claimed` of a list is not proof: the file
//! can have been replaced since.

use super::*;
use std::collections::HashMap;

/// A file as it was looked at. With the same id it is the same file; with the same size and times nobody wrote to it either.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(in crate::links) struct Stamp {
    id: Option<(u32, u64)>,
    length: u64,
    written: u64,
    created: u64,
}

impl Stamp {
    /// None when nothing lies there. An error: it cannot be looked at.
    pub(super) fn of(place: &Path) -> std::io::Result<Option<Self>> {
        use std::os::windows::fs::{MetadataExt, OpenOptionsExt};
        use std::os::windows::io::AsRawHandle;
        use windows_sys::Win32::Storage::FileSystem::{BY_HANDLE_FILE_INFORMATION, FILE_READ_ATTRIBUTES, GetFileInformationByHandle};
        let file = match std::fs::File::options().access_mode(FILE_READ_ATTRIBUTES).open(place) {
            Ok(file) => file,
            Err(e) if e.kind() == std::io::ErrorKind::NotFound => return Ok(None),
            Err(e) => return Err(e),
        };
        let m = file.metadata()?;
        let mut info = BY_HANDLE_FILE_INFORMATION::default();
        // SAFETY: the open file owns the handle, and the structure is writable.
        let told = unsafe { GetFileInformationByHandle(file.as_raw_handle(), &mut info) } != 0;
        let index = (u64::from(info.nFileIndexHigh) << 32) | u64::from(info.nFileIndexLow);
        let id = (told && index != 0).then_some((info.dwVolumeSerialNumber, index));
        Ok(Some(Self { id, length: m.file_size(), written: m.last_write_time(), created: m.creation_time() }))
    }

    fn is_same_file(&self, other: &Self) -> bool {
        self.id == other.id && (self.id.is_some() || self.created == other.created)
    }
}

/// What the engine said of the files of a download, and what lay at their places then.
#[derive(Default)]
pub(in crate::links) struct Evidence(HashMap<usize, (bool, Option<Stamp>)>);

impl Evidence {
    /// The file that may be deleted there now. `now`: what the engine says of its number after the last write; None when it has forgotten
    /// the download. Ok(None): nothing lies there.
    pub(super) fn allows(&self, f: &TorrentFile, now: Option<&BTreeSet<usize>>) -> Result<Option<Stamp>, &'static str> {
        const OTHER: &str = "another file lies there now";
        let Some(there) = Stamp::of(&f.place).map_err(|_| "it cannot be looked at")? else { return Ok(None) };
        let claimed = now.is_some_and(|all| all.contains(&f.index));
        let ours = match self.0.get(&f.index) {
            // Not written since it is the proven one. One that was still written to is proven by the engine once more.
            Some((true, Some(was))) => there == *was || claimed && there.is_same_file(was),
            // It was made since.
            Some((_, None)) => claimed,
            Some((false, Some(_))) | None => false,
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
        let ours = BTreeSet::from([1]);
        let seen = |claimed| Evidence(HashMap::from([(1, (claimed, Stamp::of(&place).unwrap()))]));
        std::fs::write(&place, "ours").unwrap();
        let (proof, foreign) = (seen(true), seen(false));
        assert!(proof.allows(&f, None).unwrap().is_some(), "the engine has forgotten it, and nobody wrote to it");
        assert!(foreign.allows(&f, Some(&ours)).is_err() && Evidence::default().allows(&f, Some(&ours)).is_err());
        // The last write came after the look.
        std::fs::write(&place, "ours, whole").unwrap();
        assert!(proof.allows(&f, Some(&ours)).unwrap().is_some());
        assert!(proof.allows(&f, None).is_err() && proof.allows(&f, Some(&BTreeSet::new())).is_err());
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
        assert!(proof.allows(&f, None).is_err() && proof.allows(&f, Some(&ours)).is_err());
        std::fs::remove_file(&place).unwrap();
        assert_eq!(proof.allows(&f, None), Ok(None));
        std::fs::remove_dir_all(&dir).unwrap();
    }
}
