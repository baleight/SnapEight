//! Helper Wayland di SnapEight. Il programma principale lo avvia e legge una riga di JSON dallo standard output;
//! i pixel (B, G, R, A, righe contigue) finiscono nel file indicato con `--out`.
//!
//! `snapeight-overlay select --out FILE [--cursor] [--no-magnifier] [--ocr] [--region-only] [--accent RRGGBB] [--font FILE]`
//! `snapeight-overlay grab --out PREFISSO [--cursor] [--output NOME]`   un file per monitor: PREFISSO.0, PREFISSO.1…
//! `snapeight-overlay scroll --out FILE --output NOME --region X,Y,W,H --text TESTO`   comandi dallo standard input, vedi `panel.rs`
//! `snapeight-overlay countdown --ms N [--output NOME] --text TESTO`   `{}` nel testo diventa il numero
//! `snapeight-overlay pointer`   monitor e posizione logica del puntatore
//! `snapeight-overlay bench [N]`   misura il tempo fino al primo fotogramma

mod core;
mod paint;
mod wl;

use std::io::Write;
use std::os::unix::fs::OpenOptionsExt;
use std::time::{Duration, Instant};

use crate::core::{Options, Rect};
use crate::wl::{ms, Outcome, Res, SelectOptions, Session};

fn quote(text: &str) -> String {
    let mut out = String::from("\"");
    for c in text.chars() {
        match c {
            '"' | '\\' => out.extend(['\\', c]),
            c if (c as u32) < 32 => out.push_str(&format!("\\u{:04x}", c as u32)),
            c => out.push(c),
        }
    }
    out + "\""
}

fn json_rect(r: Rect) -> String {
    format!("{{\"x\":{},\"y\":{},\"w\":{},\"h\":{}}}", r.x, r.y, r.w, r.h)
}

/// Solo per l'utente: sono schermate.
fn save(path: &str, bytes: &[u8]) -> Res<()> {
    let mut file = std::fs::OpenOptions::new().write(true).create(true).truncate(true).mode(0o600).open(path)?;
    file.write_all(bytes)?;
    Ok(())
}

fn run() -> Res<()> {
    let start = Instant::now();
    let mut args = std::env::args().skip(1);
    let command = args.next().unwrap_or_default();
    let mut options = Options { cursor: false, magnifier: true, ocr: false, region_only: false };
    let (mut out, mut font, mut output, mut accent, mut runs, mut hold) = (None, None, None, 0x4CC2FF, 10, None);
    let (mut region, mut text, mut time) = (None, String::from("{}"), 0);
    while let Some(arg) = args.next() {
        let mut value = || args.next().ok_or(format!("manca il valore di {arg}"));
        match arg.as_str() {
            "--out" => out = Some(value()?),
            "--font" => font = Some(value()?),
            "--output" => output = Some(value()?),
            "--accent" => accent = u32::from_str_radix(value()?.trim_start_matches('#'), 16)?,
            "--hold" => hold = Some(Duration::from_millis(value()?.parse()?)),
            "--region" => {
                let parts = value()?.split(',').map(str::parse).collect::<Result<Vec<i32>, _>>()?;
                let [x, y, w, h] = parts[..] else { return Err("--region X,Y,W,H".into()) };
                region = Some(Rect::new(x, y, w, h));
            }
            "--text" => text = value()?,
            "--ms" => time = value()?.parse()?,
            "--cursor" => options.cursor = true,
            "--no-magnifier" => options.magnifier = false,
            "--ocr" => options.ocr = true,
            "--region-only" => options.region_only = true,
            other if command == "bench" => runs = other.parse()?,
            other => return Err(format!("argomento sconosciuto: {other}").into()),
        }
    }

    match command.as_str() {
        "select" => {
            let out = out.ok_or("serve --out")?;
            let mut session = Session::new()?;
            let (outcome, timing) = session.select(SelectOptions { options, font, accent, auto_close: hold })?;
            let times = format!("\"grabMs\":{:.1},\"shownMs\":{:.1}", timing.grab_ms, timing.shown_ms);
            match outcome {
                Outcome::Cancelled => println!("{{\"result\":\"cancel\",{times}}}"),
                Outcome::Window => println!("{{\"result\":\"window\",{times}}}"),
                Outcome::Region(s) => {
                    save(&out, &s.bytes)?;
                    println!(
                        "{{\"result\":\"region\",\"output\":{},\"scale\":{},\"region\":{},\"logical\":{},\"cursor\":{},\"ocr\":{},{times}}}",
                        quote(&s.output), s.scale, json_rect(s.region), json_rect(s.logical), s.options.cursor, s.options.ocr
                    );
                }
            }
        }
        "grab" => {
            let out = out.ok_or("serve --out")?;
            let mut session = Session::new()?;
            let wanted: Vec<_> = (0..session.outputs().len())
                .filter(|&i| output.as_ref().is_none_or(|name| *name == session.outputs()[i].name))
                .map(|i| (i, options.cursor))
                .collect();
            if wanted.is_empty() {
                return Err("monitor non trovato".into());
            }
            let images = session.grab(&wanted, None)?;
            let mut items = Vec::new();
            for (n, image) in images.iter().enumerate() {
                let path = format!("{out}.{n}");
                save(&path, &image.crop_bytes(image.rect()))?;
                let o = &session.outputs()[wanted[n].0];
                items.push(format!(
                    "{{\"output\":{},\"path\":{},\"w\":{},\"h\":{},\"logical\":{}}}",
                    quote(&o.name), quote(&path), image.width, image.height, json_rect(o.logical)
                ));
            }
            println!("{{\"result\":\"grab\",\"images\":[{}],\"grabMs\":{:.1}}}", items.join(","), ms(start));
        }
        "scroll" => {
            let (out, region) = (out.ok_or("serve --out")?, region.ok_or("serve --region")?);
            Session::new()?.scroll(output.as_deref(), region, &out, &text)?;
        }
        "countdown" => {
            let cancelled = Session::new()?.countdown(output.as_deref(), Duration::from_millis(time), &text)?;
            println!("{{\"result\":\"{}\"}}", if cancelled { "cancel" } else { "done" });
        }
        "pointer" => {
            let mut session = Session::new()?;
            let (index, x, y) = session.pointer()?.ok_or("puntatore non trovato")?;
            let o = &session.outputs()[index];
            println!("{{\"result\":\"pointer\",\"output\":{},\"region\":{},\"logical\":{}}}", quote(&o.name), json_rect(Rect::new(x, y, 0, 0)), json_rect(o.logical));
        }
        "bench" => {
            for _ in 0..runs {
                let start = Instant::now();
                let mut session = Session::new()?;
                let connected = ms(start);
                let hold = Some(Duration::from_millis(150));
                let (_, t) = session.select(SelectOptions { options, font: font.clone(), accent, auto_close: hold })?;
                println!("connessione {connected:.1} ms, cattura {:.1} ms, overlay visibile {:.1} ms", t.grab_ms, connected + t.shown_ms);
                std::thread::sleep(Duration::from_millis(200));
            }
        }
        _ => return Err("comandi: select, grab, scroll, countdown, pointer, bench".into()),
    }
    Ok(())
}

fn main() {
    if let Err(error) = run() {
        eprintln!("{error}");
        std::process::exit(1);
    }
}
