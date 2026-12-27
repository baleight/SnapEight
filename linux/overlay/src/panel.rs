//! Il riquadro con un testo (altezza raggiunta, conto alla rovescia) e la cattura a scorrimento comandata dal programma.

use super::*;
use std::io::Write;

/// Etichetta degli eventi del riquadro: non è l'indice di un monitor.
pub(super) const TAG: usize = usize::MAX;
const GAP: i32 = 8;
const BACK: u32 = 0xFF20_2020;
/// Uno scatto di rotellina, nell'unità di Wayland.
const NOTCH: f64 = 15.0;

struct Panel {
    surface: WlSurface,
    layer: ZwlrLayerSurfaceV1,
    viewport: WpViewport,
    /// Pixel fisici; None se non c'è posto fuori dall'area: allora il riquadro c'è (per Esc) ma non si vede.
    size: Option<(i32, i32)>,
    font_px: i32,
    buffers: Vec<Shared>,
}

/// Dove mettere il riquadro (`w`×`h`) senza coprire `region`, che verrà fotografata: sotto, sopra, a destra o a sinistra.
pub fn place(w: i32, h: i32, region: Rect, screen: Rect) -> Option<(i32, i32)> {
    let x = (region.right() - w).clamp(0, (screen.w - w).max(0));
    let y = (region.bottom() - h).clamp(0, (screen.h - h).max(0));
    [(x, region.bottom() + GAP), (x, region.y - GAP - h), (region.right() + GAP, y), (region.x - GAP - w, y)]
        .into_iter()
        .find(|&(x, y)| screen.intersect(Rect::new(x, y, w, h)) == Rect::new(x, y, w, h))
}

/// I comandi arrivano uno per riga dallo standard input.
#[derive(Default)]
struct Input {
    text: Vec<u8>,
    closed: bool,
}

impl Input {
    fn read(&mut self) {
        let mut chunk = [0u8; 4096];
        let n = unsafe { libc::read(0, chunk.as_mut_ptr() as *mut libc::c_void, chunk.len()) };
        if n <= 0 {
            self.closed = true;
        } else {
            self.text.extend_from_slice(&chunk[..n as usize]);
        }
    }

    fn line(&mut self) -> Option<String> {
        let end = self.text.iter().position(|&b| b == b'\n')?;
        let line: Vec<u8> = self.text.drain(..=end).collect();
        Some(String::from_utf8_lossy(&line).trim().to_string())
    }
}

impl Session {
    fn find_output(&self, name: Option<&str>) -> usize {
        self.app.outputs.iter().position(|o| Some(o.name.as_str()) == name).unwrap_or(0)
    }

    /// `region` in pixel fisici; `widest` è il testo più lungo che comparirà.
    fn open_panel(&mut self, output: usize, screen: Rect, region: Option<Rect>, widest: &str, keyboard: bool) -> Res<Panel> {
        let qh = self.queue.handle();
        let compositor: WlCompositor = self.globals.bind(&qh, 4..=6, ())?;
        let shell: ZwlrLayerShellV1 = self.globals.bind(&qh, 1..=4, ()).map_err(|_| "il compositor non ha wlr-layer-shell")?;
        let viewporter: WpViewporter = self.globals.bind(&qh, 1..=1, ())?;
        // Dal seat arrivano tastiera e puntatore, per Esc e per il clic sul riquadro
        let _seat: wl_seat::WlSeat = self.globals.bind(&qh, 1..=7, ())?;
        let label = self.app.label.get_or_insert_with(|| Label::load(None));

        let logical = self.app.outputs[output].logical;
        let scale = screen.w as f64 / logical.w.max(1) as f64;
        let font_px = ((14.0 * scale).round() as i32).clamp(14, 44);
        let pad = (12.0 * scale).round() as i32;
        let (w, h) = (label.width(font_px, widest) + pad * 2, label.metrics(font_px).0 + pad);
        let at = match region {
            Some(region) => place(w, h, region, screen),
            None => Some(((screen.w - w) / 2, screen.h / 8)),
        };
        let to_logical = |v: i32| (v as f64 / scale).round() as i32;

        let surface = compositor.create_surface(&qh, ());
        let proxy = &self.app.outputs[output].proxy;
        let layer = shell.get_layer_surface(&surface, Some(proxy), Layer::Overlay, "snapeight-panel".into(), &qh, TAG);
        layer.set_anchor(Anchor::Top | Anchor::Left);
        layer.set_exclusive_zone(-1);
        layer.set_keyboard_interactivity(if keyboard { KeyboardInteractivity::Exclusive } else { KeyboardInteractivity::None });
        let viewport = viewporter.get_viewport(&surface, &qh, ());
        let (lw, lh) = if at.is_some() { (to_logical(w), to_logical(h)) } else { (1, 1) };
        if let Some((x, y)) = at {
            layer.set_margin(to_logical(y), 0, 0, to_logical(x));
        }
        layer.set_size(lw as u32, lh as u32);
        viewport.set_destination(lw, lh);
        surface.commit();
        while !self.app.panel_ready {
            if self.app.outcome.is_some() {
                return Err("riquadro rifiutato dal compositor".into());
            }
            self.queue.blocking_dispatch(&mut self.app)?;
        }
        Ok(Panel { surface, layer, viewport, size: at.map(|_| (w, h)), font_px, buffers: Vec::new() })
    }

