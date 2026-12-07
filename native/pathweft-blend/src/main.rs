//! Pathweft's .blend preview converter.
//!
//! `pathweft-blend glb <in.blend> <out.glb>` evaluates the file's scene and writes a GLB that the
//! F3D preview renders. `pathweft-blend thumbnail <in.blend> <out.png>` writes the preview image
//! Blender embeds in the file, which the preview shows when the scene cannot be converted.
//!
//! Exit codes: 0 written, 1 usage or I/O error, 2 the file could not be parsed, 3 nothing to write
//! (no geometry, or no embedded thumbnail). The reason is printed on stderr.

use std::fs;
use std::path::Path;
use std::process::ExitCode;

use blend_dna::{BlendFile, ParseOptions, Thumbnail};
use blend_eval::{evaluate_scene, export_glb, EvalOptions};
use blend_scene::extract_scene;

#[derive(Debug, PartialEq)]
enum Failure {
    Usage(String),
    Io(String),
    Parse(String),
    Empty(String),
}

impl Failure {
    fn code(&self) -> u8 {
        match self {
            Failure::Usage(_) | Failure::Io(_) => 1,
            Failure::Parse(_) => 2,
            Failure::Empty(_) => 3,
        }
    }

    fn message(&self) -> &str {
        match self {
            Failure::Usage(m) | Failure::Io(m) | Failure::Parse(m) | Failure::Empty(m) => m,
        }
    }
}

fn parse(bytes: &[u8]) -> Result<BlendFile, Failure> {
    BlendFile::parse(bytes, &ParseOptions::default()).map_err(|e| Failure::Parse(format!("not a readable .blend file: {e}")))
}

/// Converts the file's scene into GLB bytes. A scene without any drawable geometry is reported
/// as empty, so the caller can fall back to the embedded thumbnail.
fn to_glb(bytes: &[u8]) -> Result<Vec<u8>, Failure> {
    let file = parse(bytes)?;
    let ir = extract_scene(&file, 0.0);
    let eval = evaluate_scene(ir, &EvalOptions::default());
    if eval.manifest.draw_calls.is_empty() {
        return Err(Failure::Empty("the file has no mesh geometry this converter can show".into()));
    }
    Ok(export_glb(&eval))
}

/// Encodes the file's embedded preview as a PNG.
fn to_thumbnail_png(bytes: &[u8]) -> Result<Vec<u8>, Failure> {
    let file = parse(bytes)?;
    let thumb = file
        .thumbnail()
        .ok_or_else(|| Failure::Empty("the file was saved without a preview image".into()))?;
    Ok(encode_png(&thumb))
}

fn encode_png(t: &Thumbnail) -> Vec<u8> {
    let row = t.width as usize * 4;
    let mut raw = Vec::with_capacity((row + 1) * t.height as usize);
    for y in 0..t.height as usize {
        raw.push(0); // filter: none
        raw.extend_from_slice(&t.rgba[y * row..(y + 1) * row]);
    }
    let mut ihdr = Vec::with_capacity(13);
    ihdr.extend_from_slice(&t.width.to_be_bytes());
    ihdr.extend_from_slice(&t.height.to_be_bytes());
    ihdr.extend_from_slice(&[8, 6, 0, 0, 0]); // 8-bit RGBA, deflate, no filter set, no interlace
    let mut png = b"\x89PNG\r\n\x1a\n".to_vec();
    chunk(&mut png, b"IHDR", &ihdr);
    chunk(&mut png, b"IDAT", &miniz_oxide::deflate::compress_to_vec_zlib(&raw, 6));
    chunk(&mut png, b"IEND", &[]);
    png
}

fn chunk(out: &mut Vec<u8>, kind: &[u8; 4], data: &[u8]) {
    out.extend_from_slice(&(data.len() as u32).to_be_bytes());
    let start = out.len();
    out.extend_from_slice(kind);
    out.extend_from_slice(data);
    let crc = crc32(&out[start..]);
    out.extend_from_slice(&crc.to_be_bytes());
}

fn crc32(data: &[u8]) -> u32 {
    let mut crc = 0xFFFF_FFFFu32;
    for &b in data {
        crc ^= b as u32;
        for _ in 0..8 {
            crc = if crc & 1 != 0 { (crc >> 1) ^ 0xEDB8_8320 } else { crc >> 1 };
        }
    }
    !crc
}

/// Writes through a sibling temporary file, so a reader never sees a partial output.
fn write_atomic(path: &Path, data: &[u8]) -> Result<(), Failure> {
    let tmp = path.with_extension("part");
    fs::write(&tmp, data).map_err(|e| Failure::Io(format!("cannot write {}: {e}", tmp.display())))?;
    fs::rename(&tmp, path).map_err(|e| {
        let _ = fs::remove_file(&tmp);
        Failure::Io(format!("cannot write {}: {e}", path.display()))
    })
}

