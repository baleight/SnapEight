//! Prova dell'overlay di selezione in Rust.
//!
//! `overlay-spike --runs 20`  misura: mostra l'overlay, lo chiude al primo disegno, ripete.
//! `overlay-spike`            interattivo: trascina per scegliere una regione, Esc o tasto destro per uscire.

mod core;

#[cfg(windows)]
mod win;
#[cfg(windows)]
use win as platform;

#[cfg(unix)]
mod x11;
#[cfg(unix)]
use x11 as platform;

use std::time::{Duration, Instant};

/// I tempi di una comparsa dell'overlay, in millisecondi.
pub struct Run {
    /// Lettura dello schermo e del puntatore.
    pub grab_ms: f64,
    /// Elenco delle finestre visibili.
    pub windows_ms: f64,
    pub windows: usize,
    /// Composizione del primo fotogramma (già compresa nel totale).
    pub compose_ms: f64,
    /// Dall'inizio alla fine del primo disegno: lo stesso punto in cui la versione C# scrive "Overlay visibile".
    pub total_ms: f64,
}

pub fn ms(since: Instant) -> f64 {
    since.elapsed().as_secs_f64() * 1000.0
}

fn median(values: &mut [f64]) -> f64 {
    values.sort_by(|a, b| a.total_cmp(b));
    let n = values.len();
    if n % 2 == 1 { values[n / 2] } else { (values[n / 2 - 1] + values[n / 2]) / 2.0 }
}

fn print_run(index: usize, run: &Run) {
    println!(
        "prova {index:>2}: totale {:6.1} ms | cattura {:5.1} | finestre {:4.1} ({:>2}) | finestra e disegno {:5.1} (composizione {:4.1})",
        run.total_ms,
        run.grab_ms,
        run.windows_ms,
        run.windows,
        run.total_ms - run.grab_ms - run.windows_ms,
        run.compose_ms
    );
}

fn main() {
    let startup_ms = platform::startup_ms();
    let mut runs = 0usize;
    let mut pause = 400u64;
    let mut args = std::env::args().skip(1);
    while let Some(arg) = args.next() {
        match arg.as_str() {
            "--runs" => runs = args.next().and_then(|v| v.parse().ok()).expect("--runs N"),
            "--pause" => pause = args.next().and_then(|v| v.parse().ok()).expect("--pause MS"),
            other => {
                eprintln!("argomento sconosciuto: {other}");
                std::process::exit(2);
            }
        }
    }

    let init = Instant::now();
    let session = match platform::Session::new() {
        Ok(session) => session,
        Err(error) => {
            eprintln!("avvio non riuscito: {error}");
            std::process::exit(1);
        }
    };
    let init_ms = ms(init);
    println!("{}", session.describe());
    if let Some(startup) = startup_ms {
        println!("dal lancio del processo a main: {startup:.1} ms");
    }
    println!("preparazione (connessione, classe della finestra, font): {init_ms:.1} ms");

    if runs == 0 {
        match session.run_once(false) {
            Ok((run, region)) => {
                print_run(1, &run);
                match region {
                    Some(r) => println!("regione scelta: {} x {} in ({}, {})", r.w, r.h, r.x, r.y),
                    None => println!("annullato"),
                }
            }
            Err(error) => eprintln!("errore: {error}"),
        }
        return;
    }

    let mut all = Vec::with_capacity(runs);
    for index in 1..=runs {
        match session.run_once(true) {
            Ok((run, _)) => {
                print_run(index, &run);
                all.push(run);
            }
            Err(error) => {
                eprintln!("errore alla prova {index}: {error}");
                std::process::exit(1);
            }
        }
        // Il desktop deve ridisegnarsi prima della prova successiva
        std::thread::sleep(Duration::from_millis(pause));
    }

    println!();
    println!("prima prova (processo appena partito): {:.1} ms", all[0].total_ms);
    if all.len() > 1 {
        let warm = &all[1..];
        let mut total: Vec<f64> = warm.iter().map(|r| r.total_ms).collect();
        let mut grab: Vec<f64> = warm.iter().map(|r| r.grab_ms).collect();
        let mut rest: Vec<f64> = warm.iter().map(|r| r.total_ms - r.grab_ms).collect();
        let (min, max) = total.iter().fold((f64::MAX, f64::MIN), |(lo, hi), v| (lo.min(*v), hi.max(*v)));
        println!(
            "prove successive ({}): totale mediana {:.1} ms (min {:.1}, max {:.1}) | cattura mediana {:.1} | tutto il resto mediana {:.1}",
            warm.len(),
            median(&mut total),
            min,
            max,
            median(&mut grab),
            median(&mut rest)
        );
    }
}
