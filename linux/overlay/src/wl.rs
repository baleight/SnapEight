//! Parte Wayland: monitor, cattura con wlr-screencopy, overlay con layer-shell.

use std::error::Error;
use std::os::fd::{AsFd, AsRawFd, FromRawFd, OwnedFd};
use std::time::{Duration, Instant};

use wayland_client::globals::{registry_queue_init, GlobalList, GlobalListContents};
use wayland_client::protocol::{
    wl_buffer::WlBuffer, wl_callback::WlCallback, wl_compositor::WlCompositor, wl_keyboard, wl_output, wl_pointer,
    wl_registry::WlRegistry, wl_seat, wl_shm, wl_shm_pool::WlShmPool, wl_surface::WlSurface,
};
use wayland_client::{delegate_noop, Connection, Dispatch, EventQueue, Proxy, QueueHandle, WEnum};
use wayland_protocols::wp::cursor_shape::v1::client::{
    wp_cursor_shape_device_v1::{Shape, WpCursorShapeDeviceV1},
    wp_cursor_shape_manager_v1::WpCursorShapeManagerV1,
};
use wayland_protocols::wp::fractional_scale::v1::client::{
    wp_fractional_scale_manager_v1::WpFractionalScaleManagerV1,
    wp_fractional_scale_v1::{self, WpFractionalScaleV1},
};
use wayland_protocols::wp::viewporter::client::{wp_viewport::WpViewport, wp_viewporter::WpViewporter};
use wayland_protocols::xdg::xdg_output::zv1::client::{
    zxdg_output_manager_v1::ZxdgOutputManagerV1,
    zxdg_output_v1::{self, ZxdgOutputV1},
};
use wayland_protocols_wlr::layer_shell::v1::client::{
    zwlr_layer_shell_v1::{Layer, ZwlrLayerShellV1},
    zwlr_layer_surface_v1::{self, Anchor, KeyboardInteractivity, ZwlrLayerSurfaceV1},
};
use wayland_protocols_wlr::screencopy::v1::client::{
    zwlr_screencopy_frame_v1::{self, ZwlrScreencopyFrameV1},
    zwlr_screencopy_manager_v1::ZwlrScreencopyManagerV1,
};
use wayland_protocols_wlr::virtual_pointer::v1::client::{
    zwlr_virtual_pointer_manager_v1::ZwlrVirtualPointerManagerV1, zwlr_virtual_pointer_v1::ZwlrVirtualPointerV1,
};

#[path = "panel.rs"]
mod panel;

use crate::core::{Options, Rect, State, Update};
use crate::paint::{compose, Image, Label};

pub type Res<T> = Result<T, Box<dyn Error>>;

// Codici evdev: non dipendono dalla mappa della tastiera
const KEY_ESC: u32 = 1;
const KEY_TAB: u32 = 15;
const KEY_T: u32 = 20;
const KEY_ENTER: u32 = 28;
const KEY_Z: u32 = 44;
const KEY_M: u32 = 50;
const KEY_SPACE: u32 = 57;
const KEY_KP_ENTER: u32 = 96;
const KEY_UP: u32 = 103;
const KEY_LEFT: u32 = 105;
const KEY_RIGHT: u32 = 106;
const KEY_DOWN: u32 = 108;
const BTN_LEFT: u32 = 0x110;

/// Memoria condivisa col compositor (memfd).
struct Shared {
    buffer: WlBuffer,
    ptr: *mut u8,
    bytes: usize,
}

impl Shared {
    fn new(shm: &wl_shm::WlShm, qh: &QueueHandle<App>, w: i32, h: i32, stride: i32, format: wl_shm::Format, tag: usize) -> Res<Self> {
        let bytes = stride as usize * h as usize;
        unsafe {
            let fd = libc::memfd_create(c"snapeight".as_ptr(), libc::MFD_CLOEXEC);
            if fd < 0 {
                return Err("memfd_create non riuscita".into());
            }
            let fd = OwnedFd::from_raw_fd(fd);
            if libc::ftruncate(fd.as_raw_fd(), bytes as libc::off_t) != 0 {
                return Err("ftruncate non riuscita".into());
            }
            let ptr = libc::mmap(std::ptr::null_mut(), bytes, libc::PROT_READ | libc::PROT_WRITE, libc::MAP_SHARED, fd.as_raw_fd(), 0);
            if ptr == libc::MAP_FAILED {
                return Err("mmap non riuscita".into());
            }
            let pool = shm.create_pool(fd.as_fd(), bytes as i32, qh, ());
            let buffer = pool.create_buffer(0, w, h, stride, format, qh, tag);
            pool.destroy();
            Ok(Self { buffer, ptr: ptr as *mut u8, bytes })
        }
    }

