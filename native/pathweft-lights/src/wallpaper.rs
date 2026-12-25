//! AMB-12: the Windows wallpaper of the main display, placed as Windows places it. It is shown until something moves, and for as
//! long as nothing else is there. After OfficeWallpaper.h of Darkaxt/OpenRGB-Ambient at 2fb7f47.
use crate::{config::refused, sample::Picture, source::Rect};
use std::io;
use windows::{
    core::{w, Result, PCWSTR, PWSTR},
    Win32::{
        Foundation::GENERIC_READ,
        Graphics::Imaging::{
            CLSID_WICImagingFactory, GUID_WICPixelFormat32bppBGR, IWICBitmapFrameDecode, IWICImagingFactory, WICConvertBitmapSource,
            WICDecodeMetadataCacheOnDemand,
        },
        System::{
            Com::{CoCreateInstance, CoTaskMemFree, StructuredStorage::{PropVariantClear, PROPVARIANT}, CLSCTX_ALL, CLSCTX_INPROC_SERVER},
            Variant::VT_UI2,
        },
        UI::Shell::{
            DesktopWallpaper, IDesktopWallpaper, DESKTOP_WALLPAPER_POSITION, DWPOS_CENTER, DWPOS_FIT, DWPOS_SPAN, DWPOS_STRETCH, DWPOS_TILE,
        },
    },
};

/// A picture larger than this is not read: 256 million pixels.
const MOST_PIXELS: u64 = 1 << 28;

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Position {
    Centre,
    Tile,
    Stretch,
    Fit,
    Fill,
    Span,
}

impl From<DESKTOP_WALLPAPER_POSITION> for Position {
    fn from(of: DESKTOP_WALLPAPER_POSITION) -> Self {
        match of {
            DWPOS_CENTER => Self::Centre,
            DWPOS_TILE => Self::Tile,
            DWPOS_STRETCH => Self::Stretch,
            DWPOS_FIT => Self::Fit,
            DWPOS_SPAN => Self::Span,
            _ => Self::Fill,
        }
    }
}

/// The part of the wallpaper that is on `display`. `desktop` is the place of all displays together, over which a picture is
/// tiled or spanned. No image: the background colour (blue, green, red) alone.
pub fn place(image: Option<&Picture>, display: Rect, desktop: Rect, position: Position, background: [u8; 3]) -> io::Result<Picture> {
    if display.is_empty() || desktop.is_empty() {
        return Err(refused("the display has no size"));
    }
    let (width, height) = (display.width() as usize, display.height() as usize);
    let [b, g, r] = background;
    let mut pixels = [b, g, r, 255].repeat(width * height);
    if let Some(image) = image {
        if image.width == 0 || image.height == 0 || image.pixels.len() as u64 != u64::from(image.width) * u64::from(image.height) * 4 {
            return Err(refused("the wallpaper is not complete"));
        }
        let whole = matches!(position, Position::Tile | Position::Span);
        let area = if whole { desktop } else { display };
        let (w, h) = (f64::from(image.width), f64::from(image.height));
        let (aw, ah) = (f64::from(area.width()), f64::from(area.height()));
        // the size the image is shown in, in the middle of the area
        let (sw, sh) = match position {
            Position::Centre | Position::Tile => (w, h),
            Position::Stretch => (aw, ah),
            Position::Fit => (w * (aw / w).min(ah / h), h * (aw / w).min(ah / h)),
            Position::Fill | Position::Span => (w * (aw / w).max(ah / h), h * (aw / w).max(ah / h)),
        };
        let tile = position == Position::Tile;
        let axis = |count: usize, display: i32, area: i32, room: f64, shown: f64, size: u32| -> Vec<Option<Mix>> {
            let from = f64::from(display - area) - if tile { 0.0 } else { (room - shown) / 2.0 };
            (0..count).map(|i| mix(from + i as f64 + 0.5, shown, size, tile)).collect()
        };
        let across = axis(width, display.0, area.0, aw, sw, image.width);
        let down = axis(height, display.1, area.1, ah, sh, image.height);
        let line = image.width as usize * 4;
        for (row, y) in pixels.chunks_exact_mut(width * 4).zip(&down) {
            let Some(y) = y else { continue };
            let (upper, lower) = (&image.pixels[y.first * line..][..line], &image.pixels[y.second * line..][..line]);
            for (pixel, x) in row.chunks_exact_mut(4).zip(&across) {
                let Some(x) = x else { continue };
                for (c, out) in pixel[..3].iter_mut().enumerate() {
                    let at = |line: &[u8]| f32::from(line[x.first * 4 + c]) * (1.0 - x.part) + f32::from(line[x.second * 4 + c]) * x.part;
                    *out = (at(upper) * (1.0 - y.part) + at(lower) * y.part).round() as u8;
                }
            }
        }
    }
    Ok(Picture { width: width as u32, height: height as u32, pixels })
}

