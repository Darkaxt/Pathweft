//! AMB-13: from a picture on the graphics card to one colour for each light, with the shader of the present program
//! (`sample.hlsl`, OfficeSampling.hlsl of Darkaxt/OpenRGB-Ambient at 2fb7f47). The picture stays on the card; what comes back is
//! one small row of colours, and a small copy of the picture when a page asks for it.
use crate::{
    config::{refused, Region, Settings, MOST_LIGHTS},
    devices::Rgb,
    source::Rect,
};
use std::{ffi::c_void, io, mem::size_of_val, sync::OnceLock};
use windows::{
    core::{s, Interface, Result, PCSTR},
    Win32::{
        Foundation::{E_POINTER, HMODULE},
        Graphics::{
            Direct3D::{
                Fxc::{D3DCompile, D3DCOMPILE_OPTIMIZATION_LEVEL3},
                D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST, D3D_DRIVER_TYPE, D3D_DRIVER_TYPE_HARDWARE, D3D_DRIVER_TYPE_WARP,
            },
            Direct3D11::*,
            Dxgi::Common::{
                DXGI_FORMAT, DXGI_FORMAT_B8G8R8A8_UNORM, DXGI_FORMAT_R32G32B32A32_FLOAT, DXGI_FORMAT_R32_TYPELESS,
                DXGI_FORMAT_R8G8B8A8_UNORM, DXGI_SAMPLE_DESC,
            },
        },
    },
};

/// Blue, green, red and one unused byte for each pixel, row by row.
#[derive(Clone, Debug, PartialEq, Eq)]
pub struct Picture {
    pub width: u32,
    pub height: u32,
    pub pixels: Vec<u8>,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Card {
    Real,
    /// Calculated by the processor, for tests.
    Processor,
}

struct Programs {
    vertex: Vec<u8>,
    colours: Vec<u8>,
    preview: Vec<u8>,
    content: Vec<u8>,
    compare: Vec<u8>,
}

/// Compiled once: the programs do not depend on the picture or the card.
fn programs() -> io::Result<&'static Programs> {
    static ALL: OnceLock<std::result::Result<Programs, String>> = OnceLock::new();
    let all = ALL.get_or_init(|| {
        Ok(Programs {
            vertex: compile(s!("vs"), s!("vs_5_0"))?,
            colours: compile(s!("ps"), s!("ps_5_0"))?,
            preview: compile(s!("previewPs"), s!("ps_5_0"))?,
            content: compile(s!("detectContentPs"), s!("ps_5_0"))?,
            compare: compile(s!("compareCs"), s!("cs_5_0"))?,
        })
    });
    all.as_ref().map_err(|e| io::Error::other(e.clone()))
}

fn compile(entry: PCSTR, profile: PCSTR) -> std::result::Result<Vec<u8>, String> {
    const SOURCE: &str = include_str!("sample.hlsl");
    let (mut code, mut errors) = (None, None);
    // SAFETY: the source and both names outlive the call; a blob's size is that of its memory
    unsafe {
        let source = SOURCE.as_ptr().cast();
        let done = D3DCompile(source, SOURCE.len(), PCSTR::null(), None, None, entry, profile, D3DCOMPILE_OPTIMIZATION_LEVEL3, 0, &mut code, Some(&mut errors));
        let bytes = |b: windows::Win32::Graphics::Direct3D::ID3DBlob| {
            std::slice::from_raw_parts(b.GetBufferPointer().cast::<u8>(), b.GetBufferSize()).to_vec()
        };
        match (done, code) {
            (Ok(()), Some(code)) => Ok(bytes(code)),
            (done, _) => Err(errors.map_or_else(|| format!("{done:?}"), |e| String::from_utf8_lossy(&bytes(e)).into_owned())),
        }
    }
}

/// The object a call has made.
fn made<T>(make: impl FnOnce(*mut Option<T>) -> Result<()>) -> Result<T> {
    let mut object = None;
    make(&mut object)?;
    object.ok_or_else(|| E_POINTER.into())
}

/// A picture the card draws and the program reads back.
struct Row {
    width: u32,
    height: u32,
    texture: ID3D11Texture2D,
    target: Option<ID3D11RenderTargetView>,
    copy: ID3D11Texture2D,
}

