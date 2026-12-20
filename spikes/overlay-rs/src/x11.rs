//! Overlay su X11: schermo letto con MIT-SHM, composto in memoria e mandato alla finestra con ShmPutImage.
//! Nessuna libreria di sistema: `x11rb` parla il protocollo direttamente sul socket.

use std::collections::VecDeque;
use std::error::Error;
use std::os::fd::{AsRawFd, FromRawFd, OwnedFd};
use std::sync::atomic::{AtomicBool, Ordering};
use std::time::Instant;

use x11rb::connection::Connection;
use x11rb::protocol::shm::{self, ConnectionExt as _};
use x11rb::protocol::xfixes::ConnectionExt as _;
use x11rb::protocol::xproto::*;
use x11rb::protocol::Event;
use x11rb::rust_connection::RustConnection;
use x11rb::wrapper::ConnectionExt as _;

use crate::core::{outside, Rect, State, Update, WindowInfo, ZOOM};
use crate::{ms, Run};

type Res<T> = Result<T, Box<dyn Error>>;

const ACCENT: u32 = 0xFF8A65;
const RED: u32 = 0xFF4040;
const PANEL: u32 = 0x2B2B2B;
const WHITE: u32 = 0xFFFFFF;
/// Il font "fixed" del server: 6 x 13, con la linea di base a 10 px.
const FONT_HEIGHT: i32 = 13;
const FONT_WIDTH: i32 = 6;
const FONT_ASCENT: i32 = 10;

/// Memoria condivisa col server X (memfd passato con MIT-SHM 1.2): i pixel non viaggiano sul socket.
struct Segment {
    id: shm::Seg,
    ptr: *mut u32,
    pixels: usize,
}

impl Segment {
    fn new(conn: &RustConnection, pixels: usize) -> Res<Self> {
        let bytes = pixels * 4;
        unsafe {
            let fd = libc::memfd_create(c"overlay-spike".as_ptr(), libc::MFD_CLOEXEC);
            if fd < 0 {
                return Err("memfd_create non riuscita".into());
            }
            let fd = OwnedFd::from_raw_fd(fd);
            if libc::ftruncate(fd.as_raw_fd(), bytes as libc::off_t) != 0 {
                return Err("ftruncate non riuscita".into());
            }
            let ptr = libc::mmap(
                std::ptr::null_mut(),
                bytes,
                libc::PROT_READ | libc::PROT_WRITE,
                libc::MAP_SHARED,
                fd.as_raw_fd(),
                0,
            );
            if ptr == libc::MAP_FAILED {
                return Err("mmap non riuscita".into());
            }
            let id = conn.generate_id()?;
            conn.shm_attach_fd(id, fd, false)?;
            Ok(Self { id, ptr: ptr as *mut u32, pixels })
        }
    }

    fn free(self, conn: &RustConnection) {
        let _ = conn.shm_detach(self.id);
        unsafe {
            libc::munmap(self.ptr as *mut libc::c_void, self.pixels * 4);
        }
    }
}

pub struct Session {
    conn: RustConnection,
    root: Window,
    width: u16,
    height: u16,
    depth: u8,
    cursor: Cursor,
    font: Option<Font>,
    xfixes: bool,
    server: String,
}

pub fn startup_ms() -> Option<f64> {
    None
}

fn fill(back: &mut [u32], width: usize, rect: Rect, clip: Rect, color: u32) {
    let r = rect.intersect(clip);
    if r.is_empty() {
        return;
    }
    for y in r.y..r.bottom() {
        let start = y as usize * width + r.x as usize;
        back[start..start + r.w as usize].fill(color);
    }
}

fn frame(back: &mut [u32], width: usize, r: Rect, clip: Rect, color: u32) {
    fill(back, width, Rect::new(r.x, r.y, r.w, 1), clip, color);
    fill(back, width, Rect::new(r.x, r.bottom() - 1, r.w, 1), clip, color);
    fill(back, width, Rect::new(r.x, r.y, 1, r.h), clip, color);
    fill(back, width, Rect::new(r.right() - 1, r.y, 1, r.h), clip, color);
}

