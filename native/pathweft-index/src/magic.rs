//! COLS-07: a file's content kind from its first bytes (magic signatures,
//! then text sniffing), and whether its extension names another kind.
//!
//! Detection reads one block (`HEAD` bytes): binary formats sign their first
//! bytes, tar signs offset 257, and text formats need a little more to get
//! past a byte-order mark, white space or a comment. Kinds are stored as one
//! byte (`0` not read); the numbers are kept by the saved kinds, so new kinds
//! are only ever appended.

/// How many bytes `detect` looks at.
pub const HEAD: usize = 512;

/// (id, label, family). The index is the stored byte; 0 is "not read".
const KINDS: &[(&str, &str, &str)] = &[
    ("", "", ""),
    ("empty", "Empty", "empty"),
    ("binary", "Binary data", "binary"),
    ("text", "Text", "text"),
    ("html", "HTML", "text"),
    ("xml", "XML", "text"),
    ("svg", "SVG image", "text"),
    ("json", "JSON", "text"),
    ("script", "Script", "text"),
    ("rtf", "Rich text", "document"),
    ("pdf", "PDF document", "document"),
    ("exe", "Windows program", "program"),
    ("elf", "Linux program", "program"),
    ("macho", "Mac program", "program"),
    ("zip", "ZIP archive", "archive"),
    ("office", "Office document", "document"),
    ("opendoc", "OpenDocument", "document"),
    ("epub", "EPUB book", "document"),
    ("7z", "7-Zip archive", "archive"),
    ("rar", "RAR archive", "archive"),
    ("gzip", "Gzip archive", "archive"),
    ("bzip2", "Bzip2 archive", "archive"),
    ("xz", "XZ archive", "archive"),
    ("zstd", "Zstandard archive", "archive"),
    ("cab", "Cabinet archive", "archive"),
    ("tar", "TAR archive", "archive"),
    ("ole", "Compound document", "document"),
    ("png", "PNG image", "image"),
    ("jpeg", "JPEG image", "image"),
    ("gif", "GIF image", "image"),
    ("bmp", "Bitmap image", "image"),
    ("webp", "WebP image", "image"),
    ("tiff", "TIFF image", "image"),
    ("ico", "Icon", "image"),
    ("psd", "Photoshop image", "image"),
    ("heif", "HEIF image", "image"),
    ("mp4", "MP4 media", "video"),
    ("mkv", "Matroska media", "video"),
    ("avi", "AVI video", "video"),
    ("wav", "WAV audio", "audio"),
    ("flac", "FLAC audio", "audio"),
    ("ogg", "Ogg media", "audio"),
    ("mp3", "MP3 audio", "audio"),
    ("font", "Font", "font"),
    ("sqlite", "SQLite database", "database"),
    ("lnk", "Shortcut", "shortcut"),
];

/// The families `magic:` also accepts.
pub const FAMILIES: &[&str] =
    &["program", "archive", "document", "image", "video", "audio", "text", "font", "database", "shortcut", "binary", "empty"];

pub fn kind(id: &str) -> u8 {
    KINDS.iter().position(|k| k.0 == id).expect("known kind") as u8
}

/// The id of a stored kind ("" for 0 or unknown).
pub fn id(k: u8) -> &'static str {
    KINDS.get(k as usize).map_or("", |k| k.0)
}

/// What Pathweft shows for a stored kind.
pub fn label(k: u8) -> &'static str {
    KINDS.get(k as usize).map_or("", |k| k.1)
}

pub fn family(k: u8) -> &'static str {
    KINDS.get(k as usize).map_or("", |k| k.2)
}

/// The kinds a `magic:` argument names: a kind id or a family.
pub fn matching(arg: &str) -> Option<Vec<u8>> {
    let a = arg.to_ascii_lowercase();
    let ks: Vec<u8> = (1..KINDS.len() as u8).filter(|&k| id(k) == a || family(k) == a).collect();
    (!ks.is_empty()).then_some(ks)
}

/// Every kind id and family, for messages.
pub fn names() -> String {
    let mut v: Vec<&str> = KINDS[1..].iter().map(|k| k.0).collect();
    let more: Vec<&str> = FAMILIES.iter().copied().filter(|f| !v.contains(f)).collect();
    v.extend(more);
    v.join(", ")
}

fn u16le(b: &[u8], at: usize) -> Option<usize> {
    Some(u16::from_le_bytes(b.get(at..at + 2)?.try_into().ok()?) as usize)
}