pub struct Sampler {
    pub device: ID3D11Device,
    context: ID3D11DeviceContext,
    vertex: ID3D11VertexShader,
    colours_program: ID3D11PixelShader,
    preview_program: ID3D11PixelShader,
    content_program: ID3D11PixelShader,
    compare_program: ID3D11ComputeShader,
    difference: ID3D11Buffer,
    difference_view: Option<ID3D11UnorderedAccessView>,
    difference_copy: ID3D11Buffer,
    options: Option<ID3D11Buffer>,
    regions: Option<ID3D11Buffer>,
    smooth: Option<ID3D11SamplerState>,
    row: Row,
    used_row: Row,
    content: Row,
    content_view: Option<ID3D11ShaderResourceView>,
    /// The window's place, and the display's part of it that is looked at.
    window: Rect,
    display: Rect,
    input: Option<Input>,
    small: Option<Row>,
    grid: Option<Row>,
    pub colours: Vec<Rgb>,
    /// The part of the picture each light took its colour from, after black bars and depth.
    pub used: Vec<Region>,
    pub frames: u64,
    pub changed: u64,
    /// How often the colours were calculated; a new number means that a preview is out of date.
    pub passes: u64,
}

struct Input {
    source: (u32, u32),
    size: (u32, u32),
    texture: ID3D11Texture2D,
    view: Option<ID3D11ShaderResourceView>,
    next: ID3D11Texture2D,
    next_view: Option<ID3D11ShaderResourceView>,
}

fn texture(device: &ID3D11Device, (width, height): (u32, u32), format: DXGI_FORMAT, mips: bool, use_: D3D11_BIND_FLAG) -> Result<ID3D11Texture2D> {
    let desc = D3D11_TEXTURE2D_DESC {
        Width: width,
        Height: height,
        MipLevels: if mips { 0 } else { 1 },
        ArraySize: 1,
        Format: format,
        SampleDesc: DXGI_SAMPLE_DESC { Count: 1, Quality: 0 },
        Usage: if use_.0 == 0 { D3D11_USAGE_STAGING } else { D3D11_USAGE_DEFAULT },
        BindFlags: use_.0 as u32,
        CPUAccessFlags: if use_.0 == 0 { D3D11_CPU_ACCESS_READ.0 as u32 } else { 0 },
        MiscFlags: if mips { D3D11_RESOURCE_MISC_GENERATE_MIPS.0 as u32 } else { 0 },
    };
    // SAFETY: the description outlives the call
    made(|t| unsafe { device.CreateTexture2D(&desc, None, Some(t)) })
}

fn view(device: &ID3D11Device, of: &ID3D11Texture2D) -> Result<Option<ID3D11ShaderResourceView>> {
    // SAFETY: the texture belongs to the device
    made(|v| unsafe { device.CreateShaderResourceView(of, None, Some(v)) }).map(Some)
}

/// A table of numbers the shader reads. It is replaced, never changed.
fn constants<T: Copy>(device: &ID3D11Device, values: &[T]) -> Result<Option<ID3D11Buffer>> {
    let desc = D3D11_BUFFER_DESC {
        ByteWidth: size_of_val(values) as u32,
        Usage: D3D11_USAGE_IMMUTABLE,
        BindFlags: D3D11_BIND_CONSTANT_BUFFER.0 as u32,
        ..Default::default()
    };
    let data = D3D11_SUBRESOURCE_DATA { pSysMem: values.as_ptr().cast(), SysMemPitch: 0, SysMemSlicePitch: 0 };
    // SAFETY: the values are plain numbers and as long as the description says
    made(|b| unsafe { device.CreateBuffer(&desc, Some(&data), Some(b)) }).map(Some)
}

impl Row {
    fn new(device: &ID3D11Device, width: u32, height: u32, format: DXGI_FORMAT, readable: bool) -> Result<Self> {
        let size = (width, height);
        let use_ = if readable { D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE } else { D3D11_BIND_RENDER_TARGET };
        let drawn = texture(device, size, format, false, use_)?;
        // SAFETY: the texture belongs to the device
        let target = made(|t| unsafe { device.CreateRenderTargetView(&drawn, None, Some(t)) })?;
        Ok(Self { width, height, target: Some(target), copy: texture(device, size, format, false, D3D11_BIND_FLAG(0))?, texture: drawn })
    }

