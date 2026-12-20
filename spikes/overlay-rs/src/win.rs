//! Overlay su Windows: lo stesso disegno di `SelectionOverlay` (BitBlt, GdiAlphaBlend), con le API Win32 chiamate direttamente.

use std::cell::Cell;
use std::error::Error;
use std::ffi::c_void;
use std::mem::{size_of, zeroed};
use std::ptr::{null, null_mut};
use std::time::{Instant, SystemTime, UNIX_EPOCH};

use windows_sys::Win32::Foundation::*;
use windows_sys::Win32::Graphics::Dwm::{DwmGetWindowAttribute, DWMWA_CLOAKED, DWMWA_EXTENDED_FRAME_BOUNDS};
use windows_sys::Win32::Graphics::Gdi::*;
use windows_sys::Win32::System::LibraryLoader::GetModuleHandleW;
use windows_sys::Win32::System::Threading::{GetCurrentProcess, GetCurrentProcessId, GetProcessTimes};
use windows_sys::Win32::UI::HiDpi::{SetProcessDpiAwarenessContext, DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2};
use windows_sys::Win32::UI::Input::KeyboardAndMouse::{ReleaseCapture, SetCapture, VK_ESCAPE};
use windows_sys::Win32::UI::WindowsAndMessaging::*;

use crate::core::{outside, Rect, State, Update, WindowInfo, ZOOM};
use crate::{ms, Run};

const fn rgb(r: u8, g: u8, b: u8) -> u32 {
    r as u32 | (g as u32) << 8 | (b as u32) << 16
}

const DIM: BLENDFUNCTION = BLENDFUNCTION { BlendOp: 0, BlendFlags: 0, SourceConstantAlpha: 110, AlphaFormat: 0 };
const GRID: BLENDFUNCTION = BLENDFUNCTION { BlendOp: 0, BlendFlags: 0, SourceConstantAlpha: 50, AlphaFormat: 0 };

fn wide(text: &str) -> Vec<u16> {
    text.encode_utf16().chain(Some(0)).collect()
}

/// Bitmap a 32 bit con il suo DC di memoria, come `DibSurface` in C#.
struct Dib {
    dc: HDC,
    bitmap: HBITMAP,
    old: HGDIOBJ,
    bits: *mut u32,
    w: i32,
    h: i32,
}

impl Dib {
    unsafe fn new(w: i32, h: i32) -> Dib {
        let mut info: BITMAPINFO = zeroed();
        info.bmiHeader.biSize = size_of::<BITMAPINFOHEADER>() as u32;
        info.bmiHeader.biWidth = w;
        info.bmiHeader.biHeight = -h;
        info.bmiHeader.biPlanes = 1;
        info.bmiHeader.biBitCount = 32;
        let dc = CreateCompatibleDC(null_mut());
        let mut bits: *mut c_void = null_mut();
        let bitmap = CreateDIBSection(dc, &info, DIB_RGB_COLORS, &mut bits, null_mut(), 0);
        assert!(!bitmap.is_null(), "CreateDIBSection {w}x{h} non riuscita");
        let old = SelectObject(dc, bitmap);
        Dib { dc, bitmap, old, bits: bits as *mut u32, w, h }
    }
}

impl Drop for Dib {
    fn drop(&mut self) {
        unsafe {
            SelectObject(self.dc, self.old);
            DeleteObject(self.bitmap);
            DeleteDC(self.dc);
        }
    }
}

/// Quello che un programma residente tiene pronto tra una cattura e l'altra.
pub struct Session {
    instance: HINSTANCE,
    class: Vec<u16>,
    font: HFONT,
    font_height: i32,
    char_width: i32,
    accent: HBRUSH,
    red: HBRUSH,
    black: HBRUSH,
    white: HBRUSH,
    panel: HBRUSH,
    black_px: Dib,
    grid_px: Dib,
}

