//! AMB-12, AMB-13, AMB-15: the pictures of one window, from Windows.Graphics.Capture to the colours of the lights.
//! The colours lie ready in a place of their own, so whoever reads them never waits for the graphics card. Closing a capture has
//! been seen to hang for a day in the graphics driver, so a thread that may be lost does it.
use crate::{
    config::{refused, Region, Settings},
    devices::Rgb,
    log::Log,
    sample::{Card, Picture, Sampler},
    source::Rect,
    thread::Com,
    wallpaper,
};
use serde_json::json;
use std::{
    io,
    sync::{
        atomic::{AtomicBool, AtomicU32, Ordering},
        Arc, Mutex, MutexGuard, PoisonError,
    },
    time::{Duration, Instant},
};
use windows::{
    core::{factory, IInspectable, Interface, Ref},
    Foundation::TypedEventHandler,
    Graphics::{
        Capture::{Direct3D11CaptureFramePool, GraphicsCaptureItem, GraphicsCaptureSession},
        DirectX::{Direct3D11::IDirect3DDevice, DirectXPixelFormat},
        SizeInt32,
    },
    Win32::{
        Foundation::HWND,
        Graphics::{Direct3D11::{ID3D11Device, ID3D11Texture2D}, Dxgi::IDXGIDevice},
        System::WinRT::{
            Direct3D11::{CreateDirect3D11DeviceFromDXGIDevice, IDirect3DDxgiInterfaceAccess},
            Graphics::Capture::IGraphicsCaptureItemInterop,
        },
    },
};

/// What a source has given so far.
#[derive(Clone, Debug, Default)]
pub struct Look {
    pub frames: u64,
    pub changed: u64,
    pub passes: u64,
    /// One for each light of the map. Only true once there was a picture.
    pub colours: Arc<[Rgb]>,
    /// The part of the picture each light took its colour from.
    pub used: Arc<[Region]>,
    pub first: Option<Instant>,
    pub last: Option<Instant>,
    pub took: Duration,
    /// The window or the graphics card is gone: a new capture is needed.
    pub closed: bool,
    pub error: Option<String>,
}

/// A small copy of the picture for a page, as a PNG file.
#[derive(Debug, PartialEq, Eq)]
pub struct Preview {
    /// The same number: the same picture with the same settings.
    pub number: u64,
    pub png: Vec<u8>,
}

/// A picture that is looked at: a window's, or the wallpaper's.
/// `look` returns at once. The others wait for the graphics card; `preview` and `grid` are not for the thread of the lights.
pub trait Shot: Send + Sync {
    fn look(&self) -> Look;
    /// Other settings or another map for as many lights, used on the picture that is there.
    fn set(&self, settings: &Settings, regions: &[Region]) -> io::Result<()>;
    fn preview(&self, blur: Option<f64>) -> io::Result<Option<Arc<Preview>>>;
    /// How many previews were encoded on this shot, and how long the last one took in ms. Returns at once, as `look` does.
    fn preview_stats(&self) -> (u64, f64) {
        (0, 0.0)
    }
    /// AMB-35: see `Sampler::grid`.
    fn grid(&self, columns: u32, rows: u32) -> io::Result<Option<Vec<u8>>>;
    /// Ends it without waiting.
    fn retire(self: Arc<Self>);
}

pub trait Camera: Send {
    fn live(&mut self, window: isize, at: Rect, display: Rect, regions: &[Region], settings: &Settings, number: u64) -> io::Result<Arc<dyn Shot>>;
    /// The Windows wallpaper on this display.
    fn still(&mut self, display: Rect, regions: &[Region], settings: &Settings) -> io::Result<Arc<dyn Shot>>;
}

/// The camera of this PC. Its thread has COM and sees true pixels.
pub struct Real {
    pub log: Arc<Log>,
}

fn lock<T>(of: &Mutex<T>) -> MutexGuard<'_, T> {
    of.lock().unwrap_or_else(PoisonError::into_inner)
}

/// The last preview, with the blur it was made with, and what packing took. The thread of the lights asks for these numbers, so they
/// have a lock of their own that nobody holds while a preview is made.
#[derive(Default)]
pub(crate) struct Previews {
    made: Mutex<Option<(Option<u64>, Arc<Preview>)>>,
    stats: Mutex<(u64, f64)>,
}