    fn data(&mut self) -> &mut [u8] {
        unsafe { std::slice::from_raw_parts_mut(self.ptr, self.bytes) }
    }
}

impl Drop for Shared {
    fn drop(&mut self) {
        self.buffer.destroy();
        unsafe { libc::munmap(self.ptr as *mut libc::c_void, self.bytes) };
    }
}

pub struct Output {
    proxy: wl_output::WlOutput,
    pub name: String,
    pub logical: Rect,
    transform: wl_output::Transform,
}

#[derive(Default)]
struct Frame {
    info: Option<(wl_shm::Format, i32, i32, i32)>,
    announced: bool,
    inverted: bool,
    done: Option<bool>,
}

/// L'overlay su un monitor.
struct Pane {
    output: usize,
    surface: WlSurface,
    layer: ZwlrLayerSurfaceV1,
    viewport: WpViewport,
    fractional: WpFractionalScaleV1,
    scale: f64,
    configured: bool,
    plain: Image,
    with_cursor: Option<Image>,
    back: Image,
    state: State,
    font_px: i32,
    buffers: Vec<Shared>,
    /// Per ogni buffer: è in mano al compositor, e quali rettangoli gli mancano.
    busy: Vec<bool>,
    stale: Vec<Vec<Rect>>,
    waiting_frame: bool,
    shown: bool,
}

pub enum Outcome {
    Cancelled,
    /// L'utente ha chiesto di scegliere una finestra (Spazio).
    Window,
    Region(Selection),
}

pub struct Selection {
    pub output: String,
    pub scale: f64,
    pub region: Rect,
    pub logical: Rect,
    pub options: Options,
    pub bytes: Vec<u8>,
}

#[derive(Default)]
pub struct App {
    outputs: Vec<Output>,
    frames: Vec<Frame>,
    panes: Vec<Pane>,
    pointer_pane: Option<usize>,
    pointer_at: (f64, f64),
    ctrl: bool,
    shift: bool,
    repeat: Option<(u32, Instant)>,
    repeat_info: (i32, i32),
    shape: Option<WpCursorShapeManagerV1>,
    shape_device: Option<WpCursorShapeDeviceV1>,
    virtual_pointer: Option<ZwlrVirtualPointerV1>,
    pointer: Option<wl_pointer::WlPointer>,
    keyboard: Option<wl_keyboard::WlKeyboard>,
    label: Option<Label>,
    accent: u32,
    outcome: Option<Outcome>,
    first_frame: Option<Instant>,
    /// Il riquadro col testo è pronto per essere disegnato.
    panel_ready: bool,
    /// L'ultima superficie su cui è entrato il puntatore.
    entered: Option<WlSurface>,
}

pub struct Session {
    conn: Connection,
    queue: EventQueue<App>,
    globals: GlobalList,
    shm: wl_shm::WlShm,
    screencopy: ZwlrScreencopyManagerV1,
    pub app: App,
}

pub struct SelectOptions {
    pub options: Options,
    pub font: Option<String>,
    pub accent: u32,
    /// Prova: chiude l'overlay dopo questo tempo e non aspetta l'utente.
    pub auto_close: Option<Duration>,
}

pub struct Timing {
    pub grab_ms: f64,
    pub shown_ms: f64,
}