struct Overlay {
    session: *const Session,
    origin: (i32, i32),
    screen: Dib,
    back: Option<Dib>,
    state: State,
    auto_close: bool,
    t0: Instant,
    first_paint_ms: Option<f64>,
    compose_ms: f64,
    result: Option<Rect>,
}

thread_local! {
    static CURRENT: Cell<*mut Overlay> = const { Cell::new(null_mut()) };
}

pub fn startup_ms() -> Option<f64> {
    unsafe {
        let mut created: FILETIME = zeroed();
        let mut exit: FILETIME = zeroed();
        let mut kernel: FILETIME = zeroed();
        let mut user: FILETIME = zeroed();
        if GetProcessTimes(GetCurrentProcess(), &mut created, &mut exit, &mut kernel, &mut user) == 0 {
            return None;
        }
        // FILETIME: intervalli di 100 ns dal 1601; 116444736000000000 è il 1970
        let created = ((created.dwHighDateTime as u64) << 32 | created.dwLowDateTime as u64) as i128 - 116_444_736_000_000_000;
        let now = SystemTime::now().duration_since(UNIX_EPOCH).ok()?.as_nanos() as i128 / 100;
        Some((now - created) as f64 / 10_000.0)
    }
}

unsafe fn fill(dc: HDC, r: Rect, brush: HBRUSH) {
    let rect = RECT { left: r.x, top: r.y, right: r.right(), bottom: r.bottom() };
    FillRect(dc, &rect, brush);
}

unsafe fn frame(dc: HDC, r: Rect, brush: HBRUSH) {
    let rect = RECT { left: r.x, top: r.y, right: r.right(), bottom: r.bottom() };
    FrameRect(dc, &rect, brush);
}

unsafe fn text(dc: HDC, font: HFONT, x: i32, y: i32, value: &str) {
    let chars: Vec<u16> = value.encode_utf16().collect();
    SelectObject(dc, font);
    SetBkMode(dc, TRANSPARENT as _);
    SetTextColor(dc, rgb(255, 255, 255));
    TextOutW(dc, x, y, chars.as_ptr(), chars.len() as i32);
}

unsafe extern "system" fn monitor_proc(_monitor: HMONITOR, _dc: HDC, rect: *mut RECT, data: LPARAM) -> BOOL {
    let list = &mut *(data as *mut Vec<RECT>);
    list.push(*rect);
    1
}

/// Le finestre visibili in ordine Z, come `WindowFinder.Snapshot`; i rettangoli sono in coordinate dell'overlay.
unsafe fn snapshot(virt: Rect) -> Vec<WindowInfo> {
    let mut result = Vec::with_capacity(64);
    let own = GetCurrentProcessId();
    let mut h = GetTopWindow(null_mut());
    while !h.is_null() {
        let next = GetWindow(h, GW_HWNDNEXT);
        'window: {
            if IsWindowVisible(h) == 0 || IsIconic(h) != 0 {
                break 'window;
            }
            let mut cloaked = 0i32;
            if DwmGetWindowAttribute(h, DWMWA_CLOAKED as u32, &mut cloaked as *mut i32 as *mut c_void, 4) == 0 && cloaked != 0 {
                break 'window;
            }
            if GetWindowLongPtrW(h, GWL_EXSTYLE) as u32 & WS_EX_TRANSPARENT != 0 {
                break 'window;
            }
            let mut pid = 0u32;
            GetWindowThreadProcessId(h, &mut pid);
            if pid == own {
                break 'window;
            }

            let mut rect: RECT = zeroed();
            let framed = DwmGetWindowAttribute(h, DWMWA_EXTENDED_FRAME_BOUNDS as u32, &mut rect as *mut RECT as *mut c_void, 16) == 0
                && rect.right > rect.left
                && rect.bottom > rect.top;
            if !framed && GetWindowRect(h, &mut rect) == 0 {
                break 'window;
            }
            let bounds = Rect::from_ltrb(rect.left, rect.top, rect.right, rect.bottom).intersect(virt);
            if bounds.w < 2 || bounds.h < 2 {
                break 'window;
            }
            let mut title = [0u16; 256];
            let length = GetWindowTextW(h, title.as_mut_ptr(), title.len() as i32).max(0) as usize;
            result.push(WindowInfo {
                bounds: Rect::new(bounds.x - virt.x, bounds.y - virt.y, bounds.w, bounds.h),
                title: String::from_utf16_lossy(&title[..length]),
            });
        }
        h = next;
    }
    result
}

