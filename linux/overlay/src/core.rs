//! Logica dell'overlay senza Wayland: geometria, stato del mouse e rettangoli da ridisegnare.
//! Ricalca `SelectionOverlay` della versione Windows. Tutto è in pixel fisici di un monitor.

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

    pub fn from_points(a: (i32, i32), b: (i32, i32)) -> Self {
        Self::from_ltrb(a.0.min(b.0), a.1.min(b.1), a.0.max(b.0), a.1.max(b.1))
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
    [
        Rect::from_ltrb(clip.x, clip.y, clip.right(), c.y),
        Rect::from_ltrb(clip.x, c.bottom(), clip.right(), clip.bottom()),
        Rect::from_ltrb(clip.x, c.y, c.x, c.bottom()),
        Rect::from_ltrb(c.right(), c.y, clip.right(), c.bottom()),
    ]
    .into_iter()
    .filter(|r| !r.is_empty())
    .collect()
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

fn place_beside(mouse: (i32, i32), size: (i32, i32), area: Rect, gap: i32) -> Rect {
    let mut x = mouse.0 + gap;
    if x + size.0 > area.right() {
        x = mouse.0 - gap - size.0;
    }
    let mut y = mouse.1 + gap;
    if y + size.1 > area.bottom() {
        y = mouse.1 - gap - size.1;
    }
    x = x.clamp(area.x, area.x.max(area.right() - size.0));
    y = y.clamp(area.y, area.y.max(area.bottom() - size.1));
    Rect::new(x, y, size.0, size.1)
}

/// Con Maiusc il trascinamento segue solo l'asse su cui ci si è spostati di più.
fn lock_axis(origin: (i32, i32), p: (i32, i32)) -> (i32, i32) {
    if (p.0 - origin.0).abs() >= (p.1 - origin.1).abs() {
        (p.0, origin.1)
    } else {
        (origin.0, p.1)
    }
}

/// Quello che è disegnato sopra lo schermo congelato.
#[derive(Clone, PartialEq, Default, Debug)]
pub struct Visual {
    pub frame: Option<Rect>,
    pub cross: Option<(i32, i32)>,
    pub magnifier: Rect,
    pub label: Rect,
    pub text: String,
}

#[derive(PartialEq, Debug)]
pub enum Update {
    None,
    Full,
    Dirty(Vec<Rect>),
}

/// Le scelte che valgono su tutti i monitor.
#[derive(Clone, Copy)]
pub struct Options {
    pub cursor: bool,
    pub magnifier: bool,
    pub ocr: bool,
    /// Sola regione (cattura a scorrimento): niente finestre e niente OCR.
    pub region_only: bool,
}

/// Lo stato dell'overlay su un monitor. La selezione resta dentro il monitor in cui è cominciata.
pub struct State {
    pub full: Rect,
    pub options: Options,
    pub mouse: Option<(i32, i32)>,
    pub shift: bool,
    /// Altezza del testo e larghezza media di un carattere, per dimensionare etichette e lente.
    font: (i32, i32),
    pressed: bool,
    dragging: bool,
    anchor: (i32, i32),
    shift_origin: Option<(i32, i32)>,
    selection: Rect,
    pub visual: Visual,
}

impl State {
    pub fn new(width: i32, height: i32, font: (i32, i32), options: Options) -> Self {
        let mut state = Self {
            full: Rect::new(0, 0, width, height),
            options,
            mouse: None,
            shift: false,
            font,
            pressed: false,
            dragging: false,
            anchor: (0, 0),
            shift_origin: None,
            selection: Rect::default(),
            visual: Visual::default(),
        };
        state.visual = state.compute_visual();
        state
    }

    fn compute_visual(&self) -> Visual {
        let Some(mouse) = self.mouse else { return Visual::default() };
        let (font_height, char_width) = self.font;
        let frame = self.dragging.then_some(self.selection);
        let cross = (!self.dragging).then_some(mouse);

        let mut magnifier = Rect::default();
        if self.options.magnifier {
            let cells = (self.full.w.min(self.full.h) / 5).clamp(120, 320) / ZOOM | 1;
            let side = cells * ZOOM + 2;
            magnifier = place_beside(mouse, (side, side + font_height + 8), self.full, 24);
        }

        let mut text = frame.map(|f| format!("{} × {}", f.w, f.h)).unwrap_or_default();
        if self.options.ocr {
            text = if text.is_empty() { "OCR".into() } else { text + "  ·  OCR" };
        }
        let mut label = Rect::default();
        if !text.is_empty() {
            let (w, h) = (text.chars().count() as i32 * char_width + 12, font_height + 8);
            let (x, mut y);
            if let Some(f) = frame {
                x = f.x;
                y = f.y - h - 6;
                if y < 0 {
                    y = f.y + 6;
                }
            } else {
                x = mouse.0 + 24;
                y = (mouse.1 - h - 12).max(0);
            }
            label = Rect::new(x.clamp(0, (self.full.w - w).max(0)), y, w, h);
        }
        Visual { frame, cross, magnifier, label, text }
    }

    /// Dopo un cambio di stato: dice quali rettangoli sono cambiati.
    fn refresh(&mut self) -> Update {
        let after = self.compute_visual();
        let before = std::mem::replace(&mut self.visual, after);
        let after = &self.visual;
        if before == *after {
            return Update::None;
        }
        if before.frame.is_some() != after.frame.is_some() {
            return Update::Full;
        }
        let mut dirty = Vec::with_capacity(24);
        if let (Some(b), Some(a)) = (before.frame, after.frame) {
            if a != b {
                dirty.extend(outside(b, Some(a)));
                dirty.extend(outside(a, Some(b)));
                dirty.extend(border(b, 3));
                dirty.extend(border(a, 3));
            }
        }
        if before.cross != after.cross {
            for (x, y) in [before.cross, after.cross].into_iter().flatten() {
                dirty.push(Rect::new(0, y, self.full.w, 1));
                dirty.push(Rect::new(x, 0, 1, self.full.h));
            }
        }
        dirty.push(before.magnifier);
        dirty.push(after.magnifier);
        if before.label != after.label || before.text != after.text {
            dirty.push(before.label);
            dirty.push(after.label);
        }
        let full = self.full;
        dirty.retain(|r| r.intersects(full));
        Update::Dirty(dirty)
    }

    pub fn mouse_move(&mut self, point: (i32, i32)) -> Update {
        let mut p = (point.0.clamp(0, self.full.w), point.1.clamp(0, self.full.h));
        if self.pressed
            && !self.dragging
            && ((p.0 - self.anchor.0).abs() > DRAG_THRESHOLD || (p.1 - self.anchor.1).abs() > DRAG_THRESHOLD)
        {
            self.dragging = true;
        }
        if self.dragging && self.shift {
            let origin = *self.shift_origin.get_or_insert(self.mouse.unwrap_or(p));
            p = lock_axis(origin, p);
        } else {
            self.shift_origin = None;
        }
        self.mouse = Some(p);
        if self.dragging {
            self.selection = Rect::from_points(self.anchor, p);
        }
        self.refresh()
    }

    /// Il puntatore è passato a un altro monitor.
    pub fn mouse_leave(&mut self) -> Update {
        if self.dragging {
            return Update::None;
        }
        self.mouse = None;
        self.refresh()
    }

    pub fn mouse_down(&mut self) {
        if let (Some(p), false) = (self.mouse, self.dragging) {
            self.pressed = true;
            self.anchor = p;
        }
    }

    /// La regione trascinata, se ce n'è una.
    pub fn mouse_up(&mut self) -> Option<Rect> {
        // Dopo un trascinamento annullato il rilascio non deve catturare nulla
        if !std::mem::take(&mut self.pressed) || !self.dragging {
            return None;
        }
        self.finished()
    }

    fn finished(&self) -> Option<Rect> {
        let r = self.selection.intersect(self.full);
        (!r.is_empty()).then_some(r)
    }

    pub fn dragging(&self) -> bool {
        self.dragging
    }

    pub fn cancel_drag(&mut self) -> Update {
        self.dragging = false;
        self.pressed = false;
        self.shift_origin = None;
        self.refresh()
    }

    /// Selezione da tastiera: Invio fissa il primo angolo, le frecce spostano, Invio conferma.
    pub fn enter(&mut self) -> (Update, Option<Rect>) {
        if self.dragging {
            return (Update::None, self.finished());
        }
        if let Some(p) = self.mouse {
            self.dragging = true;
            self.anchor = p;
            self.selection = Rect::from_points(p, p);
        }
        (self.refresh(), None)
    }

    pub fn set_options(&mut self, options: Options) {
        self.options = options;
        self.visual = self.compute_visual();
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    const OPTIONS: Options = Options { cursor: false, magnifier: true, ocr: false, region_only: false };

    fn state() -> State {
        State::new(1000, 800, (16, 8), OPTIONS)
    }

    #[test]
    fn trascinamento_in_ogni_direzione() {
        let mut s = state();
        s.mouse_move((500, 400));
        s.mouse_down();
        s.mouse_move((300, 350));
        assert_eq!(s.mouse_up(), Some(Rect::new(300, 350, 200, 50)));
    }

    #[test]
    fn un_clic_non_cattura() {
        let mut s = state();
        s.mouse_move((500, 400));
        s.mouse_down();
        s.mouse_move((502, 401));
        assert_eq!(s.mouse_up(), None);
    }

    #[test]
    fn annullare_il_trascinamento_non_cattura_al_rilascio() {
        let mut s = state();
        s.mouse_move((10, 10));
        s.mouse_down();
        s.mouse_move((100, 100));
        s.cancel_drag();
        assert_eq!(s.mouse_up(), None);
    }

    #[test]
    fn maiusc_blocca_un_asse() {
        let mut s = state();
        s.mouse_move((100, 100));
        s.mouse_down();
        s.mouse_move((200, 200));
        s.shift = true;
        s.mouse_move((300, 220));
        assert_eq!(s.mouse_up(), Some(Rect::new(100, 100, 200, 100)));
    }

    #[test]
    fn la_selezione_arriva_ai_bordi() {
        let mut s = state();
        s.mouse_move((0, 0));
        s.mouse_down();
        s.mouse_move((5000, 5000));
        assert_eq!(s.mouse_up(), Some(Rect::new(0, 0, 1000, 800)));
    }

    #[test]
    fn selezione_da_tastiera() {
        let mut s = state();
        s.mouse_move((10, 10));
        assert_eq!(s.enter().1, None);
        s.mouse_move((12, 11));
        assert_eq!(s.enter().1, Some(Rect::new(10, 10, 2, 1)));
    }

    /// Ridisegnare solo i rettangoli dichiarati deve dare lo stesso risultato di un ridisegno completo.
    #[test]
    fn i_rettangoli_sporchi_coprono_ogni_differenza() {
        let mut s = State::new(300, 200, (16, 8), OPTIONS);
        s.mouse_move((50, 50));
        s.mouse_down();
        s.mouse_move((100, 90));
        let inside = |v: &Visual, x, y| v.frame.is_some_and(|f| f.contains(x, y));
        for target in [(140, 60), (20, 30), (299, 199), (51, 120)] {
            let before = s.visual.clone();
            let Update::Dirty(dirty) = s.mouse_move(target) else { panic!("atteso Dirty") };
            for y in 0..200 {
                for x in 0..300 {
                    if inside(&before, x, y) != inside(&s.visual, x, y) {
                        assert!(dirty.iter().any(|r| r.contains(x, y)), "{x},{y} verso {target:?}");
                    }
                }
            }
        }
    }
}