/// Two neighbours in the image and how much of the second there is.
struct Mix {
    first: usize,
    second: usize,
    part: f32,
}

/// `at`: a pixel's middle, from the edge of the shown image. `None`: beside the image.
fn mix(at: f64, shown: f64, size: u32, tile: bool) -> Option<Mix> {
    let at = if tile { at.rem_euclid(shown) } else { at };
    if at < 0.0 || at >= shown {
        return None;
    }
    let from = (at / shown * f64::from(size) - 0.5).clamp(0.0, f64::from(size - 1));
    let first = from as usize;
    Some(Mix { first, second: (first + 1).min(size as usize - 1), part: (from - first as f64) as f32 })
}

/// Turns a photo upright, as its camera noted it (1 to 8).
pub fn upright(of: Picture, noted: u16) -> Picture {
    if !(2..=8).contains(&noted) {
        return of;
    }
    let (w, h) = (of.width as usize, of.height as usize);
    let (width, height) = if noted >= 5 { (h, w) } else { (w, h) };
    let mut pixels = Vec::with_capacity(of.pixels.len());
    for y in 0..height {
        for x in 0..width {
            let (sx, sy) = match noted {
                2 => (w - 1 - x, y),
                3 => (w - 1 - x, h - 1 - y),
                4 => (x, h - 1 - y),
                5 => (y, x),
                6 => (y, h - 1 - x),
                7 => (w - 1 - y, h - 1 - x),
                _ => (w - 1 - y, x),
            };
            pixels.extend(&of.pixels[(sy * w + sx) * 4..][..4]);
        }
    }
    Picture { width: width as u32, height: height as u32, pixels }
}

/// A text Windows has made for the caller.
struct Text(PWSTR);

impl Text {
    fn is_empty(&self) -> bool {
        // SAFETY: a text ends with a zero
        self.0.is_null() || unsafe { *self.0 .0 } == 0
    }
}

impl Drop for Text {
    fn drop(&mut self) {
        // SAFETY: Windows made it for us, and nobody else uses it
        unsafe { CoTaskMemFree(Some(self.0 .0.cast_const().cast())) };
    }
}

/// The wallpaper of the display at this place now. The thread has COM.
pub fn read(display: Rect) -> io::Result<Picture> {
    // SAFETY: every text and object is used only while it is there
    unsafe {
        let shell: IDesktopWallpaper = CoCreateInstance(&DesktopWallpaper, None, CLSCTX_ALL)?;
        let (mut desktop, mut ours): (Option<Rect>, _) = (None, None);
        for n in 0..shell.GetMonitorDevicePathCount()? {
            let id = Text(shell.GetMonitorDevicePathAt(n)?);
            // a display that was there once has no place
            let Ok(r) = shell.GetMonitorRECT(PCWSTR(id.0 .0)) else { continue };
            let at = Rect(r.left, r.top, r.right, r.bottom);
            if at.is_empty() {
                continue;
            }
            desktop = Some(desktop.map_or(at, |d| Rect(d.0.min(at.0), d.1.min(at.1), d.2.max(at.2), d.3.max(at.3))));
            if at == display {
                ours = Some(id);
            }
        }
        let (Some(desktop), Some(id)) = (desktop, ours) else { return Err(refused("the main display has no wallpaper")) };
        let path = Text(shell.GetWallpaper(PCWSTR(id.0 .0))?);
        let colour = shell.GetBackgroundColor()?.0;
        let background = [(colour >> 16) as u8, (colour >> 8) as u8, colour as u8];
        let image = if path.is_empty() { None } else { Some(decode(PCWSTR(path.0 .0))?) };
        place(image.as_ref(), display, desktop, shell.GetPosition()?.into(), background)
    }
}