fn run(args: &[String]) -> Result<(), Failure> {
    let [mode, input, output] = args else {
        return Err(Failure::Usage("usage: pathweft-blend glb|thumbnail <in.blend> <out>".into()));
    };
    let bytes = fs::read(input).map_err(|e| Failure::Io(format!("cannot read {input}: {e}")))?;
    // The vendored evaluator is not built for hostile files: a panic is a failed conversion,
    // reported like any other, never a crash dialog.
    let converted = std::panic::catch_unwind(|| match mode.as_str() {
        "glb" => to_glb(&bytes),
        "thumbnail" => to_thumbnail_png(&bytes),
        other => Err(Failure::Usage(format!("unknown mode {other}"))),
    })
    .unwrap_or_else(|_| Err(Failure::Parse("the converter could not read this file".into())))?;
    write_atomic(Path::new(output), &converted)
}

fn main() -> ExitCode {
    std::panic::set_hook(Box::new(|_| {}));
    let args: Vec<String> = std::env::args().skip(1).collect();
    match run(&args) {
        Ok(()) => ExitCode::SUCCESS,
        Err(f) => {
            eprintln!("{}", f.message());
            ExitCode::from(f.code())
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use blend_dna::synth::SynthBlendBuilder;

    fn blend(with_thumbnail: bool) -> Vec<u8> {
        let mut b = SynthBlendBuilder::new_v1_blender5(500);
        b.add_struct("ID", 64, vec![("char", "name[64]")]);
        if with_thumbnail {
            let mut t = Vec::new();
            t.extend_from_slice(&2i32.to_le_bytes());
            t.extend_from_slice(&2i32.to_le_bytes());
            // Stored bottom row first: red, green; then blue, white.
            t.extend_from_slice(&[255, 0, 0, 255, 0, 255, 0, 255]);
            t.extend_from_slice(&[0, 0, 255, 255, 255, 255, 255, 255]);
            b.add_block(*b"TEST", 0, 0, 1, t);
        }
        b.build()
    }

    fn png_chunks(png: &[u8]) -> Vec<([u8; 4], Vec<u8>)> {
        assert_eq!(&png[..8], b"\x89PNG\r\n\x1a\n");
        let mut out = Vec::new();
        let mut p = 8;
        while p < png.len() {
            let len = u32::from_be_bytes(png[p..p + 4].try_into().unwrap()) as usize;
            let kind: [u8; 4] = png[p + 4..p + 8].try_into().unwrap();
            let data = png[p + 8..p + 8 + len].to_vec();
            let crc = u32::from_be_bytes(png[p + 8 + len..p + 12 + len].try_into().unwrap());
            assert_eq!(crc, crc32(&png[p + 4..p + 8 + len]), "chunk CRC");
            out.push((kind, data));
            p += 12 + len;
        }
        out
    }

    #[test]
    fn crc32_matches_the_standard_check_value() {
        assert_eq!(crc32(b"123456789"), 0xCBF4_3926);
    }

    #[test]
    fn thumbnail_becomes_a_top_to_bottom_rgba_png() {
        let png = to_thumbnail_png(&blend(true)).expect("png");
        let chunks = png_chunks(&png);
        let kinds: Vec<_> = chunks.iter().map(|c| c.0).collect();
        assert_eq!(kinds, vec![*b"IHDR", *b"IDAT", *b"IEND"]);
        assert_eq!(&chunks[0].1[..8], &[0, 0, 0, 2, 0, 0, 0, 2]);
        assert_eq!(&chunks[0].1[8..], &[8, 6, 0, 0, 0]);
        let raw = miniz_oxide::inflate::decompress_to_vec_zlib(&chunks[1].1).expect("zlib");
        assert_eq!(
            raw,
            vec![0, 0, 0, 255, 255, 255, 255, 255, 255, 0, 255, 0, 0, 255, 0, 255, 0, 255]
        );
    }

    #[test]
    fn a_file_without_a_preview_reports_empty() {
        assert_eq!(to_thumbnail_png(&blend(false)).unwrap_err().code(), 3);
    }

    #[test]
    fn a_scene_without_geometry_reports_empty() {
        assert_eq!(to_glb(&blend(true)).unwrap_err().code(), 3);
    }

    #[test]
    fn a_non_blend_file_reports_a_parse_failure() {
        assert_eq!(to_glb(b"not a blend file").unwrap_err().code(), 2);
        assert_eq!(to_thumbnail_png(b"").unwrap_err().code(), 2);
    }

    #[test]
    fn run_writes_the_output_and_rejects_bad_usage() {
        let dir = std::env::temp_dir().join(format!("pathweft-blend-test-{}", std::process::id()));
        fs::create_dir_all(&dir).unwrap();
        let input = dir.join("in.blend");
        let output = dir.join("out.png");
        fs::write(&input, blend(true)).unwrap();
        let s = |p: &Path| p.display().to_string();
        run(&["thumbnail".into(), s(&input), s(&output)]).expect("run");
        assert!(fs::read(&output).unwrap().starts_with(b"\x89PNG"));
        assert!(!output.with_extension("part").exists());
        assert_eq!(run(&["glb".into(), s(&input)]).unwrap_err().code(), 1);
        assert_eq!(run(&["mesh".into(), s(&input), s(&output)]).unwrap_err().code(), 1);
        fs::remove_dir_all(&dir).unwrap();
    }
}
