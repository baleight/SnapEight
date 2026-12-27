# SnapEight per Linux

Cattura schermo, annotazione e OCR per niri e per i compositor Wayland basati su wlroots (sway, river, labwc…).
È un'app separata da quella per Windows (`../src`): stesso editor e stessi PNG modificabili, interfaccia in Avalonia.

## Installare (Arch, CachyOS)

Il pacchetto già pronto è nella [release per Linux](https://github.com/baleight/SnapEight/releases/tag/linux-v0.1.15):

```sh
sudo pacman -U snapeight-0.1.15-2-x86_64.pkg.tar.zst
```

Oppure si compila da qui (servono `dotnet-sdk` e `cargo`):

```sh
packaging/package.sh          # crea il pacchetto in ~/.cache/snapeight-build/package
sudo pacman -U ~/.cache/snapeight-build/package/snapeight-*.pkg.tar.zst
```

Facoltativi: `tesseract` con `tesseract-data-ita` ed `eng` (OCR), `onnxruntime-cpu` (riconoscimento migliorato PP-OCRv5).

## Usare

I tasti rapidi si assegnano nel compositor: Impostazioni → Tasti rapidi mostra le righe da copiare in `config.kdl` di niri.

| Comando | Cosa fa |
|---|---|
| `snapeight --region` | regione, con la lente (T testo, M puntatore, Z lente, Spazio finestra, frecce, Esc) |
| `snapeight --ocr` | regione, copia il testo |
| `snapeight --scroll` | area che scorre, fino in fondo (Esc per fermare) |
| `snapeight --window`, `--activewindow` | finestra, solo su niri |
| `snapeight --fullscreen`, `--monitor N\|all`, `--last` | schermo intero, monitor, ultima regione |
| `snapeight --file IMMAGINE`, `--clipboard` | apre nell'editor |
| `snapeight --history`, `--settings`, `--exit` | storico, impostazioni, chiusura |

## Differenze da Windows

- La selezione sta in un solo monitor.
- Le finestre si catturano solo su niri, che mette anche lui l'immagine negli appunti.
- Nella cattura a scorrimento l'area si sceglie trascinando: non c'è l'evidenziazione delle aree con un clic.
- Formati di salvataggio: PNG, JPEG, BMP, WebP e PDF. GIF si apre ma non si salva; TIFF non è gestito.
- Lo storico si apre e si chiude con un clic sull'icona del tray, sotto la barra (posizione solo su niri); non si chiude perdendo il fuoco.
- Nessun aggiornamento automatico: se ne occupa il pacchetto.
