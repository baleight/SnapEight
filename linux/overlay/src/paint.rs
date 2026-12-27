//! Disegno in memoria (pixel 0xXXRRGGBB): schermo congelato, oscuramento, bordo, croce, lente ed etichette.

use ab_glyph::{point, Font, FontVec, Glyph, PxScale, ScaleFont};

use crate::core::{outside, Rect, State, ZOOM};

const RED: u32 = 0xFF4040;
const PANEL: u32 = 0x202020;
const WHITE: u32 = 0xFFFFFF;
/// Caratteri provati quando il programma non ne passa uno con `--font`.
const FONTS: [&str; 7] = [
    "/usr/share/fonts/noto/NotoSans-Regular.ttf",
    "/usr/share/fonts/TTF/DejaVuSans.ttf",
    "/usr/share/fonts/Adwaita/AdwaitaSans-Regular.ttf",
    "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf",
    "/usr/share/fonts/liberation/LiberationSans-Regular.ttf",
    "/usr/share/fonts/truetype/noto/NotoSans-Regular.ttf",
    "/usr/share/fonts/google-noto/NotoSans-Regular.ttf",
];

/// Un'immagine in memoria, righe contigue.
#[derive(Clone)]
pub struct Image {
    pub width: i32,
    pub height: i32,
    pub pixels: Vec<u32>,
}

impl Image {
    pub fn new(width: i32, height: i32) -> Self {
        Self { width, height, pixels: vec![0; width as usize * height as usize] }
    }

    pub fn rect(&self) -> Rect {
        Rect::new(0, 0, self.width, self.height)
    }

    fn row(&mut self, y: i32, x: i32, w: i32) -> &mut [u32] {
        let start = y as usize * self.width as usize + x as usize;
        &mut self.pixels[start..start + w as usize]
    }

    pub fn pixel(&self, x: i32, y: i32) -> u32 {
        if !self.rect().contains(x, y) {
            return 0;
        }
        self.pixels[y as usize * self.width as usize + x as usize] & 0xFF_FFFF
    }

    pub fn copy_from(&mut self, source: &Image, clip: Rect) {
        let r = clip.intersect(self.rect()).intersect(source.rect());
        for y in r.y..r.bottom() {
            let start = y as usize * source.width as usize + r.x as usize;
            self.row(y, r.x, r.w).copy_from_slice(&source.pixels[start..start + r.w as usize]);
        }
    }

    pub fn fill(&mut self, rect: Rect, clip: Rect, color: u32) {
        let r = rect.intersect(clip).intersect(self.rect());
        for y in r.y..r.bottom() {
            self.row(y, r.x, r.w).fill(color);
        }
    }

    fn frame(&mut self, r: Rect, clip: Rect, color: u32) {
        self.fill(Rect::new(r.x, r.y, r.w, 1), clip, color);
        self.fill(Rect::new(r.x, r.bottom() - 1, r.w, 1), clip, color);
        self.fill(Rect::new(r.x, r.y, 1, r.h), clip, color);
        self.fill(Rect::new(r.right() - 1, r.y, 1, r.h), clip, color);
    }

    /// Mescola `color` con opacità `alpha` su 256.
    fn blend(&mut self, rect: Rect, clip: Rect, color: u32, alpha: u32) {
        let r = rect.intersect(clip).intersect(self.rect());
        for y in r.y..r.bottom() {
            for pixel in self.row(y, r.x, r.w) {
                *pixel = mix(*pixel, color, alpha);
            }
        }
    }

    /// Il ritaglio come byte B, G, R, A opachi, righe contigue.
    pub fn crop_bytes(&self, region: Rect) -> Vec<u8> {
        let r = region.intersect(self.rect());
        let mut out = Vec::with_capacity(r.w as usize * r.h as usize * 4);
        for y in r.y..r.bottom() {
            let start = y as usize * self.width as usize + r.x as usize;
            for pixel in &self.pixels[start..start + r.w as usize] {
                out.extend_from_slice(&(pixel | 0xFF00_0000).to_le_bytes());
            }
        }
        out
    }
}

fn mix(base: u32, color: u32, alpha: u32) -> u32 {
    let keep = 256 - alpha;
    let red_blue = (((base & 0xFF00FF) * keep + (color & 0xFF00FF) * alpha) >> 8) & 0xFF00FF;
    let green = (((base & 0x00FF00) * keep + (color & 0x00FF00) * alpha) >> 8) & 0x00FF00;
    red_blue | green
}

/// Il carattere delle etichette. Senza un file valido i testi non compaiono, il resto funziona.
pub struct Label {
    font: Option<FontVec>,
}

impl Label {
    pub fn load(path: Option<&str>) -> Self {
        let font = path.into_iter().chain(FONTS).find_map(|p| FontVec::try_from_vec(std::fs::read(p).ok()?).ok());
        Self { font }
    }

    fn scale(font: &FontVec, pixels: i32) -> PxScale {
        font.pt_to_px_scale(pixels as f32 * 0.75).unwrap_or(PxScale::from(pixels as f32))
    }

    /// Altezza della riga e larghezza di una cifra a questa dimensione.
    pub fn metrics(&self, pixels: i32) -> (i32, i32) {
        let Some(font) = &self.font else { return (pixels + 4, pixels * 6 / 10) };
        let scaled = font.as_scaled(Self::scale(font, pixels));
        (scaled.height().ceil() as i32, scaled.h_advance(font.glyph_id('0')).ceil() as i32)
    }