impl Session {
    pub fn new() -> Res<Self> {
        let conn = Connection::connect_to_env()?;
        let (globals, mut queue) = registry_queue_init::<App>(&conn)?;
        let qh = queue.handle();
        let shm = globals.bind(&qh, 1..=1, ())?;
        let screencopy = globals.bind(&qh, 1..=3, ()).map_err(|_| "il compositor non ha wlr-screencopy")?;
        let mut app = App { repeat_info: (25, 600), ..App::default() };

        let list: Vec<_> = globals.contents().clone_list().into_iter().filter(|g| g.interface == "wl_output").collect();
        for (index, global) in list.iter().enumerate() {
            let proxy = globals.registry().bind(global.name, global.version.min(4), &qh, index);
            app.outputs.push(Output { proxy, name: String::new(), logical: Rect::default(), transform: wl_output::Transform::Normal });
        }
        let xdg: ZxdgOutputManagerV1 = globals.bind(&qh, 1..=3, ())?;
        for (index, output) in app.outputs.iter().enumerate() {
            xdg.get_xdg_output(&output.proxy, &qh, index);
        }
        queue.roundtrip(&mut app)?;
        queue.roundtrip(&mut app)?;
        if app.outputs.is_empty() {
            return Err("nessun monitor".into());
        }
        Ok(Self { conn, queue, globals, shm, screencopy, app })
    }

    /// Fotografa i monitor indicati, tutti insieme. `area` è in coordinate logiche del monitor.
    pub fn grab(&mut self, wanted: &[(usize, bool)], area: Option<Rect>) -> Res<Vec<Image>> {
        let qh = self.queue.handle();
        self.app.frames = wanted.iter().map(|_| Frame::default()).collect();
        let mut frames = Vec::new();
        for (tag, &(output, cursor)) in wanted.iter().enumerate() {
            let proxy = &self.app.outputs[output].proxy;
            frames.push(match area {
                None => self.screencopy.capture_output(cursor as i32, proxy, &qh, tag),
                Some(a) => self.screencopy.capture_output_region(cursor as i32, proxy, a.x, a.y, a.w, a.h, &qh, tag),
            });
        }
        while self.app.frames.iter().any(|f| !f.announced && f.done.is_none()) {
            self.queue.blocking_dispatch(&mut self.app)?;
        }
        let mut buffers = Vec::new();
        for (tag, frame) in frames.iter().enumerate() {
            let (format, w, h, stride) = self.app.frames[tag].info.ok_or("cattura rifiutata dal compositor")?;
            let shared = Shared::new(&self.shm, &qh, w, h, stride, format, usize::MAX)?;
            frame.copy(&shared.buffer);
            buffers.push(shared);
        }
        while self.app.frames.iter().any(|f| f.done.is_none()) {
            self.queue.blocking_dispatch(&mut self.app)?;
        }
        let mut images = Vec::new();
        for (tag, mut shared) in buffers.into_iter().enumerate() {
            frames[tag].destroy();
            let state = &self.app.frames[tag];
            if state.done != Some(true) {
                return Err("cattura dello schermo non riuscita".into());
            }
            let (format, w, h, stride) = state.info.unwrap();
            let image = read_pixels(shared.data(), format, w, h, stride, state.inverted)?;
            images.push(upright(image, self.app.outputs[wanted[tag].0].transform));
        }
        Ok(images)
    }

    pub fn outputs(&self) -> &[Output] {
        &self.app.outputs
    }

