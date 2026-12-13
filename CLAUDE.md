# SnapEight

Cattura schermo, annotazione e OCR per Windows 11. Obiettivo: velocità e leggerezza.
Funzioni e priorità sono in `SPECIFICA_TECNICA.md`; questo file dice come lavorare sul codice.

## Comandi

```powershell
dotnet build SnapEight.slnx                                   # compila (gli avvisi sono errori)
dotnet test SnapEight.slnx                                    # xUnit
dotnet publish src\SnapEight\SnapEight.csproj -c Release   # exe autonomo single-file
```

L'exe pubblicato è in `src\SnapEight\bin\Release\net10.0-windows10.0.19041.0\win-x64\publish\`.
Prima di ricompilare va chiusa l'istanza attiva (`SnapEight.exe --exit`), altrimenti l'exe è bloccato.

## Regole

- **Niente codice copiato da `greenshot-main`**: è GPLv3 e serve solo per capire i comportamenti.
- **Nessuna dipendenza NuGet nell'app.** WinForms + GDI/GDI+ e le API di Windows bastano.
- **Niente WPF, niente plugin, niente designer**: le finestre sono costruite in codice.
- P/Invoke solo in `Native/`, con `LibraryImport`.
- Ogni testo dell'interfaccia passa da `L.T("chiave")` e va aggiunto sia a `Localization/it.json` sia a `en.json`.
- JSON solo con il contesto generato `AppJsonContext` (niente reflection).
- Commenti e messaggi di log in italiano.

## Struttura

| Cartella | Contenuto |
|---|---|
| `App/` | `AppController` (comandi, hotkey, tray), `HistoryForm` (storico catture), istanza singola, log, avvio automatico |
| `Capture/` | `ScreenGrabber`, `WindowFinder`, `CaptureController`, `Overlay/SelectionOverlay` |
| `Output/` | Destinazioni, modello del nome file, lettura e scrittura immagini, appunti |
| `Editor/` | `EditorForm`, `Surface`, oggetti (`Drawables.cs`), `UndoStack`, `ImageOps` |
| `Ocr/` | `WindowsOcr` (Windows.Media.Ocr) |
| `Settings/` | `AppSettings` (JSON) e `SettingsForm` |

## Cose da sapere

- **Overlay:** lo schermo congelato e l'oscuramento si disegnano con GDI (`DibSurface`, `BitBlt`, `GdiAlphaBlend`).
  Con GDI+ il primo disegno di due monitor Full HD costava 100–200 ms; con GDI l'overlay compare in 50–100 ms.
  Si ridisegnano solo i rettangoli cambiati (`UpdateVisual`).
- **Cronologia dell'editor:** ogni passo tiene una copia dell'elenco degli oggetti (`EditorState`); le bitmap solo nei passi
  che cambiano l'immagine. Ogni modifica passa da `Surface.Apply(chiave, azione)`; chiavi uguali consecutive si uniscono.
- **Evidenziatore, offuscamento e lente** lavorano solo sull'immagine di sfondo, non sugli altri oggetti.
- **Stili rapidi:** `Style.DefaultPresets` (di fabbrica) e `AppSettings.ToolPresets` (quelli dell'utente). Le anteprime di `PresetPanel`
  disegnano un oggetto campione col suo `Draw`: un nuovo stile o strumento compare corretto senza icone da preparare.
- **Maniglie gialle** (`Drawable.AccentHandle`): coda del fumetto, puntatore del numero di passo, centro della lente.
- **Timbri:** vettoriali in `Stamps.cs`, emoji a colori con Direct2D/DirectWrite (`Native/Direct2D.cs`, vtable COM a mano,
  fabbriche create alla prima emoji, bitmap in cache per dimensione), immagini dell'utente nella cartella `Stamps` accanto a `settings.json`.
- **Modalità portable:** se accanto all'exe c'è `settings.json`, si usa quello invece di `%APPDATA%\SnapEight`.
  Utile per le prove: con le hotkey vuote e `AskedPrintScreenKey: true` il programma non tocca il sistema.
- **Prove da riga di comando:** `--region`, `--window`, `--activewindow`, `--fullscreen`, `--monitor N|all`, `--last`,
  `--ocr`, `--file <img>`, `--clipboard`, `--settings`, `--history`, `--exit` vengono inoltrati all'istanza attiva.
- **Storico:** clic sinistro sull'icona del tray (menu sul tasto destro). Pannello senza bordo in basso a destra che sale dal bordo
  con un'animazione e si chiude perdendo il fuoco; lista scrollabile (owner-draw) dei file della cartella catture, al massimo 500;
  le miniature si preparano in background e restano in cache finché il pannello è aperto.
- **Aggiornamenti:** `UpdateChecker` legge l'ultima release di `baleight/SnapEight` su GitHub, 20 s dopo l'avvio e al massimo una volta al giorno
  (`CheckForUpdates`, `LastUpdateCheck` in `settings.json`). Se il tag è più recente avvisa dal tray; al clic scarica `SnapEight-Setup-*.exe`
  e lo avvia con `/SILENT`. Per ogni release va allegato l'installer con quel nome.
- **Log:** `%LOCALAPPDATA%\SnapEight\log.txt`, con i tempi di avvio, dell'overlay e dell'OCR.
- **Publish:** non usare `EnableCompressionInSingleFile`: l'exe scende a 68 MB ma l'avvio raddoppia e la memoria privata
  passa da 29 a 121 MB.