impl Previews {
    /// Several pages that ask share one picture. `picture` is given the number of the one that is packed already, and says which there
    /// is now, with the picture itself if that is another one.
    pub(crate) fn get(&self, blur: Option<f64>, picture: impl FnOnce(Option<u64>) -> io::Result<Option<(u64, Option<Picture>)>>) -> io::Result<Option<Arc<Preview>>> {
        let blur = blur.map(f64::to_bits);
        let mut made = lock(&self.made);
        let packed = made.as_ref().filter(|(with, _)| *with == blur).map(|(_, preview)| preview.clone());
        let Some((number, picture)) = picture(packed.as_ref().map(|p| p.number))? else { return Ok(None) };
        let Some(picture) = picture else { return Ok(packed) };
        let began = Instant::now();
        let preview = Arc::new(Preview { number, png: png(&picture)? });
        let took = began.elapsed().as_secs_f64() * 1000.0;
        *made = Some((blur, preview.clone()));
        let mut stats = lock(&self.stats);
        *stats = (stats.0 + 1, took);
        Ok(Some(preview))
    }

    /// Never waits for a preview that is being made.
    pub(crate) fn stats(&self) -> (u64, f64) {
        *lock(&self.stats)
    }
}

/// The sampler and what it has found.
struct Core {
    sampler: Mutex<Sampler>,
    look: Mutex<Look>,
    previews: Previews,
}

impl Core {
    fn new(sampler: Sampler) -> Self {
        Self { sampler: Mutex::new(sampler), look: Mutex::default(), previews: Previews::default() }
    }

    fn publish(&self, sampler: &Sampler, began: Option<Instant>) {
        let mut look = lock(&self.look);
        if look.passes != sampler.passes {
            look.colours = sampler.colours.as_slice().into();
            look.used = sampler.used.as_slice().into();
        }
        (look.frames, look.changed, look.passes) = (sampler.frames, sampler.changed, sampler.passes);
        if let Some(began) = began {
            look.first = look.first.or(Some(began));
            (look.last, look.took, look.error) = (Some(began), began.elapsed(), None);
        }
    }

    fn frame(&self, sampler: &mut Sampler, picture: &ID3D11Texture2D) -> io::Result<()> {
        let began = Instant::now();
        sampler.frame(picture)?;
        self.publish(sampler, Some(began));
        Ok(())
    }

    fn set(&self, settings: &Settings, regions: &[Region]) -> io::Result<()> {
        let mut sampler = lock(&self.sampler);
        sampler.set(settings, regions)?;
        self.publish(&sampler, None);
        Ok(())
    }

    /// It is packed after the sampler is free again.
    fn preview(&self, blur: Option<f64>) -> io::Result<Option<Arc<Preview>>> {
        self.previews.get(blur, |packed| {
            let mut sampler = lock(&self.sampler);
            let number = sampler.passes;
            if packed == Some(number) {
                return Ok(Some((number, None)));
            }
            Ok(sampler.preview(blur)?.map(|picture| (number, Some(picture))))
        })
    }
}

pub(crate) fn png(of: &Picture) -> io::Result<Vec<u8>> {
    let colours: Vec<u8> = of.pixels.chunks_exact(4).flat_map(|p| [p[2], p[1], p[0]]).collect();
    let mut file = Vec::new();
    let mut encoder = png::Encoder::new(&mut file, of.width, of.height);
    encoder.set_color(png::ColorType::Rgb);
    encoder.set_depth(png::BitDepth::Eight);
    encoder.set_compression(png::Compression::Fast);
    let mut writer = encoder.write_header().map_err(io::Error::other)?;
    writer.write_image_data(&colours).map_err(io::Error::other)?;
    writer.finish().map_err(io::Error::other)?;
    Ok(file)
}

/// Captures whose end has not come back yet.
static ENDING: AtomicU32 = AtomicU32::new(0);

pub fn ending() -> u32 {
    ENDING.load(Ordering::Relaxed)
}

/// Runs what may never return on a thread of its own.
fn aside(job: impl FnOnce() + Send + 'static) {
    ENDING.fetch_add(1, Ordering::Relaxed);
    let started = std::thread::Builder::new().name("capture end".into()).spawn(|| {
        let com = Com::new();
        job();
        drop(com);
        ENDING.fetch_sub(1, Ordering::Relaxed);
    });
    if started.is_err() {
        ENDING.fetch_sub(1, Ordering::Relaxed);
    }
}

struct Still(Core);