    /// Congela lo schermo, mostra l'overlay e aspetta la scelta.
    pub fn select(&mut self, select: SelectOptions) -> Res<(Outcome, Timing)> {
        let start = Instant::now();
        let qh = self.queue.handle();
        let count = self.app.outputs.len();
        // Con e senza puntatore: il tasto M passa dall'una all'altra
        let wanted: Vec<_> = (0..count).flat_map(|i| [(i, false), (i, true)]).collect();
        let mut images = self.grab(&wanted, None)?.into_iter();
        let grab_ms = ms(start);

        let compositor: WlCompositor = self.globals.bind(&qh, 4..=6, ())?;
        let shell: ZwlrLayerShellV1 = self.globals.bind(&qh, 1..=4, ()).map_err(|_| "il compositor non ha wlr-layer-shell")?;
        let viewporter: WpViewporter = self.globals.bind(&qh, 1..=1, ())?;
        let fractional: WpFractionalScaleManagerV1 = self.globals.bind(&qh, 1..=1, ())?;
        let seat: wl_seat::WlSeat = self.globals.bind(&qh, 1..=7, ())?;
        self.app.shape = self.globals.bind(&qh, 1..=1, ()).ok();
        if let Ok(manager) = self.globals.bind::<ZwlrVirtualPointerManagerV1, _, _>(&qh, 1..=2, ()) {
            self.app.virtual_pointer = Some(manager.create_virtual_pointer(Some(&seat), &qh, ()));
        }
        let label = Label::load(select.font.as_deref());
        self.app.accent = select.accent;

        for index in 0..count {
            let output = &self.app.outputs[index];
            let (plain, with_cursor) = (images.next().unwrap(), images.next());
            let scale = plain.width as f64 / output.logical.w.max(1) as f64;
            let surface = compositor.create_surface(&qh, ());
            let layer = shell.get_layer_surface(&surface, Some(&output.proxy), Layer::Overlay, "snapeight-overlay".into(), &qh, index);
            layer.set_anchor(Anchor::all());
            layer.set_exclusive_zone(-1);
            layer.set_keyboard_interactivity(KeyboardInteractivity::Exclusive);
            let viewport = viewporter.get_viewport(&surface, &qh, ());
            let fractional = fractional.get_fractional_scale(&surface, &qh, index);
            surface.commit();
            let font_px = ((13.0 * scale).round() as i32).clamp(13, 40);
            let state = State::new(plain.width, plain.height, label.metrics(font_px), select.options);
            let back = plain.clone();
            self.app.panes.push(Pane {
                output: index, surface, layer, viewport, fractional, scale, configured: false, plain, with_cursor, back, state,
                font_px, buffers: Vec::new(), busy: Vec::new(), stale: Vec::new(), waiting_frame: false, shown: false,
            });
        }
        self.app.label = Some(label);
        self.queue.roundtrip(&mut self.app)?;

        let mut shown_ms = 0.0;
        while self.app.outcome.is_none() {
            for index in 0..count {
                self.present(index)?;
            }
            if let (Some(at), true) = (self.app.first_frame, shown_ms == 0.0) {
                shown_ms = (at - start).as_secs_f64() * 1000.0;
            }
            if select.auto_close.is_some_and(|limit| start.elapsed() > limit) {
                self.app.outcome = Some(Outcome::Cancelled);
                break;
            }
            let mut timeout = select.auto_close.map(|_| Duration::from_millis(20));
            if let Some((_, at)) = self.app.repeat {
                timeout = Some(at.saturating_duration_since(Instant::now()));
            }
            self.wait(timeout)?;
            if let Some((key, at)) = self.app.repeat {
                if Instant::now() >= at {
                    let pause = Duration::from_millis(1000 / self.app.repeat_info.0.max(1) as u64);
                    self.app.repeat = Some((key, Instant::now() + pause));
                    self.app.key(key);
                }
            }
        }

        for pane in self.app.panes.drain(..) {
            pane.fractional.destroy();
            pane.viewport.destroy();
            pane.layer.destroy();
            pane.surface.destroy();
        }
        if let Some(pointer) = self.app.virtual_pointer.take() {
            pointer.destroy();
        }
        self.queue.roundtrip(&mut self.app)?;
        Ok((self.app.outcome.take().unwrap(), Timing { grab_ms, shown_ms }))
    }

    /// Aspetta eventi dal compositor, al massimo per `timeout`.
    fn wait(&mut self, timeout: Option<Duration>) -> Res<()> {
        if self.queue.dispatch_pending(&mut self.app)? > 0 {
            return Ok(());
        }
        self.conn.flush()?;
        let Some(guard) = self.queue.prepare_read() else { return Ok(()) };
        let mut poll = libc::pollfd { fd: guard.connection_fd().as_raw_fd(), events: libc::POLLIN, revents: 0 };
        let millis = timeout.map_or(-1, |t| t.as_millis().min(10_000) as i32 + 1);
        if unsafe { libc::poll(&mut poll, 1, millis) } > 0 {
            guard.read()?;
        }
        self.queue.dispatch_pending(&mut self.app)?;
        Ok(())
    }

