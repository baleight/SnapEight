<p align="center">
  <img src="assets/icon_S8.png" width="112" alt="SnapEight">
</p>

<h1 align="center">SnapEight</h1>

<p align="center">
  Cattura schermo, annotazione e OCR per Windows 10 e 11.<br>
  Gratuito, veloce e leggero: si apre in un istante e resta nel tray.
</p>

<p align="center">
  <a href="https://github.com/baleight/SnapEight/releases/latest"><b>⬇ Scarica l'ultima versione</b></a>
  ·
  <a href="#installazione">Installazione</a>
  ·
  <a href="#sicurezza-e-privacy">Privacy</a>
  ·
  <a href="#c-rust-e-blood">C# e Blood</a>
  ·
  <a href="#english">English</a>
</p>

---

## Funzioni

**Cattura**
- Area, finestra, finestra attiva, schermo intero o un singolo monitor; ripeti l'ultima area con un tasto
- **Cattura a scorrimento**: un clic su una pagina o un elenco e SnapEight lo scorre dall'inizio alla fine, in un'immagine sola
- Lo schermo si congela all'istante (50–100 ms anche con due monitor), con lente d'ingrandimento e misure in pixel
- Dopo la cattura l'immagine è già **salvata nella cartella catture e copiata negli appunti**, e si apre lo **Storico Catture**

**Editor**
- Frecce, linee, forme, mano libera, testo, fumetti, numeri di passo, graffe, timbri ed emoji, evidenziatore, offuscamento, lente, ritaglio
- **Ritaglio inverso**: toglie una striscia dal centro dell'immagine e unisce le due parti
- Stili rapidi per ogni strumento, annulla/ripeti illimitato, tela che si allarga quando un oggetto esce dal bordo
- ✓ / ✗ sull'oggetto appena inserito per confermarlo o toglierlo
- **Salvataggio automatico** in PNG; gli oggetti restano **modificabili**: riapri il file e cambia il testo di un fumetto o sposta una freccia
- Esporta in PNG, JPG, BMP, GIF, TIFF o PDF; negli appunti la trasparenza resta

**Testo (OCR)**
- Le parole riconosciute si evidenziano nell'immagine: trascina per selezionarle, Ctrl+C per copiarle
- Usa il motore OCR integrato in Windows: funziona offline, niente viaggia in rete
- Facoltativo: **riconoscimento migliorato con PP-OCRv5** (Impostazioni → OCR). Scarica 12 MB di modelli, li prova sul tuo PC e ti dice quanto è veloce; legge meglio testo piccolo, percorsi e codici, ma è più lento

**Storico Catture**
- Clic sull'icona del tray: le ultime catture con miniature, apri, copia, trascina in altre app
- Trascina dentro un'immagine o premi Ctrl+V per aggiungerla
- Le catture stanno in `Immagini\SnapEight`; quelle più vecchie di 30 giorni (o del periodo che scegli, oppure mai) vanno nel Cestino

**Altro**
- Tema chiaro e scuro (segue Windows), interfaccia in italiano e inglese
- Avvio con Windows, aggiornamenti automatici firmati

## Tasti predefiniti

| Tasto | Azione |
|---|---|
| `Stamp` | Cattura un'area |
| `Alt+Stamp` | Cattura una finestra |
| `Ctrl+Stamp` | Schermo intero |
| `Maiusc+Stamp` | Ripeti l'ultima area |
| `Ctrl+Maiusc+Stamp` | Cattura un'area e riconosce il testo |