impl Shot for Still {
    fn look(&self) -> Look {
        lock(&self.0.look).clone()
    }
    fn set(&self, settings: &Settings, regions: &[Region]) -> io::Result<()> {
        self.0.set(settings, regions)
    }
    fn preview(&self, blur: Option<f64>) -> io::Result<Option<Arc<Preview>>> {
        self.0.preview(blur)
    }
    fn preview_stats(&self) -> (u64, f64) {
        self.0.previews.stats()
    }
    fn grid(&self, columns: u32, rows: u32) -> io::Result<Option<Vec<u8>>> {
        lock(&self.0.sampler).grid(columns, rows)
    }
    fn retire(self: Arc<Self>) {
        aside(move || drop(self));
    }
}

/// The parts of Windows that send the pictures.
struct Stream {
    item: GraphicsCaptureItem,
    pool: Direct3D11CaptureFramePool,
    session: GraphicsCaptureSession,
    arrived: i64,
    closed: i64,
}

struct Live {
    core: Arc<Core>,
    /// False: pictures that still come are not looked at.
    wanted: Arc<AtomicBool>,
    stream: Mutex<Option<Stream>>,
    log: Arc<Log>,
    number: u64,
}

impl Shot for Live {
    fn look(&self) -> Look {
        lock(&self.core.look).clone()
    }
    fn set(&self, settings: &Settings, regions: &[Region]) -> io::Result<()> {
        self.core.set(settings, regions)
    }
    fn preview(&self, blur: Option<f64>) -> io::Result<Option<Arc<Preview>>> {
        self.core.preview(blur)
    }
    fn preview_stats(&self) -> (u64, f64) {
        self.core.previews.stats()
    }
    fn grid(&self, columns: u32, rows: u32) -> io::Result<Option<Vec<u8>>> {
        lock(&self.core.sampler).grid(columns, rows)
    }
    fn retire(self: Arc<Self>) {
        let (log, number) = (self.log.clone(), self.number);
        log.write("capture_stop_begin", json!({"generation": number}));
        self.wanted.store(false, Ordering::Relaxed);
        aside(move || {
            self.end();
            drop(self);
        });
        log.write("capture_release", json!({"generation": number, "pending": ending()}));
        log.write("capture_stop_complete", json!({"generation": number}));
    }
}

impl Live {
    fn end(&self) {
        let Some(s) = lock(&self.stream).take() else { return };
        let step = |name: &str, run: &mut dyn FnMut() -> windows::core::Result<()>| {
            self.log.write("capture_release_begin", json!({"generation": self.number, "operation": name}));
            match run() {
                Ok(()) => self.log.write("capture_release_complete", json!({"generation": self.number, "operation": name})),
                Err(e) => self.log.write("capture_release_error", json!({"generation": self.number, "operation": name, "hresult": e.code().0})),
            }
        };
        step("unsubscribe", &mut || s.pool.RemoveFrameArrived(s.arrived).and(s.item.RemoveClosed(s.closed)));
        step("session_close", &mut || s.session.Close());
        step("pool_close", &mut || s.pool.Close());
        let mut s = Some(s);
        step("references_release", &mut || {
            s = None;
            Ok(())
        });
    }
}

/// What the callback for new pictures needs.
struct Receiver {
    core: Arc<Core>,
    wanted: Arc<AtomicBool>,
    size: Mutex<SizeInt32>,
    log: Arc<Log>,
    number: u64,
}

const FORMAT: DirectXPixelFormat = DirectXPixelFormat::B8G8R8A8UIntNormalized;

/// The sampler's graphics card, in the form the capture takes.
fn shared(device: &ID3D11Device) -> windows::core::Result<IDirect3DDevice> {
    let dxgi: IDXGIDevice = device.cast()?;
    // SAFETY: only makes another view of the same device
    unsafe { CreateDirect3D11DeviceFromDXGIDevice(&dxgi)? }.cast()
}

impl Receiver {
    fn arrived(&self, pool: &Direct3D11CaptureFramePool) {
        let mut sampler = lock(&self.core.sampler);
        if !self.wanted.load(Ordering::Relaxed) {
            return;
        }
        let Err(e) = self.take(pool, &mut sampler) else { return };
        let gone = sampler.removed();
        let (text, mut look) = (e.to_string(), lock(&self.core.look));
        // the same error with every picture is told once
        if look.error.as_ref() != Some(&text) {
            self.log.write("capture_error", json!({"generation": self.number, "message": text, "device_removed": gone}));
        }
        look.closed |= gone.is_some();
        look.error = Some(text);
    }