    /// Hands each line of the finished picture to `line`.
    fn read(&self, context: &ID3D11DeviceContext, pixel: usize, mut line: impl FnMut(&[u8])) -> Result<()> {
        // SAFETY: both textures are alike; the memory is read between Map and Unmap, line by line as long as the picture is wide
        unsafe {
            context.CopyResource(&self.copy, &self.texture);
            mapped(context, &self.copy, |data, pitch| {
                for y in 0..self.height as usize {
                    line(std::slice::from_raw_parts(data.cast::<u8>().add(y * pitch), self.width as usize * pixel));
                }
            })
        }
    }
}

/// # Safety
/// `read` may only look at the memory of `of`.
unsafe fn mapped<'a, T: Interface>(context: &ID3D11DeviceContext, of: &'a T, read: impl FnOnce(*const c_void, usize)) -> Result<()>
where
    &'a T: windows::core::Param<ID3D11Resource>,
{
    let mut map = D3D11_MAPPED_SUBRESOURCE::default();
    unsafe {
        context.Map(of, 0, D3D11_MAP_READ, 0, Some(&mut map))?;
        read(map.pData, map.RowPitch as usize);
        context.Unmap(of, 0);
    }
    Ok(())
}

fn port(width: u32, height: u32) -> D3D11_VIEWPORT {
    D3D11_VIEWPORT { TopLeftX: 0.0, TopLeftY: 0.0, Width: width as f32, Height: height as f32, MinDepth: 0.0, MaxDepth: 1.0 }
}

fn table(regions: &[Region]) -> [Region; MOST_LIGHTS] {
    let mut all = [Region::default(); MOST_LIGHTS];
    all[..regions.len()].copy_from_slice(regions);
    all
}

/// A preview is this wide.
const PREVIEW: u32 = 640;
/// The colours for Pathweft's own effect are the mean of this many places in each direction, as `LightScreen.cs` reads them.
const FINE: u32 = 4;

impl Sampler {
    /// `window` is what the pictures show; only the part on `display` is used.
    pub fn new(card: Card, window: Rect, display: Rect, regions: &[Region], settings: &Settings) -> io::Result<Self> {
        if regions.is_empty() || regions.len() > MOST_LIGHTS {
            return Err(refused("the number of lights is not possible"));
        }
        if window.is_empty() {
            return Err(refused("the window has no size"));
        }
        Ok(Self::make(card, window, display, regions, settings, programs()?)?)
    }