/// Mescola `color` con opacità `alpha` su 256.
fn blend(back: &mut [u32], width: usize, rect: Rect, clip: Rect, color: u32, alpha: u32) {
    let r = rect.intersect(clip);
    if r.is_empty() {
        return;
    }
    let keep = 256 - alpha;
    for y in r.y..r.bottom() {
        let start = y as usize * width + r.x as usize;
        for pixel in &mut back[start..start + r.w as usize] {
            let c = *pixel;
            let red_blue = (((c & 0xFF00FF) * keep + (color & 0xFF00FF) * alpha) >> 8) & 0xFF00FF;
            let green = (((c & 0x00FF00) * keep + (color & 0x00FF00) * alpha) >> 8) & 0x00FF00;
            *pixel = red_blue | green;
        }
    }
}

struct Painter<'a> {
    session: &'a Session,
    window: Window,
    gc: Gcontext,
    screen: Segment,
    back: Segment,
    full: Rect,
    state: State,
}

impl Painter<'_> {
    /// Compone un rettangolo nel buffer di appoggio: schermo congelato, oscuramento, bordo, croce e lente.
    fn compose(&mut self, clip: Rect) {
        let clip = clip.intersect(self.full);
        if clip.is_empty() {
            return;
        }
        let width = self.full.w as usize;
        // I due segmenti sono memoria distinta di questo processo, grande quanto lo schermo
        let screen = unsafe { std::slice::from_raw_parts(self.screen.ptr, self.screen.pixels) };
        let back = unsafe { std::slice::from_raw_parts_mut(self.back.ptr, self.back.pixels) };
        let v = &self.state.visual;

        for y in clip.y..clip.bottom() {
            let start = y as usize * width + clip.x as usize;
            let end = start + clip.w as usize;
            back[start..end].copy_from_slice(&screen[start..end]);
        }
        if v.dim {
            for area in outside(clip, v.frame) {
                // 110 su 255, come l'oscuramento della versione Windows
                blend(back, width, area, clip, 0, 110);
            }
        }
        if let Some(f) = v.frame {
            fill(back, width, Rect::new(f.x - 2, f.y - 2, f.w + 4, 2), clip, ACCENT);
            fill(back, width, Rect::new(f.x - 2, f.bottom(), f.w + 4, 2), clip, ACCENT);
            fill(back, width, Rect::new(f.x - 2, f.y, 2, f.h), clip, ACCENT);
            fill(back, width, Rect::new(f.right(), f.y, 2, f.h), clip, ACCENT);
        }
        if let Some((x, y)) = v.cross {
            fill(back, width, Rect::new(0, y, self.full.w, 1), clip, RED);
            fill(back, width, Rect::new(x, 0, 1, self.full.h), clip, RED);
        }
        if !v.magnifier.is_empty() && v.magnifier.intersects(clip) {
            let rect = v.magnifier;
            let full = self.full;
            let side = rect.w - 2;
            let cells = side / ZOOM;
            let inner = Rect::new(rect.x + 1, rect.y + 1, side, side);
            let (mx, my) = self.state.mouse;
            fill(back, width, rect, full, 0);
            for cy in 0..cells {
                let sy = my - cells / 2 + cy;
                if sy < 0 || sy >= full.h {
                    continue;
                }
                for cx in 0..cells {
                    let sx = mx - cells / 2 + cx;
                    if sx < 0 || sx >= full.w {
                        continue;
                    }
                    let pixel = screen[sy as usize * width + sx as usize] & 0xFF_FFFF;
                    fill(back, width, Rect::new(inner.x + cx * ZOOM, inner.y + cy * ZOOM, ZOOM, ZOOM), full, pixel);
                }
            }
            for i in 1..cells {
                blend(back, width, Rect::new(inner.x + i * ZOOM, inner.y, 1, side), full, 0x808080, 50);
                blend(back, width, Rect::new(inner.x, inner.y + i * ZOOM, side, 1), full, 0x808080, 50);
            }
            let center = (inner.x + cells / 2 * ZOOM, inner.y + cells / 2 * ZOOM);
            frame(back, width, Rect::new(center.0 - 1, center.1 - 1, ZOOM + 2, ZOOM + 2), full, 0);
            frame(back, width, Rect::new(center.0, center.1, ZOOM, ZOOM), full, WHITE);

            let footer = Rect::new(rect.x, inner.bottom() + 1, rect.w, rect.bottom() - inner.bottom() - 1);
            fill(back, width, footer, full, PANEL);
            fill(back, width, Rect::new(footer.x + 5, footer.y + 4, footer.h - 8, footer.h - 8), full, self.pixel_under_mouse());
            frame(back, width, rect, full, WHITE);
        }
        if !v.label.is_empty() && v.label.intersects(clip) {
            fill(back, width, v.label, clip, PANEL);
        }
    }

    fn pixel_under_mouse(&self) -> u32 {
        let (mx, my) = self.state.mouse;
        if !self.full.contains(mx, my) {
            return 0;
        }
        unsafe { *self.screen.ptr.add((my * self.full.w + mx) as usize) & 0xFF_FFFF }
    }

    fn put(&self, clip: Rect) -> Res<()> {
        let c = clip.intersect(self.full);
        if c.is_empty() {
            return Ok(());
        }
        self.session.conn.shm_put_image(
            self.window,
            self.gc,
            self.full.w as u16,
            self.full.h as u16,
            c.x as u16,
            c.y as u16,
            c.w as u16,
            c.h as u16,
            c.x as i16,
            c.y as i16,
            self.session.depth,
            ImageFormat::Z_PIXMAP.into(),
            false,
            self.back.id,
            0,
        )?;
        Ok(())
    }

    /// I testi li disegna il server col suo font, sopra l'immagine appena mandata.
    fn texts(&self) -> Res<()> {
        if self.session.font.is_none() {
            return Ok(());
        }
        let conn = &self.session.conn;
        let v = &self.state.visual;
        if !v.label.is_empty() {
            conn.image_text8(self.window, self.gc, (v.label.x + 6) as i16, (v.label.y + 4 + FONT_ASCENT) as i16, v.text.as_bytes())?;
        }
        if !v.magnifier.is_empty() {
            let footer_height = FONT_HEIGHT + 8;
            let top = v.magnifier.bottom() - footer_height;
            let (mx, my) = self.state.mouse;
            let label = format!("{}, {}   #{:06X}", mx, my, self.pixel_under_mouse());
            conn.image_text8(
                self.window,
                self.gc,
                (v.magnifier.x + footer_height) as i16,
                (top + 4 + FONT_ASCENT) as i16,
                label.as_bytes(),
            )?;
        }
        Ok(())
    }

    /// Compone e manda i rettangoli, poi aspetta che il server li abbia letti dalla memoria condivisa.
    fn paint(&mut self, rects: &[Rect]) -> Res<()> {
        for rect in rects {
            self.compose(*rect);
        }
        for rect in rects {
            self.put(*rect)?;
        }
        self.texts()?;
        self.session.conn.sync()?;
        Ok(())
    }
}

