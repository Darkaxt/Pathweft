//! Per-file selection, pause, and priority parsing/merging helpers (TORR-02, TORR-06).

use std::collections::{BTreeMap, BTreeSet};

/// Per-file download priority for BitTorrent piece selection.
#[derive(Debug, Clone, Copy, PartialEq, Eq, PartialOrd, Ord, Hash, Default)]
pub enum FilePriority {
    Low = 0,
    #[default]
    Normal = 1,
    High = 2,
}

impl FilePriority {
    pub fn parse(value: &str) -> Result<Self, String> {
        match value.trim().to_ascii_lowercase().as_str() {
            "high" => Ok(Self::High),
            "normal" => Ok(Self::Normal),
            "low" => Ok(Self::Low),
            other => Err(format!(
                "Invalid file priority '{other}': expected high, normal, or low"
            )),
        }
    }

    pub fn as_str(self) -> &'static str {
        match self {
            Self::High => "high",
            Self::Normal => "normal",
            Self::Low => "low",
        }
    }

    pub fn as_picker_priority(self) -> u8 {
        self as u8
    }
}

/// Parse a 1-based index list like `"1,3-5,8"` (same syntax as `select-file`).
pub fn parse_index_list(spec: &str) -> Result<BTreeSet<usize>, String> {
    let mut result = BTreeSet::new();
    let trimmed = spec.trim();
    if trimmed.is_empty() {
        return Ok(result);
    }
    for part in trimmed.split(',') {
        let part = part.trim();
        if part.is_empty() {
            continue;
        }
        if let Some((start, end)) = part.split_once('-') {
            let start: usize = start
                .trim()
                .parse()
                .map_err(|_| format!("Invalid file index range '{part}'"))?;
            let end: usize = end
                .trim()
                .parse()
                .map_err(|_| format!("Invalid file index range '{part}'"))?;
            if start == 0 || end < start {
                return Err(format!("Invalid file index range '{part}'"));
            }
            for idx in start..=end {
                result.insert(idx);
            }
        } else {
            let idx: usize = part
                .parse()
                .map_err(|_| format!("Invalid file index '{part}'"))?;
            if idx == 0 {
                return Err("File index must be >= 1".to_string());
            }
            result.insert(idx);
        }
    }
    Ok(result)
}

/// Format sorted 1-based file indexes as compact range notation (e.g. `"1-3,5"`).
pub fn format_index_list(indices: &BTreeSet<usize>) -> String {
    let mut out = String::new();
    let mut iter = indices.iter().copied();
    let Some(mut start) = iter.next() else {
        return out;
    };
    let mut end = start;
    for idx in iter {
        if idx == end + 1 {
            end = idx;
        } else {
            push_range(&mut out, start, end);
            start = idx;
            end = idx;
        }
    }
    push_range(&mut out, start, end);
    out
}

fn push_range(out: &mut String, start: usize, end: usize) {
    if !out.is_empty() {
        out.push(',');
    }
    if start == end {
        out.push_str(&start.to_string());
    } else {
        out.push_str(&format!("{start}-{end}"));
    }
}

/// Parse `pathweft-file-priority` lines of the form `N=high|normal|low`.
pub fn parse_file_priorities(spec: &str) -> Result<BTreeMap<usize, FilePriority>, String> {
    let mut map = BTreeMap::new();
    for line in spec.lines() {
        let line = line.trim();
        if line.is_empty() {
            continue;
        }
        let (idx_str, prio_str) = line
            .split_once('=')
            .ok_or_else(|| format!("Invalid pathweft-file-priority entry '{line}'"))?;
        let idx: usize = idx_str
            .trim()
            .parse()
            .map_err(|_| format!("Invalid file index in '{line}'"))?;
        if idx == 0 {
            return Err("File index in pathweft-file-priority must be >= 1".to_string());
        }
        let prio = FilePriority::parse(prio_str)?;
        map.insert(idx, prio);
    }
    Ok(map)
}

/// Result of merging an incoming `select-file` choice into an existing torrent.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct MergedSelection {
    /// New `select-file` option value (`None` means all files).
    pub merged_spec: Option<String>,
    /// Newly added 1-based file indexes (`None` when torrent metadata is not yet known).
    pub added: Option<Vec<usize>>,
    /// Requested 1-based file indexes that were already chosen (`None` when metadata is not yet known).
    pub present: Option<Vec<usize>>,
}

/// Merge an incoming `select-file` choice into an existing one.
///
/// In aria2, `None` (or empty) means "all files".
pub fn merge_select_file(
    existing: Option<&str>,
    incoming: Option<&str>,
    file_count: Option<usize>,
) -> Result<MergedSelection, String> {
    let existing = existing.map(str::trim).filter(|s| !s.is_empty());
    let incoming = incoming.map(str::trim).filter(|s| !s.is_empty());

    let Some(count) = file_count else {
        let merged_spec = match (existing, incoming) {
            (None, _) | (_, None) => None,
            (Some(a), Some(b)) => {
                let mut set = parse_index_list(a)?;
                set.extend(parse_index_list(b)?);
                Some(format_index_list(&set))
            }
        };
        return Ok(MergedSelection {
            merged_spec,
            added: None,
            present: None,
        });
    };

    let all_files = || -> BTreeSet<usize> { (1..=count).collect() };
    let existing_set = match existing {
        None => all_files(),
        Some(spec) => parse_index_list(spec)?
            .into_iter()
            .filter(|&i| i >= 1 && i <= count)
            .collect(),
    };
    let incoming_set = match incoming {
        None => all_files(),
        Some(spec) => parse_index_list(spec)?
            .into_iter()
            .filter(|&i| i >= 1 && i <= count)
            .collect(),
    };

    let mut added = Vec::new();
    let mut present = Vec::new();
    let mut union = existing_set.clone();
    for idx in incoming_set {
        if existing_set.contains(&idx) {
            present.push(idx);
        } else {
            added.push(idx);
            union.insert(idx);
        }
    }

    let merged_spec = if union.len() == count {
        None
    } else {
        Some(format_index_list(&union))
    };

    Ok(MergedSelection {
        merged_spec,
        added: Some(added),
        present: Some(present),
    })
}