    /// Manda al compositor ciò che è cambiato, se il monitor è pronto per un nuovo fotogramma.
    fn present(&mut self, index: usize) -> Res<()> {
        let qh = self.queue.handle();
        let pane = &mut self.app.panes[index];
        if !pane.configured || pane.waiting_frame {
            return Ok(());
        }
        // Dimensione logica arrotondata per eccesso e buffer della misura esatta corrispondente: ogni pixel
        // dell'immagine finisce su un pixel dello schermo anche con scala frazionaria.
        let logical = |physical: i32| (physical as f64 / pane.scale - 1e-6).ceil() as i32;
        let (lw, lh) = (logical(pane.plain.width), logical(pane.plain.height));
        let (bw, bh) = ((lw as f64 * pane.scale).round() as i32, (lh as f64 * pane.scale).round() as i32);
        if pane.buffers.is_empty() {
            for slot in 0..2 {
                pane.buffers.push(Shared::new(&self.shm, &qh, bw, bh, bw * 4, wl_shm::Format::Xrgb8888, index * 2 + slot)?);
                pane.busy.push(false);
                pane.stale.push(vec![pane.plain.rect()]);
            }
            pane.viewport.set_destination(lw, lh);
        }
        let Some(slot) = (0..2).find(|&s| !pane.busy[s]) else { return Ok(()) };
        if pane.stale[slot].is_empty() || (pane.shown && pane.stale.iter().all(|s| s.is_empty())) {
            return Ok(());
        }
        let rects = std::mem::take(&mut pane.stale[slot]);
        let data = pane.buffers[slot].data();
        for r in &rects {
            let r = r.intersect(pane.back.rect()).intersect(Rect::new(0, 0, bw, bh));
            for y in r.y..r.bottom() {
                let from = y as usize * pane.back.width as usize + r.x as usize;
                let source = &pane.back.pixels[from..from + r.w as usize];
                let to = (y as usize * bw as usize + r.x as usize) * 4;
                let bytes = unsafe { std::slice::from_raw_parts(source.as_ptr() as *const u8, source.len() * 4) };
                data[to..to + bytes.len()].copy_from_slice(bytes);
            }
            pane.surface.damage_buffer(r.x, r.y, r.w, r.h);
        }
        pane.surface.attach(Some(&pane.buffers[slot].buffer), 0, 0);
        pane.surface.frame(&qh, index);
        pane.surface.commit();
        pane.busy[slot] = true;
        pane.waiting_frame = true;
        pane.shown = true;
        self.conn.flush()?;
        Ok(())
    }
}

pub fn ms(since: Instant) -> f64 {
    since.elapsed().as_secs_f64() * 1000.0
}

fn read_pixels(data: &[u8], format: wl_shm::Format, w: i32, h: i32, stride: i32, inverted: bool) -> Res<Image> {
    use wl_shm::Format::*;
    let swap = match format {
        Argb8888 | Xrgb8888 => false,
        Abgr8888 | Xbgr8888 => true,
        other => return Err(format!("formato dei pixel non gestito: {other:?}").into()),
    };
    let mut image = Image::new(w, h);
    for y in 0..h as usize {
        let from = if inverted { h as usize - 1 - y } else { y } * stride as usize;
        let row = &data[from..from + w as usize * 4];
        let target = &mut image.pixels[y * w as usize..(y + 1) * w as usize];
        for (pixel, b) in target.iter_mut().zip(row.chunks_exact(4)) {
            *pixel = if swap { u32::from_le_bytes([b[2], b[1], b[0], 0]) } else { u32::from_le_bytes([b[0], b[1], b[2], 0]) };
        }
    }
    Ok(image)
}

/// I monitor ruotati arrivano nel verso del pannello: si raddrizzano.
fn upright(image: Image, transform: wl_output::Transform) -> Image {
    use wl_output::Transform::*;
    let (w, h) = (image.width, image.height);
    let turned = matches!(transform, _90 | _270 | Flipped90 | Flipped270);
    if transform == Normal {
        return image;
    }
    let mut out = if turned { Image::new(h, w) } else { Image::new(w, h) };
    for y in 0..out.height {
        for x in 0..out.width {
            let (sx, sy) = match transform {
                _90 => (y, h - 1 - x),
                _180 => (w - 1 - x, h - 1 - y),
                _270 => (w - 1 - y, x),
                Flipped => (w - 1 - x, y),
                Flipped90 => (y, x),
                Flipped180 => (x, h - 1 - y),
                Flipped270 => (w - 1 - y, h - 1 - x),
                _ => (x, y),
            };
            out.pixels[(y * out.width + x) as usize] = image.pixels[(sy * w + sx) as usize];
        }
    }
    out
}