/// Il puntatore del mouse in una bitmap, come `ScreenGrabber.CaptureCursor`.
unsafe fn capture_cursor() -> Option<Dib> {
    let mut info: CURSORINFO = zeroed();
    info.cbSize = size_of::<CURSORINFO>() as u32;
    if GetCursorInfo(&mut info) == 0 || info.flags & CURSOR_SHOWING == 0 || info.hCursor.is_null() {
        return None;
    }
    let copy = CopyIcon(info.hCursor);
    if copy.is_null() {
        return None;
    }
    let mut image = None;
    let mut icon: ICONINFO = zeroed();
    if GetIconInfo(copy, &mut icon) != 0 {
        if !icon.hbmMask.is_null() {
            DeleteObject(icon.hbmMask);
        }
        if !icon.hbmColor.is_null() {
            DeleteObject(icon.hbmColor);
        }
        let size = GetSystemMetrics(SM_CXCURSOR).max(32);
        let dib = Dib::new(size, size);
        DrawIconEx(dib.dc, 0, 0, copy, 0, 0, 0, null_mut(), DI_NORMAL);
        image = Some(dib);
    }
    DestroyIcon(copy);
    image
}

fn virtual_screen() -> Rect {
    unsafe {
        Rect::new(
            GetSystemMetrics(SM_XVIRTUALSCREEN),
            GetSystemMetrics(SM_YVIRTUALSCREEN),
            GetSystemMetrics(SM_CXVIRTUALSCREEN),
            GetSystemMetrics(SM_CYVIRTUALSCREEN),
        )
    }
}

impl Overlay {
    /// Compone un rettangolo nella bitmap di appoggio e lo copia sul DC di destinazione, come `Compose` in C#.
    unsafe fn compose(&mut self, target: HDC, clip: Rect) {
        let full = Rect::new(0, 0, self.screen.w, self.screen.h);
        let clip = clip.intersect(full);
        if clip.is_empty() {
            return;
        }
        if self.back.is_none() {
            self.back = Some(Dib::new(full.w, full.h));
        }
        let back = self.back.as_ref().unwrap().dc;
        let s = &*self.session;
        let v = &self.state.visual;

        BitBlt(back, clip.x, clip.y, clip.w, clip.h, self.screen.dc, clip.x, clip.y, SRCCOPY);
        if v.dim {
            for area in outside(clip, v.frame) {
                GdiAlphaBlend(back, area.x, area.y, area.w, area.h, s.black_px.dc, 0, 0, 1, 1, DIM);
            }
        }

        let saved = SaveDC(back);
        IntersectClipRect(back, clip.x, clip.y, clip.right(), clip.bottom());
        if let Some(f) = v.frame {
            // Bordo di 2 px tutto all'esterno: i pixel selezionati restano visibili
            fill(back, Rect::new(f.x - 2, f.y - 2, f.w + 4, 2), s.accent);
            fill(back, Rect::new(f.x - 2, f.bottom(), f.w + 4, 2), s.accent);
            fill(back, Rect::new(f.x - 2, f.y, 2, f.h), s.accent);
            fill(back, Rect::new(f.right(), f.y, 2, f.h), s.accent);
        }
        if let Some((x, y)) = v.cross {
            fill(back, Rect::new(0, y, full.w, 1), s.red);
            fill(back, Rect::new(x, 0, 1, full.h), s.red);
        }
        if !v.magnifier.is_empty() && v.magnifier.intersects(clip) {
            self.draw_magnifier(back, v.magnifier);
        }
        if !v.label.is_empty() && v.label.intersects(clip) {
            fill(back, v.label, s.panel);
            text(back, s.font, v.label.x + 6, v.label.y + 4, &v.text);
        }
        RestoreDC(back, saved);

        BitBlt(target, clip.x, clip.y, clip.w, clip.h, back, clip.x, clip.y, SRCCOPY);
    }