    fn show_text(&mut self, panel: &mut Panel, text: &str) -> Res<()> {
        let qh = self.queue.handle();
        let label = self.app.label.as_ref().unwrap();
        let (w, h) = panel.size.unwrap_or((1, 1));
        let mut image = Image::new(w, h);
        if panel.size.is_some() {
            image.pixels.fill(BACK);
            let x = (w - label.width(panel.font_px, text)) / 2;
            let y = (h - label.metrics(panel.font_px).0) / 2;
            label.draw(&mut image, Rect::new(0, 0, w, h), x, y, panel.font_px, text, 0xFF_FFFF);
            image.pixels.iter_mut().for_each(|p| *p |= 0xFF00_0000);
        }
        let mut shared = Shared::new(&self.shm, &qh, w, h, w * 4, wl_shm::Format::Argb8888, TAG)?;
        for (target, pixel) in shared.data().chunks_exact_mut(4).zip(&image.pixels) {
            target.copy_from_slice(&pixel.to_le_bytes());
        }
        panel.surface.attach(Some(&shared.buffer), 0, 0);
        panel.surface.damage_buffer(0, 0, w, h);
        panel.surface.commit();
        self.conn.flush()?;
        panel.buffers.push(shared);
        // Gli ultimi due possono essere ancora letti dal compositor
        if panel.buffers.len() > 2 {
            panel.buffers.remove(0);
        }
        Ok(())
    }

    fn close_panel(&mut self, panel: Panel) -> Res<()> {
        panel.viewport.destroy();
        panel.layer.destroy();
        panel.surface.destroy();
        self.queue.roundtrip(&mut self.app)?;
        Ok(())
    }

    fn stopped(&self) -> bool {
        matches!(self.app.outcome, Some(Outcome::Cancelled))
    }