    fn make(card: Card, window: Rect, display: Rect, regions: &[Region], settings: &Settings, programs: &Programs) -> Result<Self> {
        let kind: D3D_DRIVER_TYPE = if card == Card::Real { D3D_DRIVER_TYPE_HARDWARE } else { D3D_DRIVER_TYPE_WARP };
        let (mut device, mut context) = (None, None);
        // SAFETY: every description outlives its call; the programs were compiled for these stages
        unsafe {
            let flags = D3D11_CREATE_DEVICE_BGRA_SUPPORT;
            D3D11CreateDevice(None, kind, HMODULE::default(), flags, None, D3D11_SDK_VERSION, Some(&mut device), None, Some(&mut context))?;
            let (Some(device), Some(context)) = (device, context) else { return Err(E_POINTER.into()) };
            let mut flag = D3D11_BUFFER_DESC {
                ByteWidth: 4,
                Usage: D3D11_USAGE_DEFAULT,
                BindFlags: D3D11_BIND_UNORDERED_ACCESS.0 as u32,
                MiscFlags: D3D11_RESOURCE_MISC_BUFFER_ALLOW_RAW_VIEWS.0 as u32,
                ..Default::default()
            };
            let difference = made(|b| device.CreateBuffer(&flag, None, Some(b)))?;
            let raw = D3D11_UNORDERED_ACCESS_VIEW_DESC {
                Format: DXGI_FORMAT_R32_TYPELESS,
                ViewDimension: D3D11_UAV_DIMENSION_BUFFER,
                Anonymous: D3D11_UNORDERED_ACCESS_VIEW_DESC_0 {
                    Buffer: D3D11_BUFFER_UAV { FirstElement: 0, NumElements: 1, Flags: D3D11_BUFFER_UAV_FLAG_RAW.0 as u32 },
                },
            };
            let difference_view = made(|v| device.CreateUnorderedAccessView(&difference, Some(&raw), Some(v)))?;
            (flag.Usage, flag.BindFlags, flag.MiscFlags) = (D3D11_USAGE_STAGING, 0, 0);
            flag.CPUAccessFlags = D3D11_CPU_ACCESS_READ.0 as u32;
            let smooth = D3D11_SAMPLER_DESC {
                Filter: D3D11_FILTER_MIN_MAG_MIP_LINEAR,
                AddressU: D3D11_TEXTURE_ADDRESS_CLAMP,
                AddressV: D3D11_TEXTURE_ADDRESS_CLAMP,
                AddressW: D3D11_TEXTURE_ADDRESS_CLAMP,
                MaxLOD: D3D11_FLOAT32_MAX,
                ..Default::default()
            };
            let lights = regions.len() as u32;
            let content = Row::new(&device, 1, 1, DXGI_FORMAT_R32G32B32A32_FLOAT, true)?;
            Ok(Self {
                vertex: made(|p| device.CreateVertexShader(&programs.vertex, None, Some(p)))?,
                colours_program: made(|p| device.CreatePixelShader(&programs.colours, None, Some(p)))?,
                preview_program: made(|p| device.CreatePixelShader(&programs.preview, None, Some(p)))?,
                content_program: made(|p| device.CreatePixelShader(&programs.content, None, Some(p)))?,
                compare_program: made(|p| device.CreateComputeShader(&programs.compare, None, Some(p)))?,
                difference_copy: made(|b| device.CreateBuffer(&flag, None, Some(b)))?,
                difference,
                difference_view: Some(difference_view),
                options: constants(&device, &settings.shader())?,
                regions: constants(&device, &table(regions))?,
                smooth: Some(made(|s| device.CreateSamplerState(&smooth, Some(s)))?),
                row: Row::new(&device, lights, 1, DXGI_FORMAT_R8G8B8A8_UNORM, false)?,
                used_row: Row::new(&device, lights, 1, DXGI_FORMAT_R32G32B32A32_FLOAT, false)?,
                content_view: view(&device, &content.texture)?,
                content,
                window,
                display,
                input: None,
                small: None,
                grid: None,
                colours: vec![Rgb::default(); regions.len()],
                used: regions.to_vec(),
                frames: 0,
                changed: 0,
                passes: 0,
                device,
                context,
            })
        }
    }

    /// The display's part of a picture of this size: left, top, right, bottom.
    fn part(&self, width: u32, height: u32) -> [u32; 4] {
        let (w, d) = (&self.window, &self.display);
        let at = |v: i32, from: i32, size: i32, pixels: u32| {
            (f64::from(v - from) / f64::from(size) * f64::from(pixels)).clamp(0.0, f64::from(pixels)) as u32
        };
        [at(d.0, w.0, w.width(), width), at(d.1, w.1, w.height(), height), at(d.2, w.0, w.width(), width), at(d.3, w.1, w.height(), height)]
    }

    /// Takes a new picture. One that shows the same as the last is only counted.
    pub fn frame(&mut self, source: &ID3D11Texture2D) -> io::Result<()> {
        let mut desc = D3D11_TEXTURE2D_DESC::default();
        // SAFETY: plain query
        unsafe { source.GetDesc(&mut desc) };
        let size = (desc.Width, desc.Height);
        let [left, top, right, bottom] = self.part(size.0, size.1);
        if right <= left || bottom <= top {
            return Err(refused("the main display is outside the picture"));
        }
        let new = self.input.as_ref().is_none_or(|i| i.source != size);
        if new {
            self.input = None;
            self.small = None;
            let part = (right - left, bottom - top);
            let both = D3D11_BIND_SHADER_RESOURCE | D3D11_BIND_RENDER_TARGET;
            let whole = texture(&self.device, part, desc.Format, true, both)?;
            let next = texture(&self.device, part, desc.Format, false, D3D11_BIND_SHADER_RESOURCE)?;
            let (view, next_view) = (view(&self.device, &whole)?, view(&self.device, &next)?);
            self.input = Some(Input { source: size, size: part, texture: whole, view, next, next_view });
        }
        let Some(input) = &self.input else { return Ok(()) };
        let crop = D3D11_BOX { left, top, front: 0, right, bottom, back: 1 };
        // SAFETY: the part lies inside the source and is as large as the textures made for it
        let changed = unsafe {
            self.context.CopySubresourceRegion(&input.next, 0, 0, 0, 0, source, 0, Some(&crop));
            new || self.differs(input)?
        };
        self.frames += 1;
        if !changed {
            return Ok(());
        }
        self.changed += 1;
        // SAFETY: both textures are alike but for the smaller copies, which are made here
        unsafe {
            self.context.CopySubresourceRegion(&input.texture, 0, 0, 0, 0, &input.next, 0, None);
            self.context.GenerateMips(input.view.as_ref());
        }
        self.again()
    }