fn u32le(b: &[u8], at: usize) -> Option<u32> {
    Some(u32::from_le_bytes(b.get(at..at + 4)?.try_into().ok()?))
}

/// The content kind of a file of `size` bytes whose first bytes are `head`
/// (up to `HEAD`; fewer when the file is shorter).
pub fn detect(head: &[u8], size: u64) -> u8 {
    if size == 0 {
        return kind("empty");
    }
    let b = &head[..head.len().min(HEAD)];
    let starts = |sig: &[u8]| b.starts_with(sig);
    let at = |off: usize, sig: &[u8]| b.get(off..off + sig.len()) == Some(sig);
    let id = if starts(b"MZ") {
        "exe"
    } else if starts(b"\x7fELF") {
        "elf"
    } else if starts(&[0xFE, 0xED, 0xFA, 0xCE])
        || starts(&[0xFE, 0xED, 0xFA, 0xCF])
        || starts(&[0xCE, 0xFA, 0xED, 0xFE])
        || starts(&[0xCF, 0xFA, 0xED, 0xFE])
        // universal binary; Java classes share the magic but have a large version there
        || (starts(&[0xCA, 0xFE, 0xBA, 0xBE]) && b.get(4..8).is_some_and(|v| u32::from_be_bytes(v.try_into().unwrap()) < 30))
    {
        "macho"
    } else if starts(b"PK\x03\x04") {
        zip_kind(b)
    } else if starts(b"PK\x05\x06") {
        "zip"
    } else if starts(&[0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C]) {
        "7z"
    } else if starts(b"Rar!\x1a\x07") {
        "rar"
    } else if starts(&[0x1F, 0x8B]) {
        "gzip"
    } else if starts(b"BZh") && b.get(3).is_some_and(|c| (b'1'..=b'9').contains(c)) {
        "bzip2"
    } else if starts(&[0xFD, b'7', b'z', b'X', b'Z', 0]) {
        "xz"
    } else if starts(&[0x28, 0xB5, 0x2F, 0xFD]) {
        "zstd"
    } else if starts(b"MSCF") {
        "cab"
    } else if at(257, b"ustar") {
        "tar"
    } else if starts(b"%PDF-") {
        "pdf"
    } else if starts(&[0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1]) {
        "ole"
    } else if starts(b"{\\rtf") {
        "rtf"
    } else if starts(&[0x89, b'P', b'N', b'G', 0x0D, 0x0A, 0x1A, 0x0A]) {
        "png"
    } else if starts(&[0xFF, 0xD8, 0xFF]) {
        "jpeg"
    } else if starts(b"GIF87a") || starts(b"GIF89a") {
        "gif"
    } else if starts(b"BM") && u32le(b, 14).is_some_and(|h| matches!(h, 12 | 40 | 52 | 56 | 64 | 108 | 124)) {
        "bmp"
    } else if starts(b"RIFF") && at(8, b"WEBP") {
        "webp"
    } else if starts(b"RIFF") && at(8, b"WAVE") {
        "wav"
    } else if starts(b"RIFF") && at(8, b"AVI ") {
        "avi"
    } else if starts(b"II*\0") || starts(b"MM\0*") {
        "tiff"
    } else if (starts(&[0, 0, 1, 0]) || starts(&[0, 0, 2, 0])) && u16le(b, 4).is_some_and(|n| n > 0 && n < 256) && b.get(9) == Some(&0) {
        "ico"
    } else if starts(b"8BPS") {
        "psd"
    } else if at(4, b"ftyp") {
        match b.get(8..12) {
            Some(b"heic" | b"heix" | b"hevc" | b"hevx" | b"mif1" | b"msf1" | b"avif" | b"avis") => "heif",
            _ => "mp4",
        }
    } else if starts(&[0x1A, 0x45, 0xDF, 0xA3]) {
        "mkv"
    } else if starts(b"fLaC") {
        "flac"
    } else if starts(b"OggS") {
        "ogg"
    } else if starts(b"ID3") || (mp3_frame(b) && !utf16_text(b)) {
        "mp3"
    } else if starts(&[0, 1, 0, 0, 0]) || starts(b"OTTO") || starts(b"true") || starts(b"wOFF") || starts(b"wOF2") || starts(b"ttcf") {
        "font"
    } else if starts(b"SQLite format 3\0") {
        "sqlite"
    } else if starts(&[0x4C, 0, 0, 0, 0x01, 0x14, 0x02, 0]) {
        "lnk"
    } else {
        text_kind(b)
    };
    kind(id)
}

