//! A small finished store as two compressed columns (SPEC IDX-26): the
//! lowercase names, which most searches need alone, and everything else.
//! The root and the record below it (`TOP`, an archive) are not in the image.
//! Times are kept as the store has them.

use super::{Rec, Store, ATTR_DIRECTORY, EMPTY};

/// The record all others are below: the archive itself.
pub const TOP: u32 = 1;
const FIRST: usize = 2;
/// Compressed: parent, attrs and the low half of `ctime` less the number of the
/// record; the names follow as in a store's arena. Sizes, times and the high
/// half of `ctime` hardly compress and come before, as `Column`s.
const FIXED: usize = 4 + 4 + 4;

pub struct Image {
    /// `\0name\0name\0`, lowercase as a search compares them.
    pub names: Vec<u8>,
    pub entries: Vec<u8>,
    /// Memory of the store made from it, without the name of the archive.
    pub bytes: u64,
}

/// A check value of `data`; `key` says what it belongs to. Every step is
/// reversible, so data that differs in a single word never has the same value.
pub fn check(key: u64, data: &[u8]) -> u64 {
    const K: u64 = 0x9E37_79B9_7F4A_7C15;
    let step = |h: u64, w: u64| (h ^ w).wrapping_mul(K).rotate_left(29);
    let mut words = data.chunks_exact(8);
    let mut h = step(key, data.len() as u64);
    for w in &mut words {
        h = step(h, u64::from_le_bytes(w.try_into().unwrap()));
    }
    let mut last = [0; 8];
    last[..words.remainder().len()].copy_from_slice(words.remainder());
    step(h, u64::from_le_bytes(last))
}

/// `head` and `data`, the latter compressed, with their check value first.
fn seal(key: u64, head: &[u8], data: &[u8]) -> Vec<u8> {
    let packed = lz4_flex::block::compress(data);
    let mut out = Vec::with_capacity(8 + head.len() + 4 + packed.len());
    out.extend_from_slice(&[0; 8]);
    out.extend_from_slice(head);
    out.extend_from_slice(&(data.len() as u32).to_le_bytes());
    out.extend_from_slice(&packed);
    let c = check(key, &out[8..]);
    out[..8].copy_from_slice(&c.to_le_bytes());
    out
}

/// What follows the check value. `None` unless it is exactly what was written
/// with this `key`.
fn checked(key: u64, data: &[u8]) -> Option<&[u8]> {
    let (c, data) = data.split_first_chunk()?;
    (u64::from_le_bytes(*c) == check(key, data)).then_some(data)
}

/// Unpacks into `buf`, which only grows, so that a search uses the same memory
/// for all it reads.
fn unpack<'a>(data: &[u8], buf: &'a mut Vec<u8>) -> Option<&'a [u8]> {
    let (len, packed) = data.split_first_chunk()?;
    let len = u32::from_le_bytes(*len) as usize;
    if buf.len() < len {
        // LZ4 cannot expand more than 255 times.
        if len > packed.len().saturating_mul(255) {
            return None;
        }
        buf.resize(len, 0);
    }
    (lz4_flex::block::decompress_into(packed, &mut buf[..len]).ok()? == len).then(|| &buf[..len])
}

/// The names of an image, unpacked into `buf`; `None` when it is damaged.
pub fn names<'a>(key: u64, data: &[u8], buf: &'a mut Vec<u8>) -> Option<&'a [u8]> {
    unpack(checked(names_key(key), data)?, buf)
}

/// Numbers of one column: each is `base` and what `width` bytes add to it.
struct Column<'a> {
    base: u64,
    mask: u64,
    width: usize,
    data: &'a [u8],
}

impl<'a> Column<'a> {
    fn write(out: &mut Vec<u8>, values: impl Iterator<Item = u64> + Clone) {
        let (lo, hi) = values.clone().fold((u64::MAX, 0), |(lo, hi), v| (lo.min(v), hi.max(v)));
        let width = (64 - hi.saturating_sub(lo).leading_zeros()).div_ceil(8) as usize;
        out.extend_from_slice(&lo.to_le_bytes());
        out.push(width as u8);
        values.for_each(|v| out.extend_from_slice(&(v - lo).to_le_bytes()[..width]));
        // Each number is read as eight bytes.
        out.extend_from_slice(&[0; 8]);
    }