/// # Safety
/// `path` is a text that ends with a zero.
unsafe fn decode(path: PCWSTR) -> io::Result<Picture> {
    // SAFETY: the buffer has the size of the picture
    unsafe {
        let factory: IWICImagingFactory = CoCreateInstance(&CLSID_WICImagingFactory, None, CLSCTX_INPROC_SERVER)?;
        let frame = factory.CreateDecoderFromFilename(path, None, GENERIC_READ, WICDecodeMetadataCacheOnDemand)?.GetFrame(0)?;
        let plain = WICConvertBitmapSource(&GUID_WICPixelFormat32bppBGR, &frame)?;
        let (mut width, mut height) = (0, 0);
        plain.GetSize(&mut width, &mut height)?;
        if width == 0 || height == 0 || u64::from(width) * u64::from(height) > MOST_PIXELS {
            return Err(refused("the wallpaper has an impossible size"));
        }
        let mut pixels = vec![0; width as usize * height as usize * 4];
        plain.CopyPixels(std::ptr::null(), width * 4, &mut pixels)?;
        Ok(upright(Picture { width, height, pixels }, orientation(&frame).unwrap_or(1)))
    }
}

/// How the camera was held, for JPEG and TIFF files that say so.
fn orientation(frame: &IWICBitmapFrameDecode) -> Result<u16> {
    // SAFETY: the value is read by its own type and given back
    unsafe {
        let notes = frame.GetMetadataQueryReader()?;
        let mut value = PROPVARIANT::default();
        notes
            .GetMetadataByName(w!("/app1/ifd/{ushort=274}"), &mut value)
            .or_else(|_| notes.GetMetadataByName(w!("/ifd/{ushort=274}"), &mut value))?;
        let inner = &value.Anonymous.Anonymous;
        let noted = if inner.vt == VT_UI2 { inner.Anonymous.uiVal } else { 1 };
        PropVariantClear(&mut value)?;
        Ok(noted)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    const RED: [u8; 4] = [0, 0, 255, 255];
    const GREEN: [u8; 4] = [0, 255, 0, 255];
    const BLUE: [u8; 4] = [255, 0, 0, 255];
    const BACK: [u8; 3] = [0, 255, 0];

    /// Left half red, right half blue.
    fn halves() -> Picture {
        Picture { width: 4, height: 2, pixels: [RED, RED, BLUE, BLUE, RED, RED, BLUE, BLUE].concat() }
    }

    fn at(of: &Picture, x: usize, y: usize) -> [u8; 4] {
        of.pixels[(y * of.width as usize + x) * 4..][..4].try_into().unwrap()
    }

    fn placed(image: &Picture, display: Rect, desktop: Rect, position: Position) -> Picture {
        place(Some(image), display, desktop, position, BACK).unwrap()
    }

    #[test]
    fn the_picture_lies_where_windows_puts_it() {
        let two = Rect(0, 0, 2, 2);
        let four = Rect(0, 0, 4, 4);
        let span = placed(&halves(), two, Rect(-2, 0, 2, 2), Position::Span);
        assert_eq!([at(&span, 0, 0), at(&span, 1, 1)], [BLUE, BLUE]);
        let dot = Picture { width: 1, height: 1, pixels: RED.to_vec() };
        let centre = placed(&dot, Rect(0, 0, 3, 3), Rect(0, 0, 3, 3), Position::Centre);
        assert_eq!([at(&centre, 1, 1), at(&centre, 0, 0)], [RED, GREEN]);
        let fit = placed(&halves(), four, four, Position::Fit);
        assert_eq!([at(&fit, 0, 0), at(&fit, 0, 1), at(&fit, 3, 2), at(&fit, 3, 3)], [GREEN, RED, BLUE, GREEN]);
        let fill = placed(&halves(), two, two, Position::Fill);
        assert_eq!([at(&fill, 0, 0), at(&fill, 1, 0)], [RED, BLUE]);
        let stretch = placed(&halves(), four, four, Position::Stretch);
        assert_eq!([at(&stretch, 0, 0), at(&stretch, 3, 3)], [RED, BLUE]);
        let tile = placed(&halves(), Rect(0, 0, 4, 2), Rect(-2, 0, 4, 2), Position::Tile);
        assert_eq!([at(&tile, 0, 0), at(&tile, 3, 1)], [BLUE, RED]);
    }

    #[test]
    fn a_plain_colour_is_a_wallpaper_too_and_a_broken_picture_is_none() {
        let two = Rect(0, 0, 2, 2);
        assert_eq!(place(None, two, two, Position::Fill, BACK).unwrap().pixels, GREEN.repeat(4));
        let broken = Picture { width: 2, height: 2, pixels: vec![0; 3] };
        assert!(place(Some(&broken), two, two, Position::Fill, BACK).is_err());
        assert!(place(None, Rect(0, 0, 0, 2), two, Position::Fill, BACK).is_err());
    }

    #[test]
    fn photos_are_turned_upright() {
        // 1 2 3
        // 4 5 6
        let photo = || Picture { width: 3, height: 2, pixels: (1..=6).flat_map(|n| [n; 4]).collect() };
        let turned = |noted| {
            let p = upright(photo(), noted);
            (p.width, p.pixels.chunks(4).map(|c| c[0]).collect::<Vec<_>>())
        };
        assert_eq!(turned(1), (3, vec![1, 2, 3, 4, 5, 6]));
        assert_eq!(turned(2), (3, vec![3, 2, 1, 6, 5, 4]));
        assert_eq!(turned(3), (3, vec![6, 5, 4, 3, 2, 1]));
        assert_eq!(turned(4), (3, vec![4, 5, 6, 1, 2, 3]));
        assert_eq!(turned(5), (2, vec![1, 4, 2, 5, 3, 6]));
        assert_eq!(turned(6), (2, vec![4, 1, 5, 2, 6, 3]));
        assert_eq!(turned(7), (2, vec![6, 3, 5, 2, 4, 1]));
        assert_eq!(turned(8), (2, vec![3, 6, 2, 5, 1, 4]));
        assert_eq!(turned(9), turned(1));
    }

    #[test]
    fn a_picture_file_is_read_with_the_parts_of_windows() {
        let _com = crate::thread::Com::new();
        let path = std::env::temp_dir().join(format!("pathweft-lights-wallpaper-{}.png", std::process::id()));
        std::fs::write(&path, crate::capture::png(&halves()).unwrap()).unwrap();
        let wide: Vec<u16> = std::os::windows::ffi::OsStrExt::encode_wide(path.as_os_str()).chain([0]).collect();
        // SAFETY: the text ends with a zero
        let read = unsafe { decode(PCWSTR(wide.as_ptr())) }.unwrap();
        std::fs::remove_file(&path).unwrap();
        assert_eq!((read.width, read.height), (4, 2));
        assert_eq!([at(&read, 0, 0)[..3].to_vec(), at(&read, 3, 1)[..3].to_vec()], [RED[..3].to_vec(), BLUE[..3].to_vec()]);
        // SAFETY: as above
        assert!(unsafe { decode(w!("C:\\nothing\\there.png")) }.is_err());
    }
}