    /// Compares on the card, pixel by pixel.
    fn differs(&self, input: &Input) -> Result<bool> {
        let c = &self.context;
        let mut any = false;
        // SAFETY: the views belong to this device and are taken off again; the copy is one number long
        unsafe {
            c.ClearUnorderedAccessViewUint(self.difference_view.as_ref(), &[0; 4]);
            c.CSSetShader(&self.compare_program, None);
            c.CSSetShaderResources(0, Some(&[input.view.clone(), None, input.next_view.clone()]));
            c.CSSetUnorderedAccessViews(0, 1, Some(&self.difference_view), None);
            c.Dispatch(input.size.0.div_ceil(16), input.size.1.div_ceil(16), 1);
            c.CSSetShaderResources(0, Some(&[None, None, None]));
            c.CSSetUnorderedAccessViews(0, 1, Some(&None), None);
            c.CopyResource(&self.difference_copy, &self.difference);
            mapped(c, &self.difference_copy, |data, _| any = *data.cast::<u32>() != 0)?;
        }
        Ok(any)
    }

    /// Draws one triangle over the whole of `targets` with a program that reads the picture.
    fn draw(&self, input: &Input, targets: &[&Row], program: &ID3D11PixelShader, options: &Option<ID3D11Buffer>, third: &Option<ID3D11Buffer>) {
        let c = &self.context;
        let views: Vec<_> = targets.iter().map(|t| t.target.clone()).collect();
        // SAFETY: everything belongs to this device; the picture and targets are taken off again
        unsafe {
            c.RSSetViewports(Some(&[port(targets[0].width, targets[0].height)]));
            c.OMSetRenderTargets(Some(&views), None);
            c.IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
            c.VSSetShader(&self.vertex, None);
            c.PSSetShader(program, None);
            c.PSSetConstantBuffers(0, Some(&[self.regions.clone(), options.clone(), third.clone()]));
            // while the content is looked for, its picture is drawn and cannot be read
            let content = if std::ptr::eq(targets[0], &self.content) { None } else { self.content_view.clone() };
            c.PSSetShaderResources(0, Some(&[input.view.clone(), content]));
            c.PSSetSamplers(0, Some(&[self.smooth.clone()]));
            c.Draw(3, 0);
            c.PSSetShaderResources(0, Some(&[None, None]));
            c.OMSetRenderTargets(None, None);
        }
    }

    /// Calculates the colours of the picture that is there, after other settings or another map.
    pub fn again(&mut self) -> io::Result<()> {
        let Some(input) = &self.input else { return Ok(()) };
        self.draw(input, &[&self.content], &self.content_program, &self.options, &None);
        self.draw(input, &[&self.row, &self.used_row], &self.colours_program, &self.options, &None);
        let (colours, used) = (&mut self.colours, &mut self.used);
        self.row.read(&self.context, 4, |line| {
            for (c, p) in colours.iter_mut().zip(line.chunks_exact(4)) {
                *c = Rgb(p[0], p[1], p[2]);
            }
        })?;
        self.used_row.read(&self.context, 16, |line| {
            for (r, p) in used.iter_mut().zip(line.chunks_exact(16)) {
                let at = |i: usize| f32::from_le_bytes([p[i], p[i + 1], p[i + 2], p[i + 3]]);
                *r = Region(at(0), at(4), at(8), at(12));
            }
        })?;
        self.passes += 1;
        Ok(())
    }