    pub fn width(&self, pixels: i32, text: &str) -> i32 {
        let Some(font) = &self.font else { return pixels };
        let scaled = font.as_scaled(Self::scale(font, pixels));
        text.chars().map(|c| scaled.h_advance(font.glyph_id(c))).sum::<f32>().ceil() as i32
    }

    pub fn draw(&self, image: &mut Image, clip: Rect, x: i32, y: i32, pixels: i32, text: &str, color: u32) {
        let Some(font) = &self.font else { return };
        let scale = Self::scale(font, pixels);
        let scaled = font.as_scaled(scale);
        let mut pen = x as f32;
        let baseline = y as f32 + scaled.ascent();
        let clip = clip.intersect(image.rect());
        for c in text.chars() {
            let id = font.glyph_id(c);
            let glyph: Glyph = id.with_scale_and_position(scale, point(pen, baseline));
            pen += scaled.h_advance(id);
            let Some(outline) = font.outline_glyph(glyph) else { continue };
            let origin = outline.px_bounds().min;
            outline.draw(|gx, gy, coverage| {
                let (px, py) = (origin.x as i32 + gx as i32, origin.y as i32 + gy as i32);
                if clip.contains(px, py) {
                    let pixel = &mut image.row(py, px, 1)[0];
                    *pixel = mix(*pixel, color, (coverage.clamp(0.0, 1.0) * 256.0) as u32);
                }
            });
        }
    }
}

/// Compone un rettangolo: `screen` è lo schermo congelato, `back` l'immagine da mostrare.
pub fn compose(back: &mut Image, screen: &Image, state: &State, label: &Label, font_px: i32, accent: u32, clip: Rect) {
    let full = state.full;
    let clip = clip.intersect(full);
    if clip.is_empty() {
        return;
    }
    let v = &state.visual;
    back.copy_from(screen, clip);
    if let Some(f) = v.frame {
        for area in outside(clip, Some(f)) {
            // 110 su 255, come l'oscuramento della versione Windows
            back.blend(area, clip, 0, 110);
        }
        // Bordo di 2 px tutto all'esterno: i pixel selezionati restano visibili
        back.fill(Rect::new(f.x - 2, f.y - 2, f.w + 4, 2), clip, accent);
        back.fill(Rect::new(f.x - 2, f.bottom(), f.w + 4, 2), clip, accent);
        back.fill(Rect::new(f.x - 2, f.y, 2, f.h), clip, accent);
        back.fill(Rect::new(f.right(), f.y, 2, f.h), clip, accent);
    }
    if let Some((x, y)) = v.cross {
        back.blend(Rect::new(0, y, full.w, 1), clip, RED, 220);
        back.blend(Rect::new(x, 0, 1, full.h), clip, RED, 220);
    }
    if let (true, Some(mouse)) = (v.magnifier.intersects(clip), state.mouse) {
        magnifier(back, screen, v.magnifier, mouse, label, font_px, clip);
    }
    if v.label.intersects(clip) {
        back.fill(v.label, clip, PANEL);
        label.draw(back, clip.intersect(v.label), v.label.x + 6, v.label.y + 4, font_px, &v.text, WHITE);
    }
}

fn magnifier(back: &mut Image, screen: &Image, rect: Rect, mouse: (i32, i32), label: &Label, font_px: i32, clip: Rect) {
    let side = rect.w - 2;
    let cells = side / ZOOM;
    let inner = Rect::new(rect.x + 1, rect.y + 1, side, side);
    back.fill(rect, clip, 0);
    for cy in 0..cells {
        for cx in 0..cells {
            let cell = Rect::new(inner.x + cx * ZOOM, inner.y + cy * ZOOM, ZOOM, ZOOM);
            if cell.intersects(clip) {
                back.fill(cell, clip, screen.pixel(mouse.0 - cells / 2 + cx, mouse.1 - cells / 2 + cy));
            }
        }
    }
    for i in 1..cells {
        back.blend(Rect::new(inner.x + i * ZOOM, inner.y, 1, side), clip, 0x808080, 50);
        back.blend(Rect::new(inner.x, inner.y + i * ZOOM, side, 1), clip, 0x808080, 50);
    }
    let center = (inner.x + cells / 2 * ZOOM, inner.y + cells / 2 * ZOOM);
    back.frame(Rect::new(center.0 - 1, center.1 - 1, ZOOM + 2, ZOOM + 2), clip, 0);
    back.frame(Rect::new(center.0, center.1, ZOOM, ZOOM), clip, WHITE);

    let footer = Rect::from_ltrb(rect.x, inner.bottom() + 1, rect.right(), rect.bottom());
    let color = screen.pixel(mouse.0, mouse.1);
    back.fill(footer, clip, PANEL);
    back.fill(Rect::new(footer.x + 5, footer.y + 4, footer.h - 8, footer.h - 8), clip, color);
    let text = format!("{}, {}   #{:06X}", mouse.0, mouse.1, color);
    label.draw(back, clip.intersect(footer), footer.x + footer.h, footer.y + 3, font_px, &text, WHITE);
    back.frame(rect, clip, WHITE);
}
