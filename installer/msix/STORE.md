# Invio al Microsoft Store

Testi e valori da incollare in Partner Center. Il pacchetto si crea con `Build-Msix.ps1` (vedi sotto).

## 1. Pacchetto

```powershell
.\installer\msix\Build-Msix.ps1 -IdentityName "<Package/Identity/Name>" -Publisher "CN=<GUID>" -PublisherDisplayName "<nome>"
```

I tre valori sono in Partner Center → *Identità del prodotto*. Si carica `artifacts\msix\SnapEight-<versione>.0-x64.msix` così com'è:
lo firma Microsoft. La versione è quella di `SnapEight.csproj` e deve crescere a ogni invio.

Prima dell'invio:

- prova locale: `.\installer\msix\Build-Msix.ps1 -Register` (serve la Modalità sviluppatore), poi controllare avvio con Windows,
  pagina Informazioni senza «Cerca aggiornamenti», domanda sul tasto Stamp, domanda sulla versione di GitHub se è installata;
- facoltativo: Windows App Certification Kit sul pacchetto (da amministratore).

## 2. Proprietà

| Campo | Valore |
|---|---|
| Categoria | Utilità e strumenti |
| Prezzo | Gratuito |
| Informativa sulla privacy | `https://github.com/baleight/SnapEight/blob/main/PRIVACY.md` |
| Sito web | `https://github.com/baleight/SnapEight` |
| Contatto di supporto | `https://github.com/baleight/SnapEight/issues` |
| Requisiti di sistema | Windows 10 versione 2004 (19041) o successiva, x64 |

## 3. Capability con restrizioni: `runFullTrust`

Partner Center chiede perché serve. Testo (in inglese, lo legge chi certifica):

> SnapEight is a classic Win32 desktop application (WinForms, .NET) packaged as MSIX. It needs runFullTrust to: register
> global hotkeys (RegisterHotKey) such as Print Screen; capture the screen and individual windows with GDI (BitBlt) and
> show a full-screen selection overlay across all monitors; find scrollable areas with UI Automation and scroll the one the
> user picks (UI Automation or simulated mouse wheel) for scrolling capture; run in the notification area (tray icon) and start with
> Windows through the declared StartupTask; save captures to the user's Pictures folder and move expired captures to the
> Recycle Bin. None of these are available to a sandboxed app. The app does not update itself (updates come only from the
> Microsoft Store) and its only network use is optional: if the user turns on "Enhanced recognition" in the settings, it
> downloads OCR model files (data, no code) from huggingface.co and runs them with the ONNX Runtime that ships with Windows.

## 4. Note per la certificazione

> SnapEight runs in the notification area (tray). After launch, left-click the tray icon to open the capture history, or
> right-click it for the menu with all capture commands. Press Print Screen (or pick a capture command from the tray menu)
> to take a screenshot: drag to select an area; the image is saved to Pictures\SnapEight and copied to the clipboard. On
> Windows 11, if Print Screen opens the Snipping Tool, the app offers on first run to open Windows Settings
> (Accessibility → Keyboard) so the user can turn that option off; the app never changes it on its own. Scrolling capture: open a long web page, choose
> "Scrolling capture" from the tray menu and click the highlighted area; the page scrolls by itself, Esc or a click stops it. No account or
> sign-in is needed. The app has no in-app update mechanism in this package. If the non-Store version (from GitHub) is
> installed, the app asks once whether to uninstall it.

## 5. Scheda, italiano (it-IT)

**Nome:** SnapEight

**Descrizione breve** (anche per la ricerca):

> Cattura schermo, annotazione e OCR per Windows. Gratuito, veloce e leggero: si apre in un istante e resta nel tray.

**Descrizione:**

> SnapEight cattura lo schermo, ti fa annotare l'immagine e riconosce il testo, senza farti aspettare: lo schermo si congela in un istante anche con due monitor, e il programma resta leggero nell'area di notifica.
>
> CATTURA
> • Area, finestra, finestra attiva, schermo intero o un singolo monitor; ripeti l'ultima area con un tasto
> • Cattura a scorrimento: scegli l'area evidenziata e con un clic l'intera pagina diventa una sola immagine
> • Lente d'ingrandimento e misure in pixel mentre selezioni
> • Dopo la cattura l'immagine è già salvata e copiata negli appunti, e si apre lo Storico Catture
>
> EDITOR
> • Frecce, linee, forme, mano libera, testo, fumetti, numeri di passo, graffe, timbri ed emoji, evidenziatore, offuscamento, lente, ritaglio
> • Stili rapidi per ogni strumento, annulla e ripeti illimitati, tela che si allarga quando un oggetto esce dal bordo
> • Salvataggio automatico: gli oggetti restano modificabili quando riapri il file
> • Esporta in PNG, JPG, BMP, GIF, TIFF o PDF, con la trasparenza
>
> TESTO (OCR)
> • Le parole riconosciute si evidenziano nell'immagine: trascina per selezionarle e copiale
> • Usa il motore OCR di Windows: funziona offline, niente viaggia in rete
> • Riconoscimento migliorato facoltativo (PP-OCRv5): i modelli si scaricano una volta, poi resta tutto sul PC
>
> STORICO CATTURE
> • Un clic sull'icona nel tray: le ultime catture con miniature, da aprire, copiare o trascinare in altre app
> • Pulizia automatica: le catture vecchie vanno nel Cestino dopo il periodo che scegli
>
> PRIVACY
> • Nessun account, nessuna pubblicità, nessuna telemetria: catture e impostazioni restano sul tuo computer
>
> Tema chiaro e scuro, tasti rapidi personalizzabili, italiano e inglese.