    fn take(&self, pool: &Direct3D11CaptureFramePool, sampler: &mut Sampler) -> io::Result<()> {
        // no picture: another call has taken it already
        let Ok(frame) = pool.TryGetNextFrame() else { return Ok(()) };
        let new = frame.ContentSize()?;
        let mut size = lock(&self.size);
        let same = (new.Width, new.Height) == (size.Width, size.Height);
        let done = if same {
            let surface: IDirect3DDxgiInterfaceAccess = frame.Surface()?.cast()?;
            // SAFETY: the surface of a frame is a texture; it is used before the frame is closed
            let picture: ID3D11Texture2D = unsafe { surface.GetInterface()? };
            let first = sampler.frames == 0;
            let done = self.core.frame(sampler, &picture);
            if first && done.is_ok() {
                self.log.write("capture_first_frame", json!({"generation": self.number, "width": new.Width, "height": new.Height}));
            }
            done
        } else {
            Ok(())
        };
        frame.Close()?;
        if !same && new.Width > 0 && new.Height > 0 {
            self.log.write("capture_resize_begin", json!({"generation": self.number, "width": new.Width, "height": new.Height}));
            pool.Recreate(&shared(&sampler.device)?, FORMAT, 2, new)?;
            *size = new;
            self.log.write("capture_resize_complete", json!({"generation": self.number, "width": new.Width, "height": new.Height}));
        }
        done
    }
}

/// Which graphics card and driver it is.
fn card(device: &ID3D11Device, number: u64) -> serde_json::Value {
    // SAFETY: plain queries of a device that is alive
    let adapter = unsafe { device.cast::<IDXGIDevice>().and_then(|d| d.GetAdapter()) };
    // SAFETY: as above
    let about = adapter.as_ref().map_err(Clone::clone).and_then(|a| unsafe { a.GetDesc() });
    // SAFETY: as above
    let driver = adapter.as_ref().map_err(Clone::clone).and_then(|a| unsafe { a.CheckInterfaceSupport(&IDXGIDevice::IID) });
    let mut all = json!({
        "generation": number,
        "adapter_query_hresult": about.as_ref().err().map_or(0, |e| e.code().0),
        "driver_query_hresult": driver.as_ref().err().map_or(0, |e| e.code().0),
        "driver_version_raw": driver.unwrap_or(0),
    });
    if let Ok(about) = about {
        let end = about.Description.iter().position(|c| *c == 0).unwrap_or(about.Description.len());
        all["adapter"] = json!(String::from_utf16_lossy(&about.Description[..end]));
        all["vendor_id"] = json!(about.VendorId);
        all["device_id"] = json!(about.DeviceId);
        all["adapter_luid_low"] = json!(about.AdapterLuid.LowPart);
        all["adapter_luid_high"] = json!(about.AdapterLuid.HighPart);
    }
    all
}

impl Camera for Real {
    fn live(&mut self, window: isize, at: Rect, display: Rect, regions: &[Region], settings: &Settings, number: u64) -> io::Result<Arc<dyn Shot>> {
        self.log.write("gpu_create_begin", json!({"generation": number}));
        let sampler = Sampler::new(Card::Real, at, display, regions, settings)?;
        self.log.write("gpu_create_complete", card(&sampler.device, number));
        let device = shared(&sampler.device)?;
        self.log.write("capture_item_create_begin", json!({"generation": number}));
        let maker = factory::<GraphicsCaptureItem, IGraphicsCaptureItemInterop>()?;
        // SAFETY: a window that is gone is refused
        let item: GraphicsCaptureItem = unsafe { maker.CreateForWindow(HWND(window as *mut _))? };
        let size = item.Size()?;
        self.log.write("capture_item_create_complete", json!({"generation": number}));
        self.log.write("capture_pool_create_begin", json!({"generation": number}));
        let pool = Direct3D11CaptureFramePool::CreateFreeThreaded(&device, FORMAT, 2, size)?;
        let session = pool.CreateCaptureSession(&item)?;
        self.log.write("capture_pool_create_complete", json!({"generation": number}));
        let (core, wanted) = (Arc::new(Core::new(sampler)), Arc::new(AtomicBool::new(true)));
        let live = |stream| Arc::new(Live { core: core.clone(), wanted: wanted.clone(), stream: Mutex::new(Some(stream)), log: self.log.clone(), number });
        let (seen, log) = (core.clone(), self.log.clone());
        let closed = item.Closed(&TypedEventHandler::new(move |_: Ref<GraphicsCaptureItem>, _: Ref<IInspectable>| {
            log.write("capture_item_closed", json!({"generation": number}));
            lock(&seen.look).closed = true;
            Ok(())
        }))?;
        let receiver = Receiver { core: core.clone(), wanted: wanted.clone(), size: Mutex::new(size), log: self.log.clone(), number };
        let arrived = pool.FrameArrived(&TypedEventHandler::new(move |pool: Ref<Direct3D11CaptureFramePool>, _: Ref<IInspectable>| {
            receiver.arrived(pool.ok()?);
            Ok(())
        }))?;
        let live = live(Stream { item, pool, session: session.clone(), arrived, closed });
        self.log.write("capture_start_begin", json!({"generation": number}));
        let started = session.SetIsCursorCaptureEnabled(false).and_then(|()| {
            // older Windows, or not allowed: there is a border then
            let _ = session.SetIsBorderRequired(false);
            session.StartCapture()
        });
        match started {
            Ok(()) => {
                self.log.write("capture_start_complete", json!({"generation": number}));
                Ok(live)
            }
            Err(e) => {
                live.retire();
                Err(e.into())
            }
        }
    }