    unsafe fn draw_magnifier(&self, dc: HDC, rect: Rect) {
        let s = &*self.session;
        let side = rect.w - 2;
        let cells = side / ZOOM;
        let inner = Rect::new(rect.x + 1, rect.y + 1, side, side);
        let (mx, my) = self.state.mouse;
        fill(dc, rect, s.black);

        let source = Rect::new(mx - cells / 2, my - cells / 2, cells, cells);
        let visible = source.intersect(Rect::new(0, 0, self.screen.w, self.screen.h));
        if !visible.is_empty() {
            SetStretchBltMode(dc, COLORONCOLOR);
            StretchBlt(
                dc,
                inner.x + (visible.x - source.x) * ZOOM,
                inner.y + (visible.y - source.y) * ZOOM,
                visible.w * ZOOM,
                visible.h * ZOOM,
                self.screen.dc,
                visible.x,
                visible.y,
                visible.w,
                visible.h,
                SRCCOPY,
            );
        }
        for i in 1..cells {
            GdiAlphaBlend(dc, inner.x + i * ZOOM, inner.y, 1, side, s.grid_px.dc, 0, 0, 1, 1, GRID);
            GdiAlphaBlend(dc, inner.x, inner.y + i * ZOOM, side, 1, s.grid_px.dc, 0, 0, 1, 1, GRID);
        }
        let center = (inner.x + cells / 2 * ZOOM, inner.y + cells / 2 * ZOOM);
        frame(dc, Rect::new(center.0 - 1, center.1 - 1, ZOOM + 2, ZOOM + 2), s.black);
        frame(dc, Rect::new(center.0, center.1, ZOOM, ZOOM), s.white);

        let inside = mx >= 0 && my >= 0 && mx < self.screen.w && my < self.screen.h;
        let pixel = if inside { *self.screen.bits.add((my * self.screen.w + mx) as usize) & 0xFF_FFFF } else { 0 };
        let footer = Rect::new(rect.x, inner.bottom() + 1, rect.w, rect.bottom() - inner.bottom() - 1);
        fill(dc, footer, s.panel);
        let swatch = CreateSolidBrush(rgb((pixel >> 16) as u8, (pixel >> 8) as u8, pixel as u8));
        fill(dc, Rect::new(footer.x + 5, footer.y + 4, footer.h - 8, footer.h - 8), swatch);
        DeleteObject(swatch);
        let label = format!("{}, {}   #{:06X}", mx + self.origin.0, my + self.origin.1, pixel);
        text(dc, s.font, footer.x + footer.h, footer.y + 3, &label);
        frame(dc, rect, s.white);
    }
}

unsafe fn apply(overlay: *mut Overlay, hwnd: HWND, update: Update) {
    match update {
        Update::None => {}
        Update::Full => {
            InvalidateRect(hwnd, null(), 0);
        }
        Update::Dirty(list) => {
            let dc = GetDC(hwnd);
            for rect in list {
                (*overlay).compose(dc, rect);
            }
            ReleaseDC(hwnd, dc);
        }
    }
}

