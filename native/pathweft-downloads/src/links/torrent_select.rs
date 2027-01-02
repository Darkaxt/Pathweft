//! An exact source member, independent of its final location on disk.
use serde::{Deserialize, Serialize};

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct TorrentSelect {
    pub path: String,
    pub size: Option<u64>,
}

impl TorrentSelect {
    pub fn valid(&self) -> bool {
        !self.path.contains(['\\', ':']) && !self.path.chars().any(char::is_control)
            && self.path.split('/').all(|p| !matches!(p, "" | "." | ".."))
    }

    pub(super) fn find<T, P: AsRef<str>>(&self, files: impl IntoIterator<Item = (T, P, u64)>) -> Result<T, &'static str> {
        let mut matches = files.into_iter().filter(|(_, path, _)| path.as_ref() == self.path.as_str());
        let Some((file, _, size)) = matches.next() else { return Err("The exact torrent member was not found") };
        if matches.next().is_some() {
            return Err("The exact torrent member is ambiguous");
        }
        if self.size.is_some_and(|expected| expected != size) {
            return Err("The exact torrent member has a different byte size");
        }
        Ok(file)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn exact_path_is_not_a_basename_case_fold_or_pattern() {
        let mut select = TorrentSelect { path: "b/File.bin".into(), size: Some(7) };
        let files = [(1, "a/File.bin", 7), (2, "b/file.bin", 7), (3, "b/File.bin", 7), (4, ".notes", 1)];
        assert_eq!(select.find(files), Ok(3));
        select.path = "*/File.bin".into();
        assert!(select.find(files).unwrap_err().contains("not found"));
        select.path = ".notes".into();
        assert!(select.valid());
        assert!(select.find(files).unwrap_err().contains("size"));
        assert!(select.find([(1, ".notes", 7), (2, ".notes", 1)]).unwrap_err().contains("ambiguous"));
    }
}