/// A ZIP's first entry tells Office, OpenDocument and EPUB files apart.
fn zip_kind(b: &[u8]) -> &'static str {
    let (Some(name_len), Some(extra_len)) = (u16le(b, 26), u16le(b, 28)) else { return "zip" };
    let Some(name) = b.get(30..30 + name_len) else { return "zip" };
    if name == b"[Content_Types].xml" || name.starts_with(b"_rels/") || name.starts_with(b"docProps/") || name.starts_with(b"word/") || name.starts_with(b"xl/") || name.starts_with(b"ppt/") {
        return "office";
    }
    if name == b"mimetype" {
        let data = &b[(30 + name_len + extra_len).min(b.len())..];
        if data.starts_with(b"application/epub+zip") {
            return "epub";
        }
        if data.starts_with(b"application/vnd.oasis.opendocument") {
            return "opendoc";
        }
    }
    "zip"
}

/// An MPEG audio frame header without ID3 tags.
fn mp3_frame(b: &[u8]) -> bool {
    let [a, c, d] = [b.first(), b.get(1), b.get(2)].map(|x| x.copied().unwrap_or(0));
    a == 0xFF && c & 0xE0 == 0xE0 && c & 0x06 != 0 && c & 0x18 != 0x08 && d & 0xF0 != 0xF0 && d & 0x0C != 0x0C
}

/// UTF-16 little-endian text: its byte-order mark FF FE also reads as an
/// MPEG audio frame header (MPEG-1 Layer I), so a text file saved as UTF-16
/// was taken for MP3 audio. Audio data after FF FE is not text.
fn utf16_text(b: &[u8]) -> bool {
    b.starts_with(&[0xFF, 0xFE]) && text_kind(b) != "binary"
}

/// Text kinds, or binary data.
fn text_kind(b: &[u8]) -> &'static str {
    // UTF-16 (with a byte-order mark) reads as its low bytes
    let narrowed: Vec<u8>;
    let mut t = b;
    if t.starts_with(&[0xFF, 0xFE]) || t.starts_with(&[0xFE, 0xFF]) {
        let low = if t[0] == 0xFF { 0 } else { 1 };
        narrowed = t[2..].chunks(2).filter_map(|c| c.get(low).copied()).collect();
        t = &narrowed;
    } else if t.starts_with(&[0xEF, 0xBB, 0xBF]) {
        t = &t[3..];
    }
    // the last bytes may cut a UTF-8 sequence; control characters other than
    // white space, form feed and escape mean binary
    let controls = t.iter().filter(|&&c| c < 0x20 && !matches!(c, b'\t' | b'\n' | b'\r' | 0x0C | 0x1B)).count();
    if t.is_empty() || controls * 100 > t.len() {
        return "binary";
    }
    let start = t.iter().position(|c| !c.is_ascii_whitespace()).unwrap_or(t.len());
    let lower: Vec<u8> = t[start..].iter().map(|c| c.to_ascii_lowercase()).collect();
    let has = |needle: &[u8]| lower.windows(needle.len()).any(|w| w == needle);
    if lower.starts_with(b"#!") {
        "script"
    } else if lower.starts_with(b"<?xml") || lower.starts_with(b"<!--") || lower.starts_with(b"<!doctype") || lower.starts_with(b"<") {
        if has(b"<!doctype html") || has(b"<html") || has(b"<head") || has(b"<body") {
            "html"
        } else if has(b"<svg") {
            "svg"
        } else if lower.starts_with(b"<?xml") || lower.starts_with(b"<!--") || lower.starts_with(b"<!doctype") {
            "xml"
        } else if has(b"<script") || has(b"<div") || has(b"<meta") || has(b"<title") || has(b"<p>") || has(b"<a ") || has(b"<iframe") || has(b"<style") {
            "html"
        } else if lower.get(1).is_some_and(|c| c.is_ascii_alphabetic()) {
            "xml"
        } else {
            "text"
        }
    } else if (lower.starts_with(b"{") || lower.starts_with(b"[")) && json_like(&lower[1..]) {
        "json"
    } else {
        "text"
    }
}

/// After `{` or `[`: the next meaningful character could continue JSON.
fn json_like(rest: &[u8]) -> bool {
    match rest.iter().find(|c| !c.is_ascii_whitespace()) {
        None => true,
        Some(c) => matches!(c, b'"' | b'{' | b'[' | b'}' | b']' | b'-' | b'0'..=b'9' | b't' | b'f' | b'n'),
    }
}

