//! Folders by file type (DL-28).

use crate::settings::FoldersSettings;
use std::path::{Component, Path, PathBuf};

/// Choose the destination folder for a download added without an explicit folder (DL-28).
/// Relative rule directories stay inside `base_dir`; any relative path that escapes it is rejected.
pub fn resolve_dir(
    base_dir: &Path,
    settings: &FoldersSettings,
    file_name: Option<&str>,
    is_torrent_or_magnet: bool,
) -> PathBuf {
    if !settings.enabled {
        return base_dir.to_path_buf();
    }

    if is_torrent_or_magnet {
        for rule in &settings.rules {
            if rule.types.iter().any(|t| t.trim().eq_ignore_ascii_case("torrent")) {
                return apply_rule_dir(base_dir, &rule.dir);
            }
        }
        return base_dir.to_path_buf();
    }

    let Some(name) = file_name.map(str::trim).filter(|n| !n.is_empty()) else {
        return base_dir.to_path_buf();
    };
    let lower = name.to_ascii_lowercase();

    // Longest matching ending first (e.g. tar.gz before gz); ties broken by rule order.
    let mut best: Option<(usize, &str)> = None;
    for rule in &settings.rules {
        for raw_ext in &rule.types {
            let ext = raw_ext.trim().trim_start_matches('.').to_ascii_lowercase();
            if ext.is_empty() || ext == "torrent" {
                continue;
            }
            let suffix = format!(".{ext}");
            if lower.ends_with(&suffix) && lower.len() > suffix.len() {
                if best.is_none_or(|(best_len, _)| ext.len() > best_len) {
                    best = Some((ext.len(), rule.dir.as_str()));
                }
            }
        }
    }

    match best {
        Some((_, dir)) => apply_rule_dir(base_dir, dir),
        None => base_dir.to_path_buf(),
    }
}

fn apply_rule_dir(base_dir: &Path, rule_dir: &str) -> PathBuf {
    let trimmed = rule_dir.trim();
    if trimmed.is_empty() {
        return base_dir.to_path_buf();
    }
    let candidate = Path::new(trimmed);
    if candidate.is_absolute() {
        return candidate.to_path_buf();
    }
    // Reject any relative path that tries to leave the download folder.
    let mut depth: i32 = 0;
    for comp in candidate.components() {
        match comp {
            Component::Normal(_) => depth += 1,
            Component::CurDir => {}
            Component::ParentDir => {
                depth -= 1;
                if depth < 0 {
                    return base_dir.to_path_buf();
                }
            }
            Component::RootDir | Component::Prefix(_) => return base_dir.to_path_buf(),
        }
    }
    base_dir.join(candidate)
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::settings::FolderRule;

    fn sample_settings() -> FoldersSettings {
        FoldersSettings {
            enabled: true,
            rules: vec![
                FolderRule { name: "Archives".into(), types: vec!["gz".into(), "zip".into()], dir: "Archives".into() },
                FolderRule { name: "Tarballs".into(), types: vec!["tar.gz".into()], dir: "Tarballs".into() },
                FolderRule { name: "Video".into(), types: vec!["mkv".into(), "mp4".into()], dir: "Video".into() },
                FolderRule { name: "Torrents".into(), types: vec!["torrent".into()], dir: "Torrents".into() },
                FolderRule { name: "Escape".into(), types: vec!["bad".into()], dir: r"..\Outside".into() },
            ],
        }
    }

    #[test]
    fn matches_longest_ending_torrents_and_rejects_escape() {
        let base = Path::new(r"D:\Downloads");
        let s = sample_settings();
        assert_eq!(resolve_dir(base, &s, Some("movie.MKV"), false), PathBuf::from(r"D:\Downloads\Video"));
        assert_eq!(resolve_dir(base, &s, Some("backup.tar.gz"), false), PathBuf::from(r"D:\Downloads\Tarballs"));
        assert_eq!(resolve_dir(base, &s, Some("readme.txt"), false), PathBuf::from(r"D:\Downloads"));
        assert_eq!(resolve_dir(base, &s, None, true), PathBuf::from(r"D:\Downloads\Torrents"));
        assert_eq!(resolve_dir(base, &s, Some("evil.bad"), false), PathBuf::from(r"D:\Downloads"));
    }
}