**Funzionalità del prodotto** (una per riga):

- Cattura di area, finestra, schermo intero o singolo monitor
- Cattura a scorrimento di pagine e documenti lunghi
- Editor con frecce, testo, fumetti, numeri di passo, timbri ed emoji
- Evidenziatore e offuscamento per nascondere dati riservati
- Riconoscimento del testo (OCR) offline
- Storico delle catture con miniature dal tray
- Oggetti modificabili anche dopo il salvataggio
- Esportazione in PNG, JPG, PDF e altri formati
- Tasti rapidi globali personalizzabili
- Pulizia automatica delle catture vecchie
- Nessun account, nessuna telemetria

**Parole chiave** (massimo 7): cattura schermo, screenshot, annotazione, OCR, ritaglio schermo, editor immagini, stamp

**Novità di questa versione:**

> • Cattura a scorrimento rinnovata: le aree che scorrono si evidenziano da sole e un clic cattura tutta la pagina
> • Giunte più precise anche con video, intestazioni, banner e pulsanti fissi
> • Lo Storico Catture compare in modo più fluido
> • Il doppio clic sull'icona nel tray non apre più la cartella (si può riattivare nelle impostazioni)

Da aggiungere in fondo solo se la 0.1.13 non è mai stata pubblicata nello Store:

> • Nuovo aspetto in stile Windows 11, con icone nuove, in tema chiaro e scuro
> • OCR: gli elementi affiancati restano sulla stessa riga e le tabelle si incollano in colonne
> • Riconoscimento migliorato facoltativo (PP-OCRv5), da attivare in Impostazioni → OCR

## 6. Scheda, inglese (en-US)

**Name:** SnapEight

**Short description:**

> Screen capture, annotation and OCR for Windows. Free, fast and light: it opens instantly and stays in the tray.

**Description:**

> SnapEight captures your screen, lets you annotate the image and recognizes text, without making you wait: the screen freezes instantly even with two monitors, and the app stays light in the notification area.
>
> CAPTURE
> • Region, window, active window, full screen or a single monitor; repeat the last region with one key
> • Scrolling capture: pick the highlighted area and one click turns the whole page into a single image
> • Magnifier and pixel measurements while you select
> • After a capture the image is already saved and copied to the clipboard, and the Capture History opens
>
> EDITOR
> • Arrows, lines, shapes, freehand, text, speech bubbles, step numbers, braces, stamps and emoji, highlighter, blur, magnifier, crop
> • Quick styles for every tool, unlimited undo and redo, a canvas that grows when an object crosses the edge
> • Automatic saving: objects stay editable when you reopen the file
> • Export to PNG, JPG, BMP, GIF, TIFF or PDF, with transparency
>
> TEXT (OCR)
> • Recognized words are highlighted on the image: drag to select them and copy
> • Uses the Windows OCR engine: works offline, nothing is sent over the network
> • Optional enhanced recognition (PP-OCRv5): the models are downloaded once, then everything stays on the PC
>
> CAPTURE HISTORY
> • One click on the tray icon: your latest captures with thumbnails, to open, copy or drag into other apps
> • Automatic cleanup: old captures go to the Recycle Bin after the period you choose
>
> PRIVACY
> • No account, no ads, no telemetry: captures and settings stay on your computer
>
> Light and dark theme, customizable hotkeys, Italian and English.

**Product features:**

- Capture a region, window, full screen or single monitor
- Scrolling capture of long pages and documents
- Editor with arrows, text, speech bubbles, step numbers, stamps and emoji
- Highlighter and blur to hide sensitive data
- Offline text recognition (OCR)
- Capture history with thumbnails from the tray
- Objects stay editable after saving
- Export to PNG, JPG, PDF and more
- Customizable global hotkeys
- Automatic cleanup of old captures
- No account, no telemetry

**Keywords** (max 7): screenshot, screen capture, annotation, OCR, snipping tool, image editor, print screen

**What's new in this version:**

> • Improved scrolling capture: scrollable areas are highlighted automatically and one click captures the whole page
> • Cleaner seams, even with videos and fixed headers, banners and buttons
> • The Capture History appears more smoothly
> • Double-clicking the tray icon no longer opens the folder (you can turn it back on in the settings)

Add at the end only if 0.1.13 was never published in the Store:

> • New Windows 11 look with new icons, in light and dark theme
> • OCR: side-by-side items stay on the same line, and tables paste as columns
> • Optional enhanced recognition (PP-OCRv5), to turn on in Settings → OCR

## 7. Immagini

- **Logo della scheda:** `artifacts\msix\StoreListing-300x300.png` (lo crea `Build-Msix.ps1`).
- **Screenshot:** almeno uno per lingua, PNG, 1366×768 o più grande (fino a 3840×2160). Consigliati quattro: overlay di
  selezione con la lente, editor con annotazioni, Storico Catture, testo riconosciuto dall'OCR. Vanno fatti con l'interfaccia
  nella lingua della scheda (Impostazioni → Generale → Lingua).

## 8. Classificazione per età

Questionario IARC: programma di utilità, nessun contenuto, nessuna comunicazione tra utenti, nessun acquisto, nessuna
condivisione della posizione o di dati personali. Risultato atteso: adatto a tutti (3+).