    /// Other settings or another map for the same number of lights.
    pub fn set(&mut self, settings: &Settings, regions: &[Region]) -> io::Result<()> {
        if regions.len() != self.colours.len() {
            return Err(refused("the number of lights has changed"));
        }
        let (options, table) = (constants(&self.device, &settings.shader())?, constants(&self.device, &table(regions))?);
        (self.options, self.regions) = (options, table);
        self.again()
    }

    /// A small copy of the picture with the applied settings; `blur` in percent tries out another blur.
    pub fn preview(&mut self, blur: Option<f64>) -> io::Result<Option<Picture>> {
        let Some(input) = &self.input else { return Ok(None) };
        let height = (f64::from(PREVIEW) * f64::from(input.size.1) / f64::from(input.size.0)).max(1.0) as u32;
        if self.small.is_none() {
            self.small = Some(Row::new(&self.device, PREVIEW, height, DXGI_FORMAT_B8G8R8A8_UNORM, false)?);
        }
        let Some(small) = &self.small else { return Ok(None) };
        let draft = constants(&self.device, &[blur.map_or(-1.0, |b| b as f32 / 100.0), 0.0, 0.0, 0.0])?;
        self.draw(input, &[small], &self.preview_program, &self.options, &draft);
        let mut pixels = Vec::with_capacity((PREVIEW * height * 4) as usize);
        small.read(&self.context, 4, |line| pixels.extend(line))?;
        Ok(Some(Picture { width: PREVIEW, height, pixels }))
    }

    /// AMB-35: the picture as `columns` by `rows` colours, three bytes each, without the settings of the lights.
    pub fn grid(&mut self, columns: u32, rows: u32) -> io::Result<Option<Vec<u8>>> {
        if !(1..=64).contains(&columns) || !(1..=36).contains(&rows) {
            return Err(refused("1 to 64 columns and 1 to 36 rows"));
        }
        let Some(input) = &self.input else { return Ok(None) };
        let size = (columns * FINE, rows * FINE);
        if self.grid.as_ref().is_none_or(|g| (g.width, g.height) != size) {
            self.grid = Some(Row::new(&self.device, size.0, size.1, DXGI_FORMAT_R8G8B8A8_UNORM, false)?);
        }
        let Some(grid) = &self.grid else { return Ok(None) };
        let plain = constants(&self.device, &Settings::default().shader())?;
        self.draw(input, &[grid], &self.preview_program, &plain, &constants(&self.device, &[0.0f32; 4])?);
        let (mut sums, mut y) = (vec![0u32; (columns * rows * 3) as usize], 0);
        grid.read(&self.context, 4, |line| {
            for (x, p) in line.chunks_exact(4).enumerate() {
                let to = ((y / FINE * columns) as usize + x / FINE as usize) * 3;
                for (sum, v) in sums[to..to + 3].iter_mut().zip(p) {
                    *sum += u32::from(*v);
                }
            }
            y += 1;
        })?;
        Ok(Some(sums.into_iter().map(|s| (s / (FINE * FINE)) as u8).collect()))
    }

    /// Puts a picture from memory on the card.
    pub fn load(&self, picture: &Picture) -> io::Result<ID3D11Texture2D> {
        let size = (picture.width, picture.height);
        if picture.pixels.len() as u64 != u64::from(size.0) * u64::from(size.1) * 4 {
            return Err(refused("the picture is not complete"));
        }
        let on_card = texture(&self.device, size, DXGI_FORMAT_B8G8R8A8_UNORM, false, D3D11_BIND_SHADER_RESOURCE)?;
        self.fill(&on_card, picture);
        Ok(on_card)
    }

    fn fill(&self, on_card: &ID3D11Texture2D, picture: &Picture) {
        // SAFETY: the texture has the picture's size, checked when it was made
        unsafe { self.context.UpdateSubresource(on_card, 0, None, picture.pixels.as_ptr().cast(), picture.width * 4, 0) };
    }

    /// Why the card is gone, if it is.
    pub fn removed(&self) -> Option<String> {
        // SAFETY: plain query
        unsafe { self.device.GetDeviceRemovedReason() }.err().map(|e| e.message())
    }
}

#[cfg(test)]
#[path = "sample_tests.rs"]
mod tests;