    /// Dov'è il puntatore: monitor e posizione logica al suo interno. Wayland lo dice solo a chi sta sotto il mouse, quindi per
    /// un attimo si copre ogni monitor con una superficie trasparente.
    pub fn pointer(&mut self) -> Res<Option<(usize, i32, i32)>> {
        let qh = self.queue.handle();
        let compositor: WlCompositor = self.globals.bind(&qh, 4..=6, ())?;
        let shell: ZwlrLayerShellV1 = self.globals.bind(&qh, 1..=4, ()).map_err(|_| "il compositor non ha wlr-layer-shell")?;
        let viewporter: WpViewporter = self.globals.bind(&qh, 1..=1, ())?;
        let _seat: wl_seat::WlSeat = self.globals.bind(&qh, 1..=7, ())?;
        let mut covers = Vec::new();
        for output in &self.app.outputs {
            let surface = compositor.create_surface(&qh, ());
            let layer = shell.get_layer_surface(&surface, Some(&output.proxy), Layer::Overlay, "snapeight-pointer".into(), &qh, TAG);
            layer.set_anchor(Anchor::all());
            layer.set_exclusive_zone(-1);
            let viewport = viewporter.get_viewport(&surface, &qh, ());
            viewport.set_destination(output.logical.w.max(1), output.logical.h.max(1));
            surface.commit();
            // La memoria nasce azzerata: un pixel trasparente
            let buffer = Shared::new(&self.shm, &qh, 1, 1, 4, wl_shm::Format::Argb8888, TAG)?;
            covers.push((surface, layer, viewport, buffer));
        }
        self.queue.roundtrip(&mut self.app)?;
        for (surface, _, _, buffer) in &covers {
            surface.attach(Some(&buffer.buffer), 0, 0);
            surface.damage_buffer(0, 0, 1, 1);
            surface.commit();
        }
        let start = Instant::now();
        while self.app.entered.is_none() && start.elapsed() < Duration::from_millis(300) {
            self.wait(Some(Duration::from_millis(20)))?;
        }
        let found = self.app.entered.take().and_then(|s| covers.iter().position(|c| c.0 == s));
        for (surface, layer, viewport, _) in &covers {
            viewport.destroy();
            layer.destroy();
            surface.destroy();
        }
        self.queue.roundtrip(&mut self.app)?;
        let (x, y) = self.app.pointer_at;
        Ok(found.map(|output| (output, x as i32, y as i32)))
    }

    /// Conto alla rovescia prima della cattura. La tastiera resta alle finestre: il ritardo serve per aprire menu e simili.
    /// Vero se l'utente ha annullato con un clic sul riquadro.
    pub fn countdown(&mut self, output: Option<&str>, time: Duration, text: &str) -> Res<bool> {
        let output = self.find_output(output);
        let screen = self.grab(&[(output, false)], None)?[0].rect();
        let end = Instant::now() + time;
        let label = |seconds: u64| text.replace("{}", &seconds.to_string());
        let mut panel = self.open_panel(output, screen, None, &label(88), false)?;
        let mut shown = 0;
        while !self.stopped() {
            let left = end.saturating_duration_since(Instant::now());
            if left.is_zero() {
                break;
            }
            let seconds = left.as_millis().div_ceil(1000) as u64;
            if seconds != shown {
                self.show_text(&mut panel, &label(seconds))?;
                shown = seconds;
            }
            self.wait(Some(left.min(Duration::from_millis(100))))?;
        }
        self.close_panel(panel)?;
        // Un fotogramma di tempo perché il riquadro sparisca davvero dallo schermo
        std::thread::sleep(Duration::from_millis(50));
        Ok(self.stopped())
    }