    fn read(from: &mut &'a [u8], count: usize) -> Option<Column<'a>> {
        let (base, rest) = from.split_first_chunk()?;
        let (&width, rest) = rest.split_first()?;
        let width = width as usize;
        let (data, rest) = rest.split_at_checked(count.checked_mul(width)?.checked_add(8)?)?;
        *from = rest;
        let mask = if width == 0 { 0 } else { u64::MAX.checked_shr(64 - 8 * u32::try_from(width).ok().filter(|w| *w <= 8)?)? };
        Some(Column { base: u64::from_le_bytes(*base), mask, width, data })
    }

    #[inline]
    fn at(&self, i: usize) -> u64 {
        let at = i * self.width;
        let v = u64::from_le_bytes(self.data[at..at + 8].try_into().unwrap());
        self.base.wrapping_add(v & self.mask)
    }
}

impl Store {
    /// The image of a store filled once, where key and index are the same and
    /// nothing was removed. `key` says what it is the image of.
    pub fn image(&self, key: u64) -> Image {
        let recs = self.recs.get(FIRST..).unwrap_or_default();
        let mut head = (recs.len() as u32).to_le_bytes().to_vec();
        Column::write(&mut head, recs.iter().map(|x| x.size));
        Column::write(&mut head, recs.iter().map(|x| x.mtime));
        Column::write(&mut head, recs.iter().map(|x| x.ctime >> 32));
        let mut names = vec![0u8];
        let mut out = Vec::with_capacity(recs.len() * (FIXED + 24));
        recs.iter().for_each(|x| out.extend_from_slice(&x.parent.to_le_bytes()));
        recs.iter().for_each(|x| out.extend_from_slice(&x.attrs.to_le_bytes()));
        recs.iter().zip(0u32..).for_each(|(x, i)| out.extend_from_slice(&(x.ctime as u32).wrapping_sub(i).to_le_bytes()));
        for x in recs {
            let name = self.name_at(x.name);
            out.extend_from_slice(&(name.len() as u16).to_le_bytes());
            out.extend_from_slice(name.as_bytes());
            names.extend_from_slice(name.to_lowercase().as_bytes());
            names.push(0);
        }
        let text = out.len() - recs.len() * FIXED;
        let bytes = ((recs.len() + FIRST) * std::mem::size_of::<Rec>() + text + 4) as u64;
        Image { names: seal(names_key(key), &[], &names), entries: seal(entries_key(key), &head, &out), bytes }
    }

    /// A store without memory of its own, for `fill`.
    pub fn blank() -> Store {
        let mut s = Store::with_capacity(0, "", 0, 0);
        (s.recs, s.keys, s.kinds, s.arena, s.shared) = (Vec::new(), Vec::new(), Vec::new(), Vec::new(), None);
        s
    }

    /// Makes this a store for searching only, from the entries of an image and
    /// with `top` as the name of the archive; `time` gives the time to use for
    /// the attributes and the time of an entry. The store keeps the memory it
    /// has; a blank one takes exactly what it needs. False for a damaged image,
    /// after which it has no records.
    pub fn fill(&mut self, key: u64, entries: &[u8], buf: &mut Vec<u8>, top: &str, time: impl Fn(u32, u64) -> u64) -> bool {
        self.recs.clear();
        self.arena.clear();
        let done = checked(entries_key(key), entries).and_then(|d| self.fill_records(d, buf, top, time)).is_some();
        if !done {
            self.recs.clear();
            self.arena.clear();
        }
        self.live = self.recs.len() as u64;
        done
    }

