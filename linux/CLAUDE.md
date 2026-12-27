# SnapEight per Linux

App separata da quella Windows: niente progetti in comune, i file condivisi sono copie adattate. Non modificare `../src` da qui.

Allineata alla versione Windows **0.1.15**. Prima di portare altro, confrontare con GitHub (`baleight/SnapEight`): la copia in `../src` può essere
più vecchia. Non portata la ricerca delle aree che scorrono con un clic (UI Automation, su Wayland non c'è un equivalente con le posizioni a schermo).

## Comandi

```sh
dotnet build src/SnapEight.Linux            # compila anche l'helper in Rust, se è cambiato
dotnet test tests/SnapEight.Linux.Tests
cargo test --release                        # in overlay/, con --target-dir fuori da questa cartella
packaging/package.sh                        # pacchetto per Arch
```

`bin`, `obj` e `target` stanno in `~/.cache/snapeight-build` (`SNAPEIGHT_BUILD`), fuori dalla cartella sincronizzata.

## Regole

- Pacchetti: Avalonia (con SkiaSharp) e basta. L'helper usa solo i crate Wayland, `libc` e `ab_glyph`.
- Wayland si tocca solo in `overlay/`; i programmi esterni si avviano solo con `Native/Tools` (elenco di argomenti, mai una shell).
- Testi in `Localization/it.json` ed `en.json`; commenti e log in italiano; finestre costruite in codice, niente XAML.

## Struttura

| Cartella | Contenuto |
|---|---|
| `overlay/` | helper `snapeight-overlay`: `select` (overlay), `grab`, `scroll` e `countdown` (`panel.rs`), `bench` |
| `src/SnapEight.Linux/Compat/` | le classi GDI+ usate dall'editor, rifatte su Skia; `CanvasControl` disegna in pixel fisici |
| `Capture/` | `OverlayHelper` (avvia l'helper), `Compositor` (niri), `CaptureController`, `Scroll/` |
| `App/` | `AppController`, `Tray`, `HistoryWindow`, `Ui` (pulsanti e aiuti), `Theme`, `ThemeResources` |
| `Editor/`, `Ocr/`, `Output/`, `Settings/` | come su Windows |
| `packaging/` | `PKGBUILD`, file `.desktop` |

## Cose da sapere

- **Helper:** risponde con una riga di JSON; i pixel passano da un file in `$XDG_RUNTIME_DIR/snapeight`. `scroll` resta aperto e riceve i comandi
  (`grab`, `wheel N`, `height N`) dallo standard input. Il riquadro sta sempre fuori dall'area fotografata; se non c'è posto è trasparente.
- **`AppTheme`** è un alias di `SnapEight.App.Theme`: nei controlli Avalonia `Theme` è una loro proprietà.
- **Tray:** `TrayIcon` compare solo se registrata con `TrayIcon.SetIcons` sull'applicazione.
- **Storico a tendina:** il clic sul tray (`ToggleHistory`) chiede all'helper dov'è il puntatore (`pointer`: le coordinate della barra non sono quelle dello schermo)
  e a niri di spostare la finestra. Senza la regola di niri mostrata nelle impostazioni la finestra parte dal centro e scivola al suo posto.
- **Finestre fisse:** `Ui.FixSize` (minimo = massimo) le fa aprire fluttuanti da niri e sway.
- **Barra delle proprietà:** l'altezza dipende solo dalla larghezza della finestra, altrimenti l'immagine si sposta sotto il mouse.
- **Appunti:** `wl-copy` e `wl-paste`, perché Wayland li concede solo alla finestra attiva.
- **Test dell'interfaccia:** `UiTests` usa Avalonia.Headless con mouse e tastiera simulati; `SNAPEIGHT_SHOTS=cartella` salva le immagini delle finestre,
  `SNAPEIGHT_PREVIEW=file.png` il foglio di stili e timbri. Prove vere a richiesta: `SNAPEIGHT_SCROLL`, `SNAPEIGHT_OCR_INSTALL`.
- **Prove a mano:** `XDG_CONFIG_HOME` e `XDG_DATA_HOME` su cartelle temporanee; `SNAPEIGHT_X11=1` passa da XWayland.