impl Session {
    pub fn new() -> Res<Self> {
        let (conn, screen_number) = x11rb::connect(None)?;
        let setup = conn.setup();
        let screen = &setup.roots[screen_number];
        let (root, width, height, depth) = (screen.root, screen.width_in_pixels, screen.height_in_pixels, screen.root_depth);
        let bits = setup.pixmap_formats.iter().find(|f| f.depth == depth).map(|f| f.bits_per_pixel);
        let server = format!("{} {}", String::from_utf8_lossy(&setup.vendor), setup.release_number);
        if bits != Some(32) {
            return Err(format!("schermo a {depth} bit non gestito in questa prova (servono 32 bit per pixel)").into());
        }
        let version = conn.shm_query_version()?.reply()?;
        if (version.major_version, version.minor_version) < (1, 2) {
            return Err("il server X non ha MIT-SHM 1.2".into());
        }

        // Croce dal font dei cursori del server (glifo 34 = crosshair)
        let cursor_font = conn.generate_id()?;
        conn.open_font(cursor_font, b"cursor")?;
        let cursor = conn.generate_id()?;
        conn.create_glyph_cursor(cursor, cursor_font, cursor_font, 34, 35, 0, 0, 0, 0xFFFF, 0xFFFF, 0xFFFF)?;
        let font_id = conn.generate_id()?;
        let font = conn.open_font(font_id, b"fixed")?.check().is_ok().then_some(font_id);
        let xfixes = conn.xfixes_query_version(5, 0).ok().and_then(|cookie| cookie.reply().ok()).is_some();

        Ok(Session { conn, root, width, height, depth, cursor, font, xfixes, server })
    }

