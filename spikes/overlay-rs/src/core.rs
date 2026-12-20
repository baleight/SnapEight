//! Logica dell'overlay uguale su ogni piattaforma: geometria, stato del mouse e rettangoli da ridisegnare.
//! Ricalca `SelectionOverlay.ComputeVisual` e `UpdateVisual` della versione C#.

pub const ZOOM: i32 = 8;
const DRAG_THRESHOLD: i32 = 3;

#[derive(Clone, Copy, PartialEq, Eq, Debug, Default)]
pub struct Rect {
    pub x: i32,
    pub y: i32,
    pub w: i32,
    pub h: i32,
}

impl Rect {
    pub const fn new(x: i32, y: i32, w: i32, h: i32) -> Self {
        Self { x, y, w, h }
    }

    pub fn from_ltrb(left: i32, top: i32, right: i32, bottom: i32) -> Self {
        Self { x: left, y: top, w: (right - left).max(0), h: (bottom - top).max(0) }
    }

    pub fn right(&self) -> i32 {
        self.x + self.w
    }

    pub fn bottom(&self) -> i32 {
        self.y + self.h
    }

    pub fn is_empty(&self) -> bool {
        self.w <= 0 || self.h <= 0
    }

    pub fn contains(&self, x: i32, y: i32) -> bool {
        x >= self.x && y >= self.y && x < self.right() && y < self.bottom()
    }

    pub fn intersect(&self, other: Rect) -> Rect {
        Rect::from_ltrb(
            self.x.max(other.x),
            self.y.max(other.y),
            self.right().min(other.right()),
            self.bottom().min(other.bottom()),
        )
    }

    pub fn intersects(&self, other: Rect) -> bool {
        !self.intersect(other).is_empty()
    }
}

/// Le parti di `clip` fuori dal rettangolo chiaro: sopra, sotto, a sinistra e a destra.
pub fn outside(clip: Rect, clear: Option<Rect>) -> Vec<Rect> {
    let c = match clear {
        Some(c) if c.intersects(clip) => c.intersect(clip),
        _ => return vec![clip],
    };
    let mut out = Vec::with_capacity(4);
    if c.y > clip.y {
        out.push(Rect::from_ltrb(clip.x, clip.y, clip.right(), c.y));
    }
    if c.bottom() < clip.bottom() {
        out.push(Rect::from_ltrb(clip.x, c.bottom(), clip.right(), clip.bottom()));
    }
    if c.x > clip.x {
        out.push(Rect::from_ltrb(clip.x, c.y, c.x, c.bottom()));
    }
    if c.right() < clip.right() {
        out.push(Rect::from_ltrb(c.right(), c.y, clip.right(), c.bottom()));
    }
    out
}

/// Quattro fasce larghe `2 * t` a cavallo dei lati: coprono il bordo disegnato all'esterno della selezione.
fn border(r: Rect, t: i32) -> [Rect; 4] {
    [
        Rect::new(r.x - t, r.y - t, r.w + 2 * t, 2 * t),
        Rect::new(r.x - t, r.bottom() - t, r.w + 2 * t, 2 * t),
        Rect::new(r.x - t, r.y - t, 2 * t, r.h + 2 * t),
        Rect::new(r.right() - t, r.y - t, 2 * t, r.h + 2 * t),
    ]
}

fn place_beside(mouse: (i32, i32), size: (i32, i32), monitor: Rect, gap: i32) -> Rect {
    let mut x = mouse.0 + gap;
    if x + size.0 > monitor.right() {
        x = mouse.0 - gap - size.0;
    }
    let mut y = mouse.1 + gap;
    if y + size.1 > monitor.bottom() {
        y = mouse.1 - gap - size.1;
    }
    x = x.clamp(monitor.x, monitor.x.max(monitor.right() - size.0));
    y = y.clamp(monitor.y, monitor.y.max(monitor.bottom() - size.1));
    Rect::new(x, y, size.0, size.1)
}

pub struct WindowInfo {
    pub bounds: Rect,
    #[allow(dead_code)] // letto come nella versione C#, serve al nome del file
    pub title: String,
}

/// Quello che è disegnato sopra lo schermo congelato, in coordinate della finestra.
#[derive(Clone, PartialEq, Default)]
pub struct Visual {
    pub frame: Option<Rect>,
    pub dim: bool,
    pub cross: Option<(i32, i32)>,
    pub magnifier: Rect,
    pub label: Rect,
    pub text: String,
}

pub enum Update {
    None,
    Full,
    Dirty(Vec<Rect>),
}

pub struct State {
    pub width: i32,
    pub height: i32,
    monitors: Vec<Rect>,
    windows: Vec<WindowInfo>,
    font_height: i32,
    char_width: i32,
    pub mouse: (i32, i32),
    pressed: bool,
    dragging: bool,
    down: (i32, i32),
    selection: Rect,
    pub visual: Visual,
}

