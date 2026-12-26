//! A small finished store as two compressed columns (SPEC IDX-26): the
//! lowercase names, which most searches need alone, and everything else.
//! The root and the record below it (`TOP`, an archive) are not in the image.

use super::{Rec, Store, EMPTY, NONE, ATTR_DIRECTORY};

/// The record all others are below: the archive itself.
pub const TOP: u32 = 1;
const FIRST: usize = 2;
/// size, mtime, ctime, parent, attrs, length of the name
const FIXED: usize = 8 + 8 + 8 + 4 + 4 + 2;

pub struct Image {
    /// `\0name\0name\0`, lowercase as a search compares them.
    pub names: Vec<u8>,
    pub entries: Vec<u8>,
}

/// `None` for damaged data. LZ4 cannot expand more than 255 times, so a wrong
/// length does not make this reserve memory for nothing.
pub fn expand(data: &[u8]) -> Option<Vec<u8>> {
    let len = u32::from_le_bytes(data.get(..4)?.try_into().ok()?) as usize;
    if len > data.len().saturating_mul(255) {
        return None;
    }
    lz4_flex::block::decompress_size_prepended(data).ok()
}

impl Store {
    /// The image of a store filled once, where key and index are the same and
    /// nothing was removed.
    pub fn image(&self) -> Image {
        let recs = self.recs.get(FIRST..).unwrap_or_default();
        let mut names = vec![0u8];
        let mut out = Vec::with_capacity(4 + recs.len() * (FIXED + 16));
        out.extend_from_slice(&(recs.len() as u32).to_le_bytes());
        for x in recs {
            out.extend_from_slice(&x.size.to_le_bytes());
        }
        for x in recs {
            out.extend_from_slice(&x.mtime.to_le_bytes());
        }
        for x in recs {
            out.extend_from_slice(&x.ctime.to_le_bytes());
        }
        for x in recs {
            out.extend_from_slice(&x.parent.to_le_bytes());
        }
        for x in recs {
            out.extend_from_slice(&x.attrs.to_le_bytes());
        }
        for x in recs {
            out.extend_from_slice(&(self.name_bytes_at(x.name).len() as u16).to_le_bytes());
        }
        for x in recs {
            let name = self.name_at(x.name);
            out.extend_from_slice(name.as_bytes());
            names.extend_from_slice(name.to_lowercase().as_bytes());
            names.push(0);
        }
        Image { names: lz4_flex::block::compress_prepend_size(&names), entries: lz4_flex::block::compress_prepend_size(&out) }
    }

    /// A store for searching only, with `top` as the name of the archive.
    /// `None` for damaged data.
    pub fn from_image(entries: &[u8], top: &str) -> Option<Store> {
        let raw = expand(entries)?;
        let (count, raw) = raw.split_at_checked(4)?;
        let count = u32::from_le_bytes(count.try_into().ok()?) as usize;
        let (fixed, text) = raw.split_at_checked(count.checked_mul(FIXED)?)?;
        let text = std::str::from_utf8(text).ok()?;
        let (sizes, rest) = fixed.split_at(count * 8);
        let (mtimes, rest) = rest.split_at(count * 8);
        let (ctimes, rest) = rest.split_at(count * 8);
        let (parents, rest) = rest.split_at(count * 4);
        let (attrs, lens) = rest.split_at(count * 4);
        let long = |c: &[u8], i: usize| u64::from_le_bytes(c[i * 8..i * 8 + 8].try_into().unwrap());
        let word = |c: &[u8], i: usize| u32::from_le_bytes(c[i * 4..i * 4 + 4].try_into().unwrap());
        let mut s = Store::with_capacity(0, "", 1, 1);
        s.shared = None;
        s.recs.reserve_exact(count + 1);
        s.arena = Vec::with_capacity(4 + top.len() + text.len() + count * 2);
        s.arena.extend_from_slice(&[0, 0]);
        let name = s.push_name(top);
        s.recs.push(Rec { parent: 0, name, attrs: ATTR_DIRECTORY, ..EMPTY });
        let mut at = 0;
        for i in 0..count {
            let len = u16::from_le_bytes(lens[i * 2..i * 2 + 2].try_into().unwrap()) as usize;
            let name = u32::try_from(s.arena.len()).ok().filter(|&n| n != NONE)?;
            s.arena.extend_from_slice(&(len as u16).to_le_bytes());
            s.arena.extend_from_slice(text.get(at..at + len)?.as_bytes());
            at += len;
            let parent = word(parents, i);
            if parent < TOP || parent as usize >= count + FIRST {
                return None;
            }
            s.recs.push(Rec { size: long(sizes, i), mtime: long(mtimes, i), ctime: long(ctimes, i), parent, name, attrs: word(attrs, i), sec: 0 });
        }
        s.live = s.recs.len() as u64;
        s.keys = Vec::new();
        s.kinds = Vec::new();
        (at == text.len()).then_some(s)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::store::Entry;

    fn sample() -> Store {
        let mut s = Store::new(0, "", 8);
        let mut set = |k, parent, name: &str, size, attrs| s.set(k, Some(&Entry { parent, name: name.into(), size, mtime: 7 + k as u64, ctime: k as u64, attrs, sec: 0 }));
        set(TOP, 0, r"Q:\a.zip", 0, ATTR_DIRECTORY);
        set(2, TOP, "Docs", 0, ATTR_DIRECTORY);
        set(3, 2, "\u{c4}pfel.TXT", 5, 0);
        set(4, 2, "b.txt", 6, 1 << 21);
        s
    }

    #[test]
    fn an_image_gives_the_same_records() {
        let s = sample();
        let i = s.image();
        assert_eq!(expand(&i.names).unwrap(), "\0docs\0\u{e4}pfel.txt\0b.txt\0".as_bytes());
        let t = Store::from_image(&i.entries, r"R:\moved.zip").unwrap();
        let mut p = String::new();
        assert!(t.full_path(3, &mut p));
        assert_eq!(p, "R:\\moved.zip\\Docs\\\u{c4}pfel.TXT");
        for r in 2..5 {
            let (a, b) = (s.get(r).unwrap(), t.get(r).unwrap());
            assert_eq!((a.size, a.mtime, a.ctime, a.parent, a.attrs, s.name(r)), (b.size, b.mtime, b.ctime, b.parent, b.attrs, t.name(r)));
        }
        assert_eq!(t.get(2).unwrap().size, 11, "a folder keeps its total");
        assert_eq!(t.recs.len(), 5);
    }

    #[test]
    fn damaged_images_are_refused() {
        let i = sample().image();
        assert!(expand(&[]).is_none() && expand(&[255, 255, 255, 255, 0]).is_none());
        for n in 0..i.entries.len() {
            assert!(Store::from_image(&i.entries[..n], "x").is_none(), "cut at {n}");
        }
        // Any changed byte either is refused or still gives a usable store.
        for n in 0..i.entries.len() {
            let mut d = i.entries.clone();
            d[n] ^= 0x55;
            if let Some(s) = Store::from_image(&d, "x") {
                let mut p = String::new();
                (0..s.recs.len() as u32).for_each(|r| {
                    s.full_path(r, &mut p);
                });
            }
        }
    }
}