/// The kinds an extension allows (`None` for an extension this does not judge).
fn allowed(ext: &str) -> Option<&'static [&'static str]> {
    const TEXT: &[&str] = &["text", "html", "xml", "svg", "json", "script", "empty"];
    Some(match ext {
        "exe" | "dll" | "sys" | "scr" | "cpl" | "ocx" | "efi" | "mui" | "drv" => &["exe"],
        "zip" | "jar" | "apk" | "nupkg" | "vsix" | "xpi" | "appx" | "msix" | "whl" | "aab" => &["zip", "office", "opendoc", "epub"],
        "docx" | "xlsx" | "pptx" | "docm" | "xlsm" | "pptm" | "dotx" | "xltx" | "potx" | "vsdx" => &["office", "zip"],
        "odt" | "ods" | "odp" | "odg" => &["opendoc", "zip"],
        "epub" => &["epub", "zip"],
        "7z" => &["7z"],
        "rar" => &["rar"],
        "gz" | "tgz" => &["gzip"],
        "bz2" | "tbz2" => &["bzip2"],
        "xz" | "txz" => &["xz"],
        "zst" => &["zstd"],
        "cab" => &["cab"],
        "tar" => &["tar"],
        "doc" | "xls" | "ppt" | "msi" | "msg" | "msp" | "vsd" => &["ole"],
        "pdf" => &["pdf"],
        "rtf" => &["rtf"],
        "png" => &["png"],
        "jpg" | "jpeg" | "jfif" | "jpe" => &["jpeg"],
        "gif" => &["gif"],
        "bmp" | "dib" => &["bmp"],
        "webp" => &["webp"],
        "tif" | "tiff" => &["tiff"],
        "ico" | "cur" => &["ico", "png"],
        "psd" => &["psd"],
        "heic" | "heif" | "avif" => &["heif"],
        "mp4" | "m4v" | "mov" | "m4a" | "3gp" | "3g2" => &["mp4"],
        "mkv" | "webm" | "mka" => &["mkv"],
        "avi" => &["avi"],
        "wav" => &["wav"],
        "flac" => &["flac"],
        "ogg" | "oga" | "ogv" | "opus" => &["ogg"],
        "mp3" => &["mp3"],
        "ttf" | "otf" | "woff" | "woff2" | "ttc" => &["font"],
        "sqlite" | "sqlite3" => &["sqlite"],
        "lnk" => &["lnk"],
        "txt" | "md" | "log" | "csv" | "ini" | "cfg" | "conf" | "htm" | "html" | "xhtml" | "xml" | "json" | "js" | "mjs" | "ts"
        | "css" | "ps1" | "psm1" | "bat" | "cmd" | "sh" | "py" | "svg" | "xaml" | "cs" | "rs" | "c" | "h" | "cpp" | "hpp"
        | "yml" | "yaml" | "toml" | "reg" | "vbs" | "url" => TEXT,
        _ => return None,
    })
}

/// When the extension of `name` names another kind than `k` detected, what
/// it would be ("Windows program" for a .exe holding HTML). Unknown extensions, files
/// not read, empty files and unrecognised binary data are never mismatched.
pub fn mismatch(name: &str, k: u8) -> Option<&'static str> {
    let kid = id(k);
    if kid.is_empty() || kid == "empty" || kid == "binary" {
        return None;
    }
    // Lowercase the extension on the stack: every judged extension is short
    // ASCII, so a longer or non-ASCII one is not judged.
    let ext = name.rsplit_once('.')?.1.as_bytes();
    let mut buf = [0u8; 16];
    if ext.len() > buf.len() || !ext.is_ascii() {
        return None;
    }
    let buf = &mut buf[..ext.len()];
    buf.copy_from_slice(ext);
    buf.make_ascii_lowercase();
    let ok = allowed(std::str::from_utf8(buf).ok()?)?;
    if ok.contains(&kid) {
        return None;
    }
    Some(label(kind(ok[0])))
}

#[cfg(test)]
mod tests {
    use super::*;