Nell'editor: `Ctrl+Invio` copia e chiude, `Ctrl+Maiusc+Invio` salva e chiude, `Ctrl+Z` / `Ctrl+Y` annulla e ripeti.
Tutti i tasti si cambiano nelle impostazioni, dove puoi darne uno anche alla cattura a scorrimento (altrimenti è nel menu dell'icona). Al primo avvio SnapEight propone di prendere il tasto Stamp, che Windows assegna allo Strumento di cattura.

## Installazione

1. Scarica `SnapEight-Setup-X.Y.Z.exe` dalle [release](https://github.com/baleight/SnapEight/releases/latest).
2. Avvialo: si installa per il tuo utente, senza diritti di amministratore.
3. SnapEight parte nel tray, vicino all'orologio. Clic sinistro: Storico Catture; clic destro: menu.

Requisiti: Windows 10 (2004) o Windows 11, 64 bit.

Windows SmartScreen può avvisare che l'editore non è riconosciuto: l'installer non ha un certificato a pagamento.
Puoi verificarne l'autenticità con la firma qui sotto.

### Linux (CachyOS, Arch)

C'è anche una versione per Linux, per niri e i compositor Wayland basati su wlroots, in [`linux/`](linux/README.md).
Scarica il pacchetto `.pkg.tar.zst` dalla [release per Linux](https://github.com/baleight/SnapEight/releases/tag/linux-v0.1.15) e installalo:

```sh
sudo pacman -U snapeight-0.1.15-2-x86_64.pkg.tar.zst
```

## Sicurezza e privacy

- **Nessun dato inviato:** niente account, niente statistiche d'uso. Il programma usa la rete solo per gli aggiornamenti
  (un controllo al giorno sulla pagina pubblica delle release; si disattiva con `"CheckForUpdates": false` in `settings.json`) e per scaricare
  i modelli di PP-OCRv5, se attivi il riconoscimento migliorato.
- **Aggiornamenti firmati:** ogni installer pubblicato ha una firma ECDSA (`.sig`). SnapEight installa un aggiornamento solo se la firma
  corrisponde alla chiave pubblica incorporata nel programma; un file manomesso o pubblicato da altri non viene mai avviato.
- **Protezioni locali:** le DLL di sistema si caricano solo da System32, i comandi tra istanze arrivano solo dal tuo utente e mai dalla rete,
  le cartelle si aprono con Esplora file senza eseguire percorsi, le immagini preparate apposta per esaurire la memoria vengono rifiutate.

Hai trovato un problema di sicurezza? Scrivi da [Issues](https://github.com/baleight/SnapEight/issues) senza dettagli pubblici,
ti risponderò per avere le informazioni in privato.

## Riga di comando

Con SnapEight già in esecuzione i comandi vengono passati all'istanza attiva:

```
SnapEight.exe --region | --window | --activewindow | --fullscreen | --monitor N|all | --last | --scroll | --ocr
SnapEight.exe --file immagine.png | --clipboard | --history | --settings | --exit
```

## C#, Rust e Blood

SnapEight è scritto in C# con WinForms. Ho provato due alternative e le ho misurate: Rust non cambia abbastanza le cose, Blood sì.
Per questo ora ci sono **due versioni**:

| | Stato | Codice | Scarica |
|---|---|---|---|
| **SnapEight** (C#) | Stabile, consigliata | [`src/`](src) | [ultima versione](https://github.com/baleight/SnapEight/releases/latest) |
| **SnapBlood** (Blood) | Anteprima, in prova | [`blood/`](blood/README.md) | [anteprima 0.1.15](https://github.com/baleight/SnapEight/releases/tag/blood-v0.1.15) |

**Tra qualche mese SnapEight passerà a Blood**, dopo le prove su vari PC. Fino ad allora la versione in C# resta quella consigliata.
Se vuoi aiutare, prova l'anteprima e racconta in [Issues](https://github.com/baleight/SnapEight/issues) come va sul tuo PC.

### Rust: la stessa velocità

Ho riscritto in Rust la parte in cui la velocità conta di più, l'overlay di selezione (cattura dei monitor, finestra a tutto schermo,
primo disegno), e ho misurato le due versioni sullo stesso PC con due monitor Full HD.

<p align="center">
  <img src="docs/overlay-winforms-vs-rust.svg" width="720" alt="Tempo per mostrare l'overlay, mediana in millisecondi. Totale: C# WinForms 61, Rust 54. Cattura dello schermo: 41 e 38. Tutto il resto: 19 e 15.">
</p>

La differenza è di pochi millisecondi su 60 e non si percepisce. Due terzi del tempo sono la copia dello schermo, che è la stessa chiamata di
Windows (`BitBlt`) in qualunque linguaggio.

Mediana di 14 comparse consecutive, dal comando alla fine del primo disegno. Il codice della prova è in [`spikes/overlay-rs`](spikes/overlay-rs).

### Blood: molto più leggero

Con [Blood](https://github.com/anomalyco/blood) 0.0.30 la prova è stata più ampia: un clone quasi completo di SnapEight ([`blood/`](blood/README.md)), confrontato con l'originale sullo stesso PC.

| | C# (SnapEight) | Blood (clone) |
|---|---:|---:|
| Dimensione del programma | 181 MB | **1,7 MB** |
| Avvio | 252 ms | **42 ms** |
| Memoria privata a riposo | 31 MB | **8 MB** |
| Memoria privata con l'editor aperto | 52 MB | **18 MB** |
| Dal comando esterno all'overlay visibile | 186 ms | **73 ms** |
| Apertura dell'editor | 745 ms | **60 ms** |

Mediane di 3 giri alternati (9 comparse per l'overlay). I tempi comprendono l'avvio del comando: per questo non si confrontano con quelli
della prova in Rust. Con il programma già attivo, l'overlay compare in circa 50–60 ms in entrambe le versioni.

Blood vince su peso, memoria e avvio, e a parità di oggetti le due versioni disegnano immagini identiche pixel per pixel.
Oggi però il linguaggio è in "early pre-alpha": cambia senza garantire la compatibilità e il supporto a Windows è sperimentale.
Per questo il passaggio avverrà solo dopo le prove.

## Compilare

Serve l'SDK .NET 10 (vedi `global.json`). Nessuna dipendenza NuGet: WinForms, GDI/GDI+ e le API di Windows.

```powershell
dotnet build SnapEight.slnx                                   # compila (gli avvisi sono errori)
dotnet test SnapEight.slnx                                    # test xUnit
dotnet publish src\SnapEight\SnapEight.csproj -c Release   # exe autonomo single-file
```

L'installer si crea con [Inno Setup](https://jrsoftware.org/isinfo.php) da `installer/SnapEight.iss`; la firma degli aggiornamenti con
`tools/SignRelease`. Note per chi contribuisce in [`CLAUDE.md`](CLAUDE.md), funzioni complete in [`SPECIFICA_TECNICA.md`](SPECIFICA_TECNICA.md).

## Licenza

[MIT](LICENSE).

I modelli del riconoscimento migliorato sono [PP-OCRv5 di PaddleOCR](https://github.com/PaddlePaddle/PaddleOCR) (Apache 2.0), scaricati da Hugging Face solo se lo attivi. Le icone sono [Material Symbols](https://fonts.google.com/icons) di Google, licenza [Apache 2.0](https://www.apache.org/licenses/LICENSE-2.0).

---

## English

**SnapEight** is a free, fast and lightweight screen capture, annotation and OCR tool for Windows 10 and 11.

- Capture a region, window, full screen or monitor with global hotkeys (`PrintScreen` and its combinations); the image is saved,
  copied to the clipboard and shown in the capture history right away.
- Scrolling capture: one click turns a whole page or list into a single image.
- Annotate with arrows, shapes, text, callouts, step numbers, stamps, highlighter, blur and magnifier. The editor saves automatically to PNG and
  objects stay **editable** when you reopen the file.
- Offline OCR with the Windows built-in engine: select recognized words right on the image and copy them.
- Captures live in `Pictures\SnapEight`; those older than 30 days (or the period you choose, or never) go to the Recycle Bin.
- Light and dark theme, Italian and English UI.
- **C#, Rust and Blood:** a Rust rewrite of the selection overlay took 54 ms against 61 ms in C#, too little to notice. A near-complete clone in
  [Blood](https://github.com/anomalyco/blood) is much lighter (1.7 MB against 181 MB, 8 MB of idle private memory against 31 MB) and starts faster.
  Both versions are available: the C# one is stable and recommended, the Blood one is a [preview](https://github.com/baleight/SnapEight/releases/tag/blood-v0.1.15) ([source](blood/README.md)).
  **SnapEight will move to Blood in a few months**, after testing on a range of PCs.
- **Privacy and security:** no accounts or telemetry; the network is used only for updates and, if you enable it, to download the
  enhanced OCR models. Updates are checked once a day and installed only if the ECDSA signature matches the
  public key built into the app.

[Download the latest release](https://github.com/baleight/SnapEight/releases/latest) · MIT license.

**Linux (CachyOS, Arch):** a separate version for niri and wlroots-based Wayland compositors lives in [`linux/`](linux/README.md);
get the `.pkg.tar.zst` from the [Linux release](https://github.com/baleight/SnapEight/releases/tag/linux-v0.1.15) and install it with `sudo pacman -U`.