    /// Cattura a scorrimento: esegue i comandi del programma finché lo standard input non si chiude.
    /// `grab` fotografa l'area in `out`, `wheel N` gira la rotellina, `height N` aggiorna il riquadro. A ogni comando
    /// segue una riga di JSON; `stop` è vero dopo Esc o un clic sul riquadro.
    pub fn scroll(&mut self, output: Option<&str>, region: Rect, out: &str, text: &str) -> Res<()> {
        let output = self.find_output(output);
        let screen = self.grab(&[(output, false)], None)?[0].rect();
        let region = region.intersect(screen);
        if region.is_empty() {
            return Err("area fuori dal monitor".into());
        }
        let qh = self.queue.handle();
        let seat: wl_seat::WlSeat = self.globals.bind(&qh, 1..=7, ())?;
        let manager: ZwlrVirtualPointerManagerV1 =
            self.globals.bind(&qh, 2..=2, ()).map_err(|_| "il compositor non permette di girare la rotellina (wlr-virtual-pointer)")?;
        let pointer = manager.create_virtual_pointer_with_output(Some(&seat), Some(&self.app.outputs[output].proxy), &qh, ());
        let label = |height: &str| text.replace("{}", height);
        let mut panel = self.open_panel(output, screen, Some(region), &label("88888"), true)?;
        self.show_text(&mut panel, &label(&region.h.to_string()))?;
        // Vicino al bordo sinistro, dove di solito non c'è nulla che si accenda al passaggio del mouse
        let target = ((region.x + 8.min(region.w / 2)) as u32, (region.y + region.h / 2) as u32);
        let started = Instant::now();
        let time = || started.elapsed().as_millis() as u32;
        let aim = || {
            pointer.motion_absolute(time(), target.0, target.1, screen.w as u32, screen.h as u32);
            pointer.frame();
        };
        aim();
        self.conn.flush()?;

        let mut input = Input::default();
        loop {
            while let Some(line) = input.line() {
                let (command, value) = line.split_once(' ').unwrap_or((line.as_str(), ""));
                match command {
                    "grab" => {
                        let image = self.grab(&[(output, false)], None)?.remove(0);
                        crate::save(out, &image.crop_bytes(region))?;
                    }
                    "wheel" => {
                        // Il mouse può essersi spostato: la rotellina deve girare sempre sopra l'area
                        aim();
                        for _ in 0..value.parse::<u32>()?.min(200) {
                            pointer.axis_source(wl_pointer::AxisSource::Wheel);
                            pointer.axis_discrete(time(), wl_pointer::Axis::VerticalScroll, NOTCH, 1);
                            pointer.frame();
                        }
                        self.conn.flush()?;
                    }
                    "height" => self.show_text(&mut panel, &label(value))?,
                    other => return Err(format!("comando sconosciuto: {other}").into()),
                }
                self.queue.dispatch_pending(&mut self.app)?;
                println!("{{\"stop\":{},\"w\":{},\"h\":{}}}", self.stopped(), region.w, region.h);
                std::io::stdout().flush()?;
            }
            if input.closed {
                break;
            }
            self.wait_input(&mut input)?;
        }
        pointer.destroy();
        self.close_panel(panel)
    }

    /// Aspetta un comando o un evento del compositor.
    fn wait_input(&mut self, input: &mut Input) -> Res<()> {
        self.queue.dispatch_pending(&mut self.app)?;
        self.conn.flush()?;
        let Some(guard) = self.queue.prepare_read() else { return Ok(()) };
        let mut polls = [
            libc::pollfd { fd: guard.connection_fd().as_raw_fd(), events: libc::POLLIN, revents: 0 },
            libc::pollfd { fd: 0, events: libc::POLLIN, revents: 0 },
        ];
        unsafe { libc::poll(polls.as_mut_ptr(), 2, -1) };
        if polls[0].revents != 0 {
            guard.read()?;
        } else {
            drop(guard);
        }
        if polls[1].revents != 0 {
            input.read();
        }
        self.queue.dispatch_pending(&mut self.app)?;
        Ok(())
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    const SCREEN: Rect = Rect::new(0, 0, 1000, 800);

    #[test]
    fn panel_never_covers_the_region() {
        for region in [
            Rect::new(100, 100, 400, 300),
            Rect::new(100, 100, 400, 700),
            Rect::new(100, 0, 400, 800),
            Rect::new(600, 0, 400, 800),
        ] {
            let (x, y) = place(200, 40, region, SCREEN).unwrap();
            let panel = Rect::new(x, y, 200, 40);
            assert!(!panel.intersects(region));
            assert_eq!(panel.intersect(SCREEN), panel);
        }
    }

    #[test]
    fn full_screen_region_hides_the_panel() {
        assert_eq!(place(200, 40, SCREEN, SCREEN), None);
    }

    #[test]
    fn commands_arrive_in_pieces() {
        let mut input = Input { text: b"grab\nwhe".to_vec(), closed: false };
        assert_eq!(input.line().as_deref(), Some("grab"));
        assert_eq!(input.line(), None);
        input.text.extend_from_slice(b"el 3\n");
        assert_eq!(input.line().as_deref(), Some("wheel 3"));
    }
}