unsafe extern "system" fn wndproc(hwnd: HWND, message: u32, wparam: WPARAM, lparam: LPARAM) -> LRESULT {
    let overlay = CURRENT.with(|current| current.get());
    if overlay.is_null() {
        return DefWindowProcW(hwnd, message, wparam, lparam);
    }
    let x = (lparam & 0xFFFF) as i16 as i32;
    let y = ((lparam >> 16) & 0xFFFF) as i16 as i32;
    match message {
        WM_ERASEBKGND => 1,
        WM_PAINT => {
            let mut paint: PAINTSTRUCT = zeroed();
            let dc = BeginPaint(hwnd, &mut paint);
            let clip = Rect::from_ltrb(paint.rcPaint.left, paint.rcPaint.top, paint.rcPaint.right, paint.rcPaint.bottom);
            let started = Instant::now();
            (*overlay).compose(dc, clip);
            let compose_ms = ms(started);
            EndPaint(hwnd, &paint);
            if (*overlay).first_paint_ms.is_none() {
                GdiFlush();
                (*overlay).first_paint_ms = Some(ms((*overlay).t0));
                (*overlay).compose_ms = compose_ms;
                if (*overlay).auto_close {
                    PostMessageW(hwnd, WM_CLOSE, 0, 0);
                }
            }
            0
        }
        WM_MOUSEMOVE => {
            let update = (*overlay).state.mouse_move(x, y);
            apply(overlay, hwnd, update);
            0
        }
        WM_LBUTTONDOWN => {
            SetCapture(hwnd);
            (*overlay).state.mouse_down(x, y);
            0
        }
        WM_LBUTTONUP => {
            ReleaseCapture();
            if let Some(region) = (*overlay).state.mouse_up() {
                let origin = (*overlay).origin;
                (*overlay).result = Some(Rect::new(region.x + origin.0, region.y + origin.1, region.w, region.h));
                DestroyWindow(hwnd);
            }
            0
        }
        WM_RBUTTONDOWN => {
            DestroyWindow(hwnd);
            0
        }
        WM_KEYDOWN if wparam == VK_ESCAPE as usize => {
            DestroyWindow(hwnd);
            0
        }
        WM_DESTROY => {
            PostQuitMessage(0);
            0
        }
        _ => DefWindowProcW(hwnd, message, wparam, lparam),
    }
}

impl Session {
    pub fn new() -> Result<Self, Box<dyn Error>> {
        unsafe {
            // Pixel fisici su ogni monitor, come l'app C# (PerMonitorV2)
            SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
            let instance = GetModuleHandleW(null());
            let class = wide("SnapEightOverlaySpike");
            let definition = WNDCLASSW {
                style: 0,
                lpfnWndProc: Some(wndproc),
                cbClsExtra: 0,
                cbWndExtra: 0,
                hInstance: instance,
                hIcon: null_mut(),
                hCursor: LoadCursorW(null_mut(), IDC_CROSS),
                hbrBackground: null_mut(),
                lpszMenuName: null(),
                lpszClassName: class.as_ptr(),
            };
            if RegisterClassW(&definition) == 0 {
                return Err("RegisterClassW non riuscita".into());
            }

            let face = wide("Segoe UI");
            let font = CreateFontW(-13, 0, 0, 0, FW_NORMAL as _, 0, 0, 0, DEFAULT_CHARSET as _, 0, 0, CLEARTYPE_QUALITY as _, 0, face.as_ptr());
            let dc = CreateCompatibleDC(null_mut());
            let old = SelectObject(dc, font);
            let mut metrics: TEXTMETRICW = zeroed();
            GetTextMetricsW(dc, &mut metrics);
            SelectObject(dc, old);
            DeleteDC(dc);

            let grid_px = Dib::new(1, 1);
            *grid_px.bits = 0x0080_8080;
            Ok(Session {
                instance,
                class,
                font,
                font_height: metrics.tmHeight,
                char_width: metrics.tmAveCharWidth + 1,
                accent: CreateSolidBrush(rgb(0xFF, 0x8A, 0x65)),
                red: CreateSolidBrush(rgb(255, 64, 64)),
                black: CreateSolidBrush(0),
                white: CreateSolidBrush(rgb(255, 255, 255)),
                panel: CreateSolidBrush(rgb(0x2B, 0x2B, 0x2B)),
                black_px: Dib::new(1, 1),
                grid_px,
            })
        }
    }