    fn d(bytes: &[u8]) -> &'static str {
        id(detect(bytes, bytes.len() as u64))
    }

    fn zip_with(first: &str, data: &[u8]) -> Vec<u8> {
        let mut v = b"PK\x03\x04".to_vec();
        v.resize(26, 0);
        v.extend_from_slice(&(first.len() as u16).to_le_bytes());
        v.extend_from_slice(&0u16.to_le_bytes());
        v.extend_from_slice(first.as_bytes());
        v.extend_from_slice(data);
        v
    }

    #[test]
    fn binary_signatures() {
        let mut pe = b"MZ\x90\0".to_vec();
        pe.resize(300, 0);
        assert_eq!(d(&pe), "exe");
        assert_eq!(d(b"\x7fELF\x02\x01\x01"), "elf");
        assert_eq!(d(&[0xCF, 0xFA, 0xED, 0xFE, 7, 0, 0, 1]), "macho");
        assert_eq!(d(&[0xCA, 0xFE, 0xBA, 0xBE, 0, 0, 0, 2]), "macho");
        assert_eq!(d(&[0xCA, 0xFE, 0xBA, 0xBE, 0, 0, 0, 52]), "binary", "a Java class");
        assert_eq!(d(&zip_with("[Content_Types].xml", b"")), "office");
        assert_eq!(d(&zip_with("mimetype", b"application/epub+zip")), "epub");
        assert_eq!(d(&zip_with("mimetype", b"application/vnd.oasis.opendocument.text")), "opendoc");
        assert_eq!(d(&zip_with("readme.txt", b"hello")), "zip");
        assert_eq!(d(&[0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C, 0, 4]), "7z");
        assert_eq!(d(b"Rar!\x1a\x07\x01\x00"), "rar");
        assert_eq!(d(&[0x1F, 0x8B, 8, 0]), "gzip");
        assert_eq!(d(b"BZh91AY&SY"), "bzip2");
        assert_eq!(d(&[0xFD, b'7', b'z', b'X', b'Z', 0, 0]), "xz");
        assert_eq!(d(&[0x28, 0xB5, 0x2F, 0xFD, 4]), "zstd");
        assert_eq!(d(b"MSCF\0\0\0\0"), "cab");
        let mut tar = vec![b'a'; 100];
        tar.resize(257, 0);
        tar.extend_from_slice(b"ustar\x0000");
        tar.resize(512, 0);
        assert_eq!(d(&tar), "tar");
        assert_eq!(d(b"%PDF-1.7\n"), "pdf");
        assert_eq!(d(&[0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1, 0]), "ole");
        assert_eq!(d(b"{\\rtf1\\ansi"), "rtf");
        assert_eq!(d(&[0x89, b'P', b'N', b'G', 0x0D, 0x0A, 0x1A, 0x0A, 0]), "png");
        assert_eq!(d(&[0xFF, 0xD8, 0xFF, 0xE0]), "jpeg");
        assert_eq!(d(b"GIF89a\x01\x00"), "gif");
        let mut bmp = b"BM".to_vec();
        bmp.resize(14, 0);
        bmp.extend_from_slice(&40u32.to_le_bytes());
        assert_eq!(d(&bmp), "bmp");
        assert_eq!(d(b"RIFF\0\0\0\0WEBPVP8 "), "webp");
        assert_eq!(d(b"RIFF\0\0\0\0WAVEfmt "), "wav");
        assert_eq!(d(b"RIFF\0\0\0\0AVI LIST"), "avi");
        assert_eq!(d(b"II*\0\x08\0\0\0"), "tiff");
        assert_eq!(d(&[0, 0, 1, 0, 1, 0, 16, 16, 0, 0]), "ico");
        assert_eq!(d(b"8BPS\0\x01"), "psd");
        assert_eq!(d(b"\0\0\0\x18ftypheic\0\0"), "heif");
        assert_eq!(d(b"\0\0\0\x18ftypisom\0\0"), "mp4");
        assert_eq!(d(&[0x1A, 0x45, 0xDF, 0xA3, 0x9F]), "mkv");
        assert_eq!(d(b"fLaC\0\0\0\x22"), "flac");
        assert_eq!(d(b"OggS\0\x02"), "ogg");
        assert_eq!(d(b"ID3\x04\0\0"), "mp3");
        assert_eq!(d(&[0xFF, 0xFB, 0x90, 0x64]), "mp3");
        assert_eq!(d(&[0, 1, 0, 0, 0, 0x0F, 0, 0x80]), "font");
        assert_eq!(d(b"wOF2\0\x01"), "font");
        assert_eq!(d(b"SQLite format 3\0\x10\0"), "sqlite");
        assert_eq!(d(&[0x4C, 0, 0, 0, 0x01, 0x14, 0x02, 0, 0]), "lnk");
        assert_eq!(d(&[0x00, 0x13, 0x07, 0x01, 0x02, 0x03, 0x04, 0x05]), "binary");
    }

    #[test]
    fn text_kinds() {
        assert_eq!(id(detect(b"", 0)), "empty");
        assert_eq!(d(b"\xEF\xBB\xBF  <!DOCTYPE html><html>"), "html");
        assert_eq!(d(b"<!-- saved from url --><HTML><HEAD>"), "html");
        assert_eq!(d(b"<script>alert(1)</script>"), "html");
        assert_eq!(d(b"<?xml version=\"1.0\"?><svg xmlns="), "svg");
        assert_eq!(d(b"<?xml version=\"1.0\"?><Project>"), "xml");
        assert_eq!(d(b"<Window x:Class=\"A\">"), "xml");
        assert_eq!(d(b"  {\n  \"name\": 1 }"), "json");
        assert_eq!(d(b"[1, 2]"), "json");
        assert_eq!(d(b"{hello there"), "text");
        assert_eq!(d(b"#!/bin/sh\necho hi\n"), "script");
        assert_eq!(d(b"Hello, world.\r\nSecond line\t\n"), "text");
        assert_eq!(d("Ünïcödé text — fine".as_bytes()), "text");
        let utf16: Vec<u8> = [0xFF, 0xFE].into_iter().chain("<html><body>".encode_utf16().flat_map(|u| u.to_le_bytes())).collect();
        assert_eq!(d(&utf16), "html");
        // the owner's case: a UTF-16 .ini (FF FE 5B 00 ...) showed as MP3 audio
        let ini: Vec<u8> = [0xFF, 0xFE].into_iter().chain("[en]
cap_chk_upd=Please Check For Updates
".encode_utf16().flat_map(|u| u.to_le_bytes())).collect();
        assert_eq!(d(&ini), "text");
        assert_eq!(mismatch("Translation.ini", detect(&ini, ini.len() as u64)), None);
        let mut layer1: Vec<u8> = vec![0xFF, 0xFE, 0x90, 0x00];
        layer1.extend((0..200u32).map(|i| (i * 37 % 251) as u8));
        assert_eq!(d(&layer1), "mp3", "MPEG-1 Layer I audio with CRC still reads as MP3");
        assert_eq!(d(b"text\0with\0nulls\0and\x01\x02\x03"), "binary");
    }

    #[test]
    fn extension_mismatch() {
        let html = kind("html");
        assert_eq!(mismatch("setup.exe", html), Some("Windows program"), "the owner's case: an .exe holding HTML");
        assert_eq!(mismatch("page.html", html), None);
        assert_eq!(mismatch("notes.txt", html), None, "any text kind suits a text extension");
        assert_eq!(mismatch("notes.txt", kind("exe")), Some("Text"));
        assert_eq!(mismatch("photo.jpg", kind("png")), Some("JPEG image"));
        assert_eq!(mismatch("report.docx", kind("zip")), None);
        assert_eq!(mismatch("bundle.zip", kind("office")), None);
        assert_eq!(mismatch("thing.unknownext", html), None, "unknown extensions are not judged");
        assert_eq!(mismatch("noextension", html), None);
        assert_eq!(mismatch("app.exe", kind("binary")), None, "unrecognised binary data is not judged");
        assert_eq!(mismatch("app.exe", kind("empty")), None);
        assert_eq!(mismatch("APP.EXE", kind("exe")), None);
        assert_eq!(mismatch("archive.rar", kind("zip")), Some("RAR archive"));
        assert_eq!(mismatch("PHOTO.JpG", kind("png")), Some("JPEG image"), "extension case folds");
        assert!(mismatch("db.sqlite3", kind("exe")).is_some());
        assert_eq!(mismatch("DB.SQLITE3", kind("exe")), mismatch("db.sqlite3", kind("exe")));
        assert_eq!(mismatch("x.averyveryverylongextension", kind("exe")), None, "too long to be judged");
        assert_eq!(mismatch("x.exé", html), None, "non-ASCII extensions are not judged");
        assert_eq!(mismatch("trailingdot.", html), None);
    }

    #[test]
    fn names_and_families() {
        assert_eq!(matching("html"), Some(vec![kind("html")]));
        assert!(matching("image").unwrap().contains(&kind("png")));
        assert!(matching("PROGRAM").unwrap().contains(&kind("exe")));
        assert_eq!(matching("nonsense"), None);
        for k in 1..KINDS.len() as u8 {
            assert!(!label(k).is_empty() && FAMILIES.contains(&family(k)), "{}", id(k));
        }
        assert_eq!(id(0), "");
        assert_eq!(id(250), "");
    }
}