impl App {
    fn apply(&mut self, index: usize, update: Update) {
        let rects = match update {
            Update::None => return,
            Update::Full => vec![self.panes[index].plain.rect()],
            Update::Dirty(list) => list,
        };
        let label = self.label.as_ref().unwrap();
        let pane = &mut self.panes[index];
        let screen = match &pane.with_cursor {
            Some(image) if pane.state.options.cursor => image,
            _ => &pane.plain,
        };
        for &rect in &rects {
            compose(&mut pane.back, screen, &pane.state, label, pane.font_px, self.accent, rect);
        }
        for stale in &mut pane.stale {
            stale.extend_from_slice(&rects);
        }
    }

    fn moved(&mut self) {
        let Some(index) = self.pointer_pane else { return };
        let pane = &mut self.panes[index];
        let physical = |v: f64| (v * pane.scale + 0.01).floor() as i32;
        let point = (physical(self.pointer_at.0), physical(self.pointer_at.1));
        pane.state.shift = self.shift;
        let update = pane.state.mouse_move(point);
        self.apply(index, update);
    }

    fn change_options(&mut self, change: impl Fn(&mut Options)) {
        for index in 0..self.panes.len() {
            let mut options = self.panes[index].state.options;
            change(&mut options);
            self.panes[index].state.set_options(options);
            self.apply(index, Update::Full);
        }
    }

    fn finish(&mut self, index: usize, region: Rect) {
        let pane = &self.panes[index];
        let options = pane.state.options;
        let screen = match &pane.with_cursor {
            Some(image) if options.cursor => image,
            _ => &pane.plain,
        };
        let output = &self.outputs[pane.output];
        self.outcome = Some(Outcome::Region(Selection {
            output: output.name.clone(),
            scale: pane.scale,
            region,
            logical: output.logical,
            options,
            bytes: screen.crop_bytes(region),
        }));
    }

    fn key(&mut self, key: u32) {
        let step = if self.ctrl { 10.0 } else { 1.0 };
        let region_only = self.panes.first().is_some_and(|p| p.state.options.region_only);
        match key {
            KEY_ESC => self.outcome = Some(Outcome::Cancelled),
            KEY_LEFT => self.nudge(-step, 0.0),
            KEY_RIGHT => self.nudge(step, 0.0),
            KEY_UP => self.nudge(0.0, -step),
            KEY_DOWN => self.nudge(0.0, step),
            KEY_ENTER | KEY_KP_ENTER => {
                if let Some(index) = self.pointer_pane {
                    let (update, region) = self.panes[index].state.enter();
                    self.apply(index, update);
                    if let Some(region) = region {
                        self.finish(index, region);
                    }
                }
            }
            KEY_SPACE | KEY_TAB if !region_only => self.outcome = Some(Outcome::Window),
            KEY_M => self.change_options(|o| o.cursor = !o.cursor),
            KEY_Z => self.change_options(|o| o.magnifier = !o.magnifier),
            KEY_T if !region_only => self.change_options(|o| o.ocr = !o.ocr),
            _ => {}
        }
    }

    /// Sposta il puntatore vero di pixel fisici.
    fn nudge(&mut self, dx: f64, dy: f64) {
        if let (Some(pointer), Some(index)) = (&self.virtual_pointer, self.pointer_pane) {
            let scale = self.panes[index].scale;
            pointer.motion(0, dx / scale, dy / scale);
            pointer.frame();
        }
    }
}

impl Dispatch<WlRegistry, GlobalListContents> for App {
    fn event(_: &mut Self, _: &WlRegistry, _: <WlRegistry as Proxy>::Event, _: &GlobalListContents, _: &Connection, _: &QueueHandle<Self>) {}
}

impl Dispatch<wl_output::WlOutput, usize> for App {
    fn event(app: &mut Self, _: &wl_output::WlOutput, event: wl_output::Event, &index: &usize, _: &Connection, _: &QueueHandle<Self>) {
        match event {
            wl_output::Event::Geometry { transform: WEnum::Value(transform), .. } => app.outputs[index].transform = transform,
            wl_output::Event::Name { name } => app.outputs[index].name = name,
            _ => {}
        }
    }
}