    pub fn describe(&self) -> String {
        format!("X11 (MIT-SHM): schermo {} x {} px a {} bit, server \"{}\"", self.width, self.height, self.depth, self.server)
    }

    /// Le finestre di primo livello visibili, la prima è quella più in alto. Le richieste partono tutte insieme.
    fn snapshot(&self) -> Res<Vec<WindowInfo>> {
        let conn = &self.conn;
        let children = conn.query_tree(self.root)?.reply()?.children;
        let mut cookies = Vec::with_capacity(children.len());
        for &child in &children {
            cookies.push((
                conn.get_window_attributes(child)?,
                conn.get_geometry(child)?,
                conn.get_property(false, child, AtomEnum::WM_NAME, AtomEnum::STRING, 0, 64)?,
            ));
        }
        let full = Rect::new(0, 0, self.width as i32, self.height as i32);
        let mut result = Vec::with_capacity(children.len());
        for (attributes, geometry, name) in cookies {
            let (attributes, geometry, name) = (attributes.reply(), geometry.reply(), name.reply());
            let (Ok(attributes), Ok(geometry)) = (attributes, geometry) else { continue };
            if attributes.map_state != MapState::VIEWABLE || attributes.class != WindowClass::INPUT_OUTPUT {
                continue;
            }
            let bounds = Rect::new(geometry.x as i32, geometry.y as i32, geometry.width as i32, geometry.height as i32).intersect(full);
            if bounds.w < 2 || bounds.h < 2 {
                continue;
            }
            let title = name.map(|property| String::from_utf8_lossy(&property.value).into_owned()).unwrap_or_default();
            result.push(WindowInfo { bounds, title });
        }
        result.reverse();
        Ok(result)
    }