    fn fill_records(&mut self, data: &[u8], buf: &mut Vec<u8>, top: &str, time: impl Fn(u32, u64) -> u64) -> Option<()> {
        let (count, mut data) = data.split_first_chunk()?;
        let count = u32::from_le_bytes(*count) as usize;
        let mut columns = || Column::read(&mut data, count);
        let (sizes, times, high): (Column, Column, Column) = (columns()?, columns()?, columns()?);
        let (fixed, text) = unpack(data, buf)?.split_at_checked(count.checked_mul(FIXED)?)?;
        let top = top.get(..top.len().min(u16::MAX as usize))?;
        let (records, bytes) = (count + FIRST, text.len() + top.len() + 4);
        u32::try_from(bytes).ok()?;
        if self.recs.capacity() == 0 {
            self.recs.reserve_exact(records);
            self.arena.reserve_exact(bytes);
        }
        // The names first, so that their offsets are those in the image.
        self.arena.extend_from_slice(text);
        self.arena.extend_from_slice(&[0, 0]);
        self.arena.extend_from_slice(&(top.len() as u16).to_le_bytes());
        self.arena.extend_from_slice(top.as_bytes());
        let name = text.len() as u32;
        self.recs.push(Rec { parent: 0, name, attrs: ATTR_DIRECTORY, ..EMPTY });
        self.recs.push(Rec { parent: 0, name: name + 2, attrs: ATTR_DIRECTORY, ..EMPTY });
        let (parents, rest) = fixed.split_at(count * 4);
        let (attrs, low) = rest.split_at(count * 4);
        let word = |c: &[u8]| u32::from_le_bytes(c.try_into().unwrap());
        // Names shorter than 128 bytes have ASCII lengths too, so this is
        // nearly always settled at once.
        let ascii = text.is_ascii();
        let mut at = 0;
        for (i, ((parent, attrs), low)) in parents.chunks_exact(4).zip(attrs.chunks_exact(4)).zip(low.chunks_exact(4)).enumerate() {
            let len = u16::from_le_bytes(text.get(at..at + 2)?.try_into().ok()?) as usize;
            let name = text.get(at + 2..at + 2 + len)?;
            if !ascii {
                std::str::from_utf8(name).ok()?;
            }
            let (parent, attrs) = (word(parent), word(attrs));
            if parent < TOP || parent as usize >= records {
                return None;
            }
            let ctime = high.at(i) << 32 | word(low).wrapping_add(i as u32) as u64;
            self.recs.push(Rec { size: sizes.at(i), mtime: time(attrs, times.at(i)), ctime, parent, name: at as u32, attrs, sec: 0 });
            at += 2 + len;
        }
        (at == text.len()).then_some(())
    }
}

fn names_key(key: u64) -> u64 {
    key << 1
}

fn entries_key(key: u64) -> u64 {
    key << 1 | 1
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

    fn filled(s: &mut Store, entries: &[u8], top: &str) -> bool {
        s.fill(9, entries, &mut Vec::new(), top, |_, t| t)
    }

    #[test]
    fn an_image_gives_the_same_records() {
        let mut s = sample();
        for (k, size, ctime) in [(5, 0, 0), (6, u64::MAX / 4, u64::MAX), (7, 300, 7 << 32 | 1)] {
            s.set(k, Some(&Entry { parent: TOP, name: "n".into(), size, mtime: 0, ctime, attrs: 0, sec: 0 }));
        }
        let i = s.image(9);
        let mut buf = vec![7; 100];
        assert_eq!(names(9, &i.names, &mut buf).unwrap(), "\0docs\0\u{e4}pfel.txt\0b.txt\0n\0n\0n\0".as_bytes());
        let mut t = Store::blank();
        assert!(filled(&mut t, &i.entries, ""));
        assert_eq!(t.memory_bytes(), i.bytes, "what it takes is known before");
        // Again, in the memory it has.
        assert!(filled(&mut t, &i.entries, r"R:\moved.zip"));
        let mut p = String::new();
        assert!(t.full_path(3, &mut p));
        assert_eq!(p, "R:\\moved.zip\\Docs\\\u{c4}pfel.TXT");
        for r in 2..8 {
            let (a, b) = (s.get(r).unwrap(), t.get(r).unwrap());
            assert_eq!((a.size, a.mtime, a.ctime, a.parent, a.attrs, s.name(r)), (b.size, b.mtime, b.ctime, b.parent, b.attrs, t.name(r)));
        }
        assert_eq!(t.get(2).unwrap().size, 11, "a folder keeps its total");
        assert_eq!((t.recs.len(), t.live), (8, 8));
        assert!(t.fill(9, &i.entries, &mut buf, "", |attrs, t| t + attrs as u64));
        assert_eq!(t.get(4).unwrap().mtime, 11 + (1 << 21), "times go through the caller");
        let none = Store::new(0, "", 1).image(9);
        assert!(filled(&mut t, &none.entries, "x") && t.recs.len() == 2);
    }

    /// Issue 509: also a change that still unpacks to the same length.
    #[test]
    fn damaged_images_are_refused() {
        let i = sample().image(9);
        let (mut buf, mut s) = (Vec::new(), Store::blank());
        let mut reads = |half: usize, key: u64, d: &[u8]| if half == 0 { names(key, d, &mut buf).is_some() } else { s.fill(key, d, &mut buf, "x", |_, t| t) };
        for (half, data) in [&i.names, &i.entries].into_iter().enumerate() {
            assert!(reads(half, 9, data));
            assert!(!reads(1 - half, 9, data), "the other half");
            assert!(!reads(half, 8, data), "of another archive");
            for n in 0..data.len() {
                assert!(!reads(half, 9, &data[..n]), "cut at {n}");
                for bit in 0..8 {
                    let mut d = data.clone();
                    d[n] ^= 1 << bit;
                    assert!(!reads(half, 9, &d), "bit {bit} of {n}");
                }
            }
        }
        // Data that passes the check but makes no sense is no danger either.
        let raw = &i.entries[8..];
        let mut p = String::new();
        for n in 0..raw.len() {
            for x in [0x01, 0x80, 0x95, 0xff] {
                let mut d = raw.to_vec();
                d[n] ^= x;
                s.recs.clear();
                s.arena.clear();
                if s.fill_records(&d, &mut buf, "x", |_, t| t).is_some() {
                    (0..s.recs.len() as u32).for_each(|r| {
                        s.full_path(r, &mut p);
                    });
                }
            }
        }
    }
}