    fn still(&mut self, display: Rect, regions: &[Region], settings: &Settings) -> io::Result<Arc<dyn Shot>> {
        still(Card::Real, &wallpaper::read(display)?, regions, settings)
    }
}

/// A picture from memory goes the same way as every other.
fn still(card: Card, picture: &Picture, regions: &[Region], settings: &Settings) -> io::Result<Arc<dyn Shot>> {
    let size = |v: u32| i32::try_from(v).map_err(|_| refused("the picture is too large"));
    let whole = Rect(0, 0, size(picture.width)?, size(picture.height)?);
    let mut sampler = Sampler::new(card, whole, whole, regions, settings)?;
    let texture = sampler.load(picture)?;
    let began = Instant::now();
    sampler.frame(&texture)?;
    let core = Core::new(sampler);
    core.publish(&lock(&core.sampler), Some(began));
    Ok(Arc::new(Still(core)))
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::sync::mpsc::channel;

    fn red() -> Picture {
        Picture { width: 40, height: 20, pixels: [0, 0, 255, 255].repeat(800) }
    }

    #[test]
    fn a_still_picture_gives_colours_previews_and_the_grid() {
        let regions = [Region(0.0, 0.0, 0.5, 1.0), Region(0.5, 0.0, 1.0, 1.0)];
        let shot = still(Card::Processor, &red(), &regions, &Settings::default()).unwrap();
        let look = shot.look();
        assert_eq!((look.frames, look.changed, look.passes, look.closed), (1, 1, 1, false));
        assert_eq!((&look.colours[..], &look.used[..]), (&[Rgb(255, 0, 0); 2][..], &regions[..]));
        let first = shot.preview(None).unwrap().unwrap();
        assert!(Arc::ptr_eq(&first, &shot.preview(None).unwrap().unwrap()), "packed once");
        let mut reader = png::Decoder::new(io::Cursor::new(&first.png)).read_info().unwrap();
        let mut pixels = vec![0; reader.output_buffer_size().unwrap()];
        let info = reader.next_frame(&mut pixels).unwrap();
        assert_eq!((info.width, info.height, &pixels[..3]), (640, 320, &[255, 0, 0][..]));
        assert_eq!(shot.grid(1, 1).unwrap().unwrap(), [255, 0, 0]);
        // other settings show at once, and the preview is made again
        let half = Settings { brightness: 0.0, ..Settings::default() };
        shot.set(&half, &regions).unwrap();
        assert_eq!(shot.look().colours[..], [Rgb(0, 0, 0); 2]);
        assert_ne!(shot.preview(None).unwrap().unwrap(), first);
        shot.retire();
    }

    #[test]
    fn a_capture_that_never_ends_holds_up_nobody() {
        let (go, wait) = channel::<()>();
        let (tell, told) = channel();
        let began = Instant::now();
        aside(move || {
            let _ = wait.recv();
            let _ = tell.send(());
        });
        assert!(began.elapsed() < Duration::from_secs(1));
        assert!(ending() >= 1);
        go.send(()).unwrap();
        told.recv_timeout(Duration::from_secs(10)).unwrap();
    }
}