impl State {
    /// Monitor e finestre in coordinate della finestra dell'overlay; la prima finestra è quella più in alto.
    pub fn new(
        width: i32,
        height: i32,
        monitors: Vec<Rect>,
        windows: Vec<WindowInfo>,
        mouse: (i32, i32),
        font_height: i32,
        char_width: i32,
    ) -> Self {
        let mut state = Self {
            width,
            height,
            monitors,
            windows,
            font_height,
            char_width,
            mouse,
            pressed: false,
            dragging: false,
            down: (0, 0),
            selection: Rect::default(),
            visual: Visual::default(),
        };
        state.visual = state.compute_visual();
        state
    }

    fn hover(&self) -> Option<Rect> {
        self.windows.iter().find(|w| w.bounds.contains(self.mouse.0, self.mouse.1)).map(|w| w.bounds)
    }

    fn monitor(&self) -> Rect {
        self.monitors
            .iter()
            .copied()
            .find(|m| m.contains(self.mouse.0, self.mouse.1))
            .unwrap_or(Rect::new(0, 0, self.width, self.height))
    }

    fn compute_visual(&self) -> Visual {
        let frame = if self.dragging { Some(self.selection) } else { self.hover() };
        let dim = self.dragging;
        let cross = if self.dragging { None } else { Some(self.mouse) };
        let monitor = self.monitor();

        let cells = (monitor.w.min(monitor.h) / 5).clamp(120, 320) / ZOOM | 1;
        let size = (cells * ZOOM + 2, cells * ZOOM + 2 + self.font_height + 8);
        let magnifier = place_beside(self.mouse, size, monitor, 24);

        let mut text = String::new();
        let mut label = Rect::default();
        if let (Some(f), true) = (frame, self.dragging) {
            text = format!("{} x {}", f.w, f.h);
            let size = (text.len() as i32 * self.char_width + 12, self.font_height + 8);
            let mut y = f.y - size.1 - 6;
            if y < monitor.y {
                y = f.y + 6;
            }
            let x = f.x.clamp(monitor.x, monitor.x.max(monitor.right() - size.0));
            label = Rect::new(x, y, size.0, size.1);
        }

        Visual { frame, dim, cross, magnifier, label, text }
    }

    /// Dopo un cambio di stato: dice quali rettangoli sono cambiati.
    fn refresh(&mut self) -> Update {
        let after = self.compute_visual();
        let before = std::mem::replace(&mut self.visual, after);
        let after = &self.visual;
        if before == *after {
            return Update::None;
        }
        if before.dim != after.dim || (after.dim && before.frame.is_some() != after.frame.is_some()) {
            return Update::Full;
        }

        let mut dirty = Vec::with_capacity(24);
        if before.frame != after.frame {
            if let (true, Some(b), Some(a)) = (after.dim, before.frame, after.frame) {
                dirty.extend(outside(b, Some(a)));
                dirty.extend(outside(a, Some(b)));
            }
            if let Some(b) = before.frame {
                dirty.extend(border(b, 3));
            }
            if let Some(a) = after.frame {
                dirty.extend(border(a, 3));
            }
        }
        if before.cross != after.cross {
            for (x, y) in [before.cross, after.cross].into_iter().flatten() {
                dirty.push(Rect::new(0, y, self.width, 1));
                dirty.push(Rect::new(x, 0, 1, self.height));
            }
        }
        dirty.push(before.magnifier);
        dirty.push(after.magnifier);
        if before.label != after.label || before.text != after.text {
            dirty.push(before.label);
            dirty.push(after.label);
        }
        dirty.retain(|r| !r.is_empty());
        Update::Dirty(dirty)
    }

    pub fn mouse_move(&mut self, x: i32, y: i32) -> Update {
        self.mouse = (x, y);
        if self.pressed
            && !self.dragging
            && ((x - self.down.0).abs() > DRAG_THRESHOLD || (y - self.down.1).abs() > DRAG_THRESHOLD)
        {
            self.dragging = true;
        }
        if self.dragging {
            self.selection = Rect::from_ltrb(x.min(self.down.0), y.min(self.down.1), x.max(self.down.0), y.max(self.down.1));
        }
        self.refresh()
    }

    pub fn mouse_down(&mut self, x: i32, y: i32) {
        self.pressed = true;
        self.down = (x, y);
    }

    /// La regione scelta: quella trascinata, oppure la finestra sotto il mouse con un clic.
    pub fn mouse_up(&mut self) -> Option<Rect> {
        self.pressed = false;
        if self.dragging {
            return (!self.selection.is_empty()).then_some(self.selection);
        }
        self.hover()
    }
}