    pub fn describe(&self) -> String {
        let virt = virtual_screen();
        format!("Windows (GDI): schermo virtuale {} x {} px", virt.w, virt.h)
    }

    /// Una comparsa dell'overlay. Con `auto_close` si chiude appena finito il primo disegno.
    pub fn run_once(&self, auto_close: bool) -> Result<(Run, Option<Rect>), Box<dyn Error>> {
        unsafe {
            let t0 = Instant::now();
            let virt = virtual_screen();
            let mut monitor_rects: Vec<RECT> = Vec::with_capacity(4);
            EnumDisplayMonitors(null_mut(), null(), Some(monitor_proc), &mut monitor_rects as *mut Vec<RECT> as LPARAM);
            let monitors = monitor_rects
                .iter()
                .map(|m| Rect::from_ltrb(m.left - virt.x, m.top - virt.y, m.right - virt.x, m.bottom - virt.y))
                .collect();
            let _title_window = GetForegroundWindow();

            // Tutti i monitor in una sola bitmap: è la stessa BitBlt di ScreenGrabber.CaptureVirtualScreen
            let screen = Dib::new(virt.w, virt.h);
            let desktop = GetDC(null_mut());
            let copied = BitBlt(screen.dc, 0, 0, virt.w, virt.h, desktop, virt.x, virt.y, SRCCOPY);
            ReleaseDC(null_mut(), desktop);
            if copied == 0 {
                return Err("BitBlt dello schermo non riuscita".into());
            }
            let _cursor = capture_cursor();
            let grab_ms = ms(t0);

            let started = Instant::now();
            let windows = snapshot(virt);
            let windows_ms = ms(started);
            let count = windows.len();

            let mut position = POINT { x: 0, y: 0 };
            GetCursorPos(&mut position);
            let mouse = (position.x - virt.x, position.y - virt.y);
            let state = State::new(virt.w, virt.h, monitors, windows, mouse, self.font_height, self.char_width);

            let overlay = Box::into_raw(Box::new(Overlay {
                session: self,
                origin: (virt.x, virt.y),
                screen,
                back: None,
                state,
                auto_close,
                t0,
                first_paint_ms: None,
                compose_ms: 0.0,
                result: None,
            }));
            CURRENT.with(|current| current.set(overlay));

            let title = wide("overlay-spike");
            let hwnd = CreateWindowExW(
                WS_EX_TOPMOST | WS_EX_TOOLWINDOW,
                self.class.as_ptr(),
                title.as_ptr(),
                WS_POPUP,
                virt.x,
                virt.y,
                virt.w,
                virt.h,
                null_mut(),
                null_mut(),
                self.instance,
                null(),
            );
            if hwnd.is_null() {
                CURRENT.with(|current| current.set(null_mut()));
                drop(Box::from_raw(overlay));
                return Err("CreateWindowExW non riuscita".into());
            }
            ShowWindow(hwnd, SW_SHOW);
            SetForegroundWindow(hwnd);
            UpdateWindow(hwnd);

            let mut message: MSG = zeroed();
            while GetMessageW(&mut message, null_mut(), 0, 0) > 0 {
                TranslateMessage(&message);
                DispatchMessageW(&message);
            }

            CURRENT.with(|current| current.set(null_mut()));
            let overlay = Box::from_raw(overlay);
            let run = Run {
                grab_ms,
                windows_ms,
                windows: count,
                compose_ms: overlay.compose_ms,
                total_ms: overlay.first_paint_ms.unwrap_or(f64::NAN),
            };
            Ok((run, overlay.result))
        }
    }
}

impl Drop for Session {
    fn drop(&mut self) {
        unsafe {
            for object in [self.font, self.accent, self.red, self.black, self.white, self.panel] {
                DeleteObject(object);
            }
        }
    }
}