    /// Una comparsa dell'overlay. Con `auto_close` si chiude appena finito il primo disegno.
    pub fn run_once(&self, auto_close: bool) -> Res<(Run, Option<Rect>)> {
        let conn = &self.conn;
        let t0 = Instant::now();
        let (width, height) = (self.width, self.height);
        let pixels = width as usize * height as usize;
        let full = Rect::new(0, 0, width as i32, height as i32);

        let screen = Segment::new(conn, pixels)?;
        conn.shm_get_image(self.root, 0, 0, width, height, !0, ImageFormat::Z_PIXMAP.into(), screen.id, 0)?.reply()?;
        if self.xfixes {
            let _cursor = conn.xfixes_get_cursor_image()?.reply();
        }
        let grab_ms = ms(t0);

        let started = Instant::now();
        let windows = self.snapshot()?;
        let windows_ms = ms(started);
        let count = windows.len();

        let pointer = conn.query_pointer(self.root)?.reply()?;
        let mouse = (pointer.root_x as i32, pointer.root_y as i32);
        let state = State::new(full.w, full.h, vec![full], windows, mouse, FONT_HEIGHT, FONT_WIDTH);

        let window = conn.generate_id()?;
        let events = EventMask::EXPOSURE
            | EventMask::KEY_PRESS
            | EventMask::BUTTON_PRESS
            | EventMask::BUTTON_RELEASE
            | EventMask::POINTER_MOTION;
        conn.create_window(
            x11rb::COPY_DEPTH_FROM_PARENT,
            window,
            self.root,
            0,
            0,
            width,
            height,
            0,
            WindowClass::INPUT_OUTPUT,
            x11rb::COPY_FROM_PARENT,
            // Senza sfondo: il server non cancella niente prima del nostro disegno
            &CreateWindowAux::new().override_redirect(1).event_mask(events).cursor(self.cursor),
        )?;
        let gc = conn.generate_id()?;
        let mut values = CreateGCAux::new().foreground(WHITE).background(PANEL).graphics_exposures(0);
        if let Some(font) = self.font {
            values = values.font(font);
        }
        conn.create_gc(gc, window, &values)?;
        conn.map_window(window)?;
        conn.flush()?;

        let back = Segment::new(conn, pixels)?;
        let mut painter = Painter { session: self, window, gc, screen, back, full, state };
        let mut first_paint_ms = None;
        let mut compose_ms = 0.0;
        let mut result = None;
        let mut queue = VecDeque::new();

        'events: loop {
            if queue.is_empty() {
                queue.push_back(conn.wait_for_event()?);
            }
            while let Some(event) = conn.poll_for_event()? {
                queue.push_back(event);
            }
            while let Some(event) = queue.pop_front() {
                match event {
                    Event::Expose(expose) if expose.count == 0 => {
                        let started = Instant::now();
                        painter.compose(full);
                        let composed = ms(started);
                        painter.put(full)?;
                        painter.texts()?;
                        conn.sync()?;
                        if first_paint_ms.is_none() {
                            first_paint_ms = Some(ms(t0));
                            compose_ms = composed;
                            if auto_close {
                                // Una volta sola, fuori dal tempo misurato: il server ha davvero il nostro disegno?
                                static VERIFIED: AtomicBool = AtomicBool::new(false);
                                if !VERIFIED.swap(true, Ordering::Relaxed) {
                                    let x = painter.state.mouse.0.clamp(0, full.w - 1) as i16;
                                    match conn.get_image(ImageFormat::Z_PIXMAP, window, x, 0, 1, 1, !0)?.reply() {
                                        Ok(image) if image.data.len() >= 3 => println!(
                                            "verifica: il pixel della croce riletto dalla finestra è #{:02X}{:02X}{:02X} (atteso #FF4040), mouse in {:?}",
                                            image.data[2], image.data[1], image.data[0], painter.state.mouse
                                        ),
                                        _ => println!("verifica: pixel della finestra non leggibile"),
                                    }
                                }
                                break 'events;
                            }
                            // Una finestra override-redirect non riceve il fuoco dal gestore delle finestre
                            let _ = conn.grab_keyboard(true, window, x11rb::CURRENT_TIME, GrabMode::ASYNC, GrabMode::ASYNC)?.reply();
                        }
                    }
                    Event::MotionNotify(motion) => {
                        // Se in coda c'è già un movimento più recente, questo si salta
                        if queue.iter().any(|next| matches!(next, Event::MotionNotify(_))) {
                            continue;
                        }
                        match painter.state.mouse_move(motion.event_x as i32, motion.event_y as i32) {
                            Update::None => {}
                            Update::Full => painter.paint(&[full])?,
                            Update::Dirty(list) => painter.paint(&list)?,
                        }
                    }
                    Event::ButtonPress(button) => {
                        if button.detail != 1 {
                            break 'events;
                        }
                        painter.state.mouse_down(button.event_x as i32, button.event_y as i32);
                    }
                    Event::ButtonRelease(button) if button.detail == 1 => {
                        if let Some(region) = painter.state.mouse_up() {
                            result = Some(region);
                            break 'events;
                        }
                    }
                    Event::KeyPress(_) => break 'events,
                    Event::Error(error) => eprintln!("errore X11: {error:?}"),
                    _ => {}
                }
            }
        }

        conn.destroy_window(window)?;
        conn.free_gc(gc)?;
        let Painter { screen, back, .. } = painter;
        screen.free(conn);
        back.free(conn);
        conn.sync()?;

        let run = Run { grab_ms, windows_ms, windows: count, compose_ms, total_ms: first_paint_ms.unwrap_or(f64::NAN) };
        Ok((run, result))
    }
}