impl Dispatch<ZxdgOutputV1, usize> for App {
    fn event(app: &mut Self, _: &ZxdgOutputV1, event: zxdg_output_v1::Event, &index: &usize, _: &Connection, _: &QueueHandle<Self>) {
        let logical = &mut app.outputs[index].logical;
        match event {
            zxdg_output_v1::Event::LogicalPosition { x, y } => (logical.x, logical.y) = (x, y),
            zxdg_output_v1::Event::LogicalSize { width, height } => (logical.w, logical.h) = (width, height),
            _ => {}
        }
    }
}

impl Dispatch<ZwlrScreencopyFrameV1, usize> for App {
    fn event(app: &mut Self, proxy: &ZwlrScreencopyFrameV1, event: zwlr_screencopy_frame_v1::Event, &tag: &usize, _: &Connection, _: &QueueHandle<Self>) {
        use zwlr_screencopy_frame_v1::Event;
        let Some(frame) = app.frames.get_mut(tag) else { return };
        match event {
            Event::Buffer { format: WEnum::Value(format), width, height, stride } => {
                frame.info = Some((format, width as i32, height as i32, stride as i32));
                // Prima della versione 3 non c'è `buffer_done`
                frame.announced |= proxy.version() < 3;
            }
            Event::BufferDone => frame.announced = true,
            Event::Flags { flags: WEnum::Value(flags) } => frame.inverted = flags.contains(zwlr_screencopy_frame_v1::Flags::YInvert),
            Event::Ready { .. } => frame.done = Some(true),
            Event::Failed => frame.done = Some(false),
            _ => {}
        }
    }
}

impl Dispatch<ZwlrLayerSurfaceV1, usize> for App {
    fn event(app: &mut Self, layer: &ZwlrLayerSurfaceV1, event: zwlr_layer_surface_v1::Event, &index: &usize, _: &Connection, _: &QueueHandle<Self>) {
        match event {
            zwlr_layer_surface_v1::Event::Configure { serial, .. } => {
                layer.ack_configure(serial);
                app.panel_ready |= index == panel::TAG;
                if let Some(pane) = app.panes.get_mut(index) {
                    pane.configured = true;
                }
            }
            // Monitor staccato o overlay chiuso dal compositor
            zwlr_layer_surface_v1::Event::Closed => app.outcome = Some(Outcome::Cancelled),
            _ => {}
        }
    }
}

impl Dispatch<WpFractionalScaleV1, usize> for App {
    fn event(app: &mut Self, _: &WpFractionalScaleV1, event: wp_fractional_scale_v1::Event, &index: &usize, _: &Connection, _: &QueueHandle<Self>) {
        if let (wp_fractional_scale_v1::Event::PreferredScale { scale }, Some(pane)) = (event, app.panes.get_mut(index)) {
            // Dopo il primo disegno le misure dei buffer sono decise
            if pane.buffers.is_empty() {
                pane.scale = scale as f64 / 120.0;
            }
        }
    }
}

impl Dispatch<WlBuffer, usize> for App {
    fn event(app: &mut Self, _: &WlBuffer, _: <WlBuffer as Proxy>::Event, &tag: &usize, _: &Connection, _: &QueueHandle<Self>) {
        if let Some(pane) = app.panes.get_mut(tag / 2) {
            pane.busy[tag % 2] = false;
        }
    }
}

impl Dispatch<WlCallback, usize> for App {
    fn event(app: &mut Self, _: &WlCallback, _: <WlCallback as Proxy>::Event, &index: &usize, _: &Connection, _: &QueueHandle<Self>) {
        app.first_frame.get_or_insert_with(Instant::now);
        if let Some(pane) = app.panes.get_mut(index) {
            pane.waiting_frame = false;
        }
    }
}

impl Dispatch<wl_seat::WlSeat, ()> for App {
    fn event(app: &mut Self, seat: &wl_seat::WlSeat, event: wl_seat::Event, _: &(), _: &Connection, qh: &QueueHandle<Self>) {
        let wl_seat::Event::Capabilities { capabilities: WEnum::Value(found) } = event else { return };
        if found.contains(wl_seat::Capability::Pointer) && app.pointer.is_none() {
            let pointer = seat.get_pointer(qh, ());
            app.shape_device = app.shape.as_ref().map(|manager| manager.get_pointer(&pointer, qh, ()));
            app.pointer = Some(pointer);
        }
        if found.contains(wl_seat::Capability::Keyboard) && app.keyboard.is_none() {
            app.keyboard = Some(seat.get_keyboard(qh, ()));
        }
    }
}

