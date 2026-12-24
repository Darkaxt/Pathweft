//! Entries of a listing: checking what the worker sent, and the packed form
//! the database keeps.

use super::MAX_PATH_CHARS;
use pathweft_index::protocol::ArchiveEntry;
use pathweft_index::query::entry;

#[derive(Debug, Clone, PartialEq)]
pub(super) enum Sum {
    None,
    Crc(u32),
    Blake([u8; 32]),
}

/// One entry as kept: checked, its search path without empty components.
#[derive(Debug, Clone, PartialEq)]
pub(super) struct Item {
    pub(super) stored: String,
    pub(super) path: String,
    pub(super) folder: bool,
    pub(super) size: u64,
    pub(super) packed: Option<u64>,
    pub(super) sum: Sum,
    /// As sent; local wall-clock time when `flags` has `LOCAL`.
    pub(super) modified: u64,
    pub(super) flags: u32,
}

pub(super) fn hex(bytes: &[u8]) -> String {
    bytes.iter().map(|b| format!("{b:02x}")).collect()
}

pub(super) fn unhex32(s: &str) -> Option<[u8; 32]> {
    if s.len() != 64 || !s.bytes().all(|b| b.is_ascii_hexdigit()) {
        return None;
    }
    let mut out = [0; 32];
    for (i, o) in out.iter_mut().enumerate() {
        *o = u8::from_str_radix(&s[2 * i..2 * i + 2], 16).ok()?;
    }
    Some(out)
}

fn search_path(stored: &str) -> String {
    stored.split(['/', '\\']).filter(|c| !c.is_empty()).collect::<Vec<_>>().join("\\")
}

pub(super) fn check(e: ArchiveEntry, n: u64) -> Result<Item, String> {
    let bad = |why: &str| format!("entry {n}: {why}");
    for p in std::iter::once(&e.stored).chain(&e.path) {
        if p.contains('\0') {
            return Err(bad("its path contains a NUL character"));
        }
        if p.chars().count() > MAX_PATH_CHARS {
            return Err(bad(&format!("its path is longer than {MAX_PATH_CHARS} characters")));
        }
    }
    let path = match &e.path {
        Some(p) => p.split('\\').filter(|c| !c.is_empty()).collect::<Vec<_>>().join("\\"),
        None => search_path(&e.stored),
    };
    if path.is_empty() {
        return Err(bad("its path is empty"));
    }
    let mut flags = 0;
    for f in &e.flags {
        flags |= entry::FLAGS.iter().find(|(_, name)| name == f).ok_or_else(|| bad(&format!("unknown flag '{f}'")))?.0;
    }
    match e.zone.as_deref() {
        None | Some("utc") => {}
        Some("local") => flags |= entry::LOCAL,
        Some(z) => return Err(bad(&format!("unknown zone '{z}'"))),
    }
    let sum = match e.sum {
        None => Sum::None,
        Some(s) => match s.algo.as_str() {
            "crc32" if s.value.len() == 8 && s.value.bytes().all(|b| b.is_ascii_hexdigit()) => Sum::Crc(u32::from_str_radix(&s.value, 16).unwrap_or(0)),
            "blake2sp" => Sum::Blake(unhex32(&s.value).ok_or_else(|| bad("blake2sp needs 64 hexadecimal digits"))?),
            "crc32" => return Err(bad("crc32 needs 8 hexadecimal digits")),
            other => return Err(bad(&format!("unknown checksum '{other}'"))),
        },
    };
    Ok(Item { stored: e.stored, path, folder: e.folder, size: e.size, packed: e.packed, sum, modified: e.modified, flags })
}

fn put_num(out: &mut Vec<u8>, mut v: u64) {
    while v >= 0x80 {
        out.push(v as u8 | 0x80);
        v >>= 7;
    }
    out.push(v as u8);
}

/// Packed entry: a byte of what follows, the flags, numbers as varints, then
/// the paths (the search path only when it does not follow from `stored`).
pub(super) fn pack(items: &[Item]) -> Vec<u8> {
    let mut out = Vec::new();
    for i in items {
        let derived = search_path(&i.stored) == i.path;
        let sum = match i.sum {
            Sum::None => 0,
            Sum::Crc(_) => 1,
            Sum::Blake(_) => 2,
        };
        out.push(u8::from(i.folder) | u8::from(!derived) << 1 | u8::from(i.packed.is_some()) << 2 | sum << 3);
        put_num(&mut out, (i.flags >> 16) as u64);
        put_num(&mut out, i.size);
        if let Some(p) = i.packed {
            put_num(&mut out, p);
        }
        out.extend_from_slice(&i.modified.to_le_bytes());
        match &i.sum {
            Sum::None => {}
            Sum::Crc(c) => out.extend_from_slice(&c.to_le_bytes()),
            Sum::Blake(b) => out.extend_from_slice(b),
        }
        for p in std::iter::once(&i.stored).chain((!derived).then_some(&i.path)) {
            put_num(&mut out, p.len() as u64);
            out.extend_from_slice(p.as_bytes());
        }
    }
    out
}

/// `None` for damaged data.
pub(super) fn unpack(data: &[u8]) -> Option<Vec<Item>> {
    struct R<'a>(&'a [u8]);
    impl<'a> R<'a> {
        fn take(&mut self, n: usize) -> Option<&'a [u8]> {
            let (a, b) = self.0.split_at_checked(n)?;
            self.0 = b;
            Some(a)
        }
        fn num(&mut self) -> Option<u64> {
            let mut v = 0u64;
            for shift in (0..64).step_by(7) {
                let b = self.take(1)?[0];
                v |= ((b & 0x7f) as u64) << shift;
                if b & 0x80 == 0 {
                    return Some(v);
                }
            }
            None
        }
        fn text(&mut self) -> Option<String> {
            let n = usize::try_from(self.num()?).ok()?;
            Some(std::str::from_utf8(self.take(n)?).ok()?.to_string())
        }
    }
    let mut r = R(data);
    let mut out = Vec::new();
    while !r.0.is_empty() {
        let what = r.take(1)?[0];
        let flags = u32::try_from(r.num()?).ok()?.checked_shl(16)?;
        let size = r.num()?;
        let packed = if what & 4 != 0 { Some(r.num()?) } else { None };
        let modified = u64::from_le_bytes(r.take(8)?.try_into().ok()?);
        let sum = match what >> 3 {
            0 => Sum::None,
            1 => Sum::Crc(u32::from_le_bytes(r.take(4)?.try_into().ok()?)),
            2 => Sum::Blake(r.take(32)?.try_into().ok()?),
            _ => return None,
        };
        let stored = r.text()?;
        let path = if what & 2 != 0 { r.text()? } else { search_path(&stored) };
        out.push(Item { stored, path, folder: what & 1 != 0, size, packed, sum, modified, flags });
    }
    Some(out)
}