impl Dispatch<wl_pointer::WlPointer, ()> for App {
    fn event(app: &mut Self, _: &wl_pointer::WlPointer, event: wl_pointer::Event, _: &(), _: &Connection, _: &QueueHandle<Self>) {
        match event {
            wl_pointer::Event::Enter { serial, surface, surface_x, surface_y } => {
                if let Some(device) = &app.shape_device {
                    device.set_shape(serial, Shape::Crosshair);
                }
                app.pointer_pane = app.panes.iter().position(|p| p.surface == surface);
                app.pointer_at = (surface_x, surface_y);
                app.entered = Some(surface);
                app.moved();
            }
            wl_pointer::Event::Leave { .. } => {
                if let Some(index) = app.pointer_pane.take() {
                    if index < app.panes.len() {
                        let update = app.panes[index].state.mouse_leave();
                        app.apply(index, update);
                    }
                }
            }
            wl_pointer::Event::Motion { surface_x, surface_y, .. } => {
                app.pointer_at = (surface_x, surface_y);
                app.moved();
            }
            wl_pointer::Event::Button { button, state: WEnum::Value(state), .. } => {
                let pressed = state == wl_pointer::ButtonState::Pressed;
                if app.panel_ready && pressed {
                    app.outcome = Some(Outcome::Cancelled);
                }
                let Some(index) = app.pointer_pane else { return };
                if button == BTN_LEFT && pressed {
                    app.panes[index].state.mouse_down();
                } else if button == BTN_LEFT {
                    if let Some(region) = app.panes[index].state.mouse_up() {
                        app.finish(index, region);
                    }
                } else if pressed {
                    if app.panes[index].state.dragging() {
                        let update = app.panes[index].state.cancel_drag();
                        app.apply(index, update);
                    } else {
                        app.outcome = Some(Outcome::Cancelled);
                    }
                }
            }
            _ => {}
        }
    }
}

impl Dispatch<wl_keyboard::WlKeyboard, ()> for App {
    fn event(app: &mut Self, _: &wl_keyboard::WlKeyboard, event: wl_keyboard::Event, _: &(), _: &Connection, _: &QueueHandle<Self>) {
        match event {
            wl_keyboard::Event::Key { key, state: WEnum::Value(wl_keyboard::KeyState::Pressed), .. } => {
                app.key(key);
                let arrow = matches!(key, KEY_LEFT | KEY_RIGHT | KEY_UP | KEY_DOWN) && app.repeat_info.0 > 0;
                app.repeat = arrow.then(|| (key, Instant::now() + Duration::from_millis(app.repeat_info.1 as u64)));
            }
            wl_keyboard::Event::Key { key, .. } if app.repeat.is_some_and(|(k, _)| k == key) => app.repeat = None,
            wl_keyboard::Event::Leave { .. } => app.repeat = None,
            wl_keyboard::Event::Modifiers { mods_depressed, .. } => {
                app.shift = mods_depressed & 1 != 0;
                app.ctrl = mods_depressed & 4 != 0;
            }
            wl_keyboard::Event::RepeatInfo { rate, delay } => app.repeat_info = (rate, delay),
            _ => {}
        }
    }
}

delegate_noop!(App: WlCompositor);
delegate_noop!(App: WlShmPool);
delegate_noop!(App: ZwlrScreencopyManagerV1);
delegate_noop!(App: ZwlrLayerShellV1);
delegate_noop!(App: WpViewporter);
delegate_noop!(App: WpViewport);
delegate_noop!(App: WpFractionalScaleManagerV1);
delegate_noop!(App: ZxdgOutputManagerV1);
delegate_noop!(App: WpCursorShapeManagerV1);
delegate_noop!(App: WpCursorShapeDeviceV1);
delegate_noop!(App: ZwlrVirtualPointerManagerV1);
delegate_noop!(App: ZwlrVirtualPointerV1);
delegate_noop!(App: ignore wl_shm::WlShm);
delegate_noop!(App: ignore WlSurface);
