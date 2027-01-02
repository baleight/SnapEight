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

## Linux

`linux/` contiene un'app separata (Avalonia più un helper in Rust) con il suo `CLAUDE.md`: i file in comune sono copie adattate.
Le release Linux usano tag `linux-vX.Y.Z` e **non** devono essere "Latest" (`gh release create --latest=false`): `UpdateChecker` legge
`releases/latest` e si aspetta l'installer per Windows.

## Blood

`blood/` contiene SnapBlood, la riscrittura in Blood che sostituirà la versione C# dopo le prove su vari PC (`blood/README.md`).
Le release usano tag `blood-vX.Y.Z`, in anteprima e **non** "Latest" (`gh release create --prerelease --latest=false`), per lo stesso motivo di Linux.

## Struttura

| Cartella | Contenuto |
|---|---|
| `App/` | `AppController` (comandi, hotkey, tray), `Theme` e `ThemedRenderer` (colori e disegno di barre e menu), `HistoryForm` (storico catture), istanza singola, log, avvio automatico |
| `Capture/` | `ScreenGrabber`, `WindowFinder`, `CaptureController`, `Overlay/SelectionOverlay` |
| `Output/` | Destinazioni, modello del nome file, lettura e scrittura immagini, appunti |
| `Editor/` | `EditorForm`, `Surface`, oggetti (`Drawables.cs`), `UndoStack`, `ImageOps` |
| `Ocr/` | `WindowsOcr` (Windows.Media.Ocr), `OcrLayout` (righe come si vedono), `TextRecognizer` (sceglie il motore), `PaddleOcr`, `PaddleModels`, `OcrHardware` (PP-OCRv5) |
| `Settings/` | `AppSettings` (JSON) e `SettingsForm` |

## Cose da sapere

- **Overlay:** lo schermo congelato e l'oscuramento si disegnano con GDI (`DibSurface`, `BitBlt`, `GdiAlphaBlend`).
  Con GDI+ il primo disegno di due monitor Full HD costava 100–200 ms; con GDI l'overlay compare in 50–100 ms.
  Si ridisegnano solo i rettangoli cambiati (`UpdateVisual`).
- **Cattura a scorrimento** (`CaptureMode.Scroll`, `Capture/Scroll/`, tray "Cattura a scorrimento", `--scroll`, `HotkeyScroll` vuota di default):
  l'overlay (`scroll: true`) evidenzia solo le aree che scorrono in verticale; un clic cattura tutta l'area dall'inizio alla fine e rimette il
  contenuto dov'era, Tab sceglie tra aree una dentro l'altra, trascinando si cattura a mano dal punto in cui ci si trova.
  Le aree le trova `ScrollAreaFinder` con UI Automation (`Native/UiAutomation.cs`, vtable COM a mano, mai dal thread dell'interfaccia) mentre
  l'overlay è già visibile, ripetendo la ricerca: Chrome prepara l'albero solo alla prima richiesta e si ferma se una finestra opaca lo copre
  (per questo l'overlay ha `Opacity` 254/255). LibreWolf non dichiara nulla: lì resta il trascinamento con la rotellina.
  `ScrollCapture.RunAsync` sposta l'area con `SetScrollPercent` e ne legge la posizione, che i browser aggiornano in ritardo o con un'animazione
  (`ScrollAndSettleAsync`); se il programma ignora la richiesta passa alla rotellina (`SendInput`). Si ferma a fine contenuto, con Esc o un clic
  (non muovendo il mouse), a `ScrollMaxHeight` (30000) o se non trova la giunta; un fumetto spiega Limit, NoMatch e NoScroll.
  `ScrollStitcher` (logica pura, test con bitmap sintetiche) confronta celle e non righe intere, così video e pulsanti fissi non rompono la giunta;
  lo spostamento dichiarato vale come previsione e, se i pixel non dicono nulla, come risultato. Toglie ciò che resta fermo: i pulsanti si
  riempiono col contenuto visto in un altro fotogramma, le barre laterali restano nel primo e nell'ultimo. **Nel dubbio il contenuto non si tocca**:
  meglio una barra ripetuta che testo cancellato. `ScrollProgress` mostra l'altezza ed è esclusa dalla cattura (`WDA_EXCLUDEFROMCAPTURE`).
- **Cronologia dell'editor:** ogni passo tiene una copia dell'elenco degli oggetti (`EditorState`); le bitmap solo nei passi
  che cambiano l'immagine. Ogni modifica passa da `Surface.Apply(chiave, azione)`; chiavi uguali consecutive si uniscono.
- **Tela che si allarga:** `Surface.Commit` chiama `GrowCanvasToFit`: se un oggetto esce dalla tela (`Drawable.ContentBounds`: inserito, disegnato,
  incollato, spostato, ridimensionato; esclusi evidenziatore e offuscamento) la tela cresce con una zona trasparente e tutti gli oggetti si spostano; non si restringe mai. È lo stesso passo di cronologia;
  `CanvasGrown` fa compensare lo scroll a `EditorForm`.
- **Monitor con scale diverse:** l'editor prepara icone e misure coi DPI dell'apertura e l'immagine è in pixel, quindi `WindowDpi.KeepSizeOnDpiChange`
  annulla il ridimensionamento automatico di WinForms (`DpiChanged` con `Cancel`): spostata su un monitor al 150% la finestra resta identica.
- **Ritaglia inverso** (`ToolKind.CutOut`, tasto X, accanto a Ritaglia): toglie una striscia e unisce le due parti (`ImageOps.CutOut`). Il gesto decide la direzione
  (rettangolo più largo che alto = fascia orizzontale), Tab la inverte; gli oggetti tutti dentro la striscia spariscono, gli altri passano da `ImageOps.CutOutPoint`.
  Usa `ReplaceImage` come Ritaglia: un solo passo di cronologia.
- **Righe dell'OCR:** il motore di Windows spezza una riga dove c'è molto spazio e restituisce i pezzi uno sotto l'altro. `OcrLayout.MergeRows`
  (logica pura) riunisce i pezzi alla stessa altezza da sinistra a destra; tra un pezzo e l'altro va una tabulazione (`OcrWordBox.AfterGap`), così
  etichetta e valore restano sulla stessa riga e una tabella si incolla in colonne. Vale per l'OCR dal tray e per "Estrai testo" dell'editor.
- **Riconoscimento migliorato (PP-OCRv5):** facoltativo, `AppSettings.OcrEnhanced`, interruttore in impostazioni → OCR. Tutti passano da
  `TextRecognizer`: PP-OCRv5 se attivo e installato, altrimenti (o a ogni errore, o oltre 6000 px di lato) il motore di Windows.
  I modelli "mobile" ufficiali di PaddlePaddle in ONNX (rilevamento + lettura per la lingua: `PaddleModels.ForLanguage`) si scaricano da Hugging Face
  a una revisione fissa, in `%LOCALAPPDATA%\SnapEight\OcrModels` (portable: accanto a `settings.json`); valgono solo con dimensione e SHA-256 scritti
  nel codice, controllati allo scaricamento e a ogni caricamento (`ReadVerified`). Per un modello nuovo: revisione, dimensioni e impronte dei due file.
  Li esegue l'ONNX Runtime di Windows (`System32\onnxruntime.dll`, `Native/OnnxRuntime.cs`: API C chiamata per indice, come Direct2D): nessuna
  dipendenza e nessun codice scaricato, quindi vale anche nel pacchetto dello Store. `PaddleOcr` fa tutto senza OpenCV (riquadri orizzontali, niente
  testo ruotato), legge le righe in parallelo e libera i modelli dopo 90 s. `OcrHardware` dà il riscontro all'utente: stima dal processore prima,
  prova vera dopo (stessa immagine letta dai due motori). Spento e salvato, i modelli si cancellano. Su un Ryzen 7 3700X: 0,4–0,6 s per schermata
  contro 0,1 s di Windows.
- **Immagini inserite:** stanno sullo stesso livello dello sfondo, in testa a `Items` (sotto ogni annotazione). Evidenziatore, offuscamento, lente
  ed Estrai testo leggono `Surface.Composite()` (sfondo più immagini inserite), non gli altri oggetti; ruota, ritaglia e ritaglio inverso
  ne cambiano anche i pixel (`ReplaceImage`, parametro `pixels`).
- **Stili rapidi:** `Style.DefaultPresets` (di fabbrica) e `AppSettings.ToolPresets` (quelli dell'utente). Le anteprime di `PresetPanel`
  disegnano un oggetto campione col suo `Draw`: un nuovo stile o strumento compare corretto senza icone da preparare.
- **Maniglie gialle** (`Drawable.AccentHandle`): coda del fumetto, puntatore del numero di passo, centro della lente.
- **Timbri:** vettoriali in `Stamps.cs`, emoji a colori con Direct2D/DirectWrite (`Native/Direct2D.cs`, vtable COM a mano,
  fabbriche create alla prima emoji, bitmap in cache per dimensione), immagini dell'utente nella cartella `Stamps` accanto a `settings.json`.
- **Modalità portable:** se accanto all'exe c'è `settings.json`, si usa quello invece di `%APPDATA%\SnapEight`.
  Utile per le prove: con le hotkey vuote, `AskedPrintScreenKey: true` e `AutoDeleteAsked: true` il programma non tocca il sistema e non fa domande.
- **Microsoft Store (MSIX):** stesso exe dell'installer; `AppChannel.IsStore` (`Kernel32.IsPackaged`) decide il comportamento. Nel pacchetto: niente
  `UpdateChecker` (aggiorna lo Store; in Informazioni solo una riga), avvio con Windows con `StartupTask`, niente modalità portable né `ApplySetupChoice`,
  e per il tasto Stamp si apre la pagina delle Impostazioni di Windows (`Destinations.OpenWindowsSettings`) perché le scritture nel registro del
  pacchetto sono private e Windows non le vede. `StoreMigration` (in `Program.Main`, prima dell'istanza singola) propone una volta sola
  (`StoreMigrationAsked`) di disinstallare la versione di GitHub: avvia solo un `unins###.exe` dentro la `InstallLocation` registrata da Inno Setup.
  Pacchetto: `installer/msix/Build-Msix.ps1`.
- **Prove da riga di comando:** `--region`, `--scroll`, `--window`, `--activewindow`, `--fullscreen`, `--monitor N|all`, `--last`,
  `--ocr`, `--file <img>`, `--clipboard`, `--settings`, `--history`, `--exit` vengono inoltrati all'istanza attiva.
- **Storico:** clic sinistro sull'icona del tray (menu sul tasto destro). Si apre da solo dopo ogni cattura salvata nella cartella, con la cattura
  selezionata (`AppController.Capture` → `ShowHistory(path)`), al posto della notifica "Salvato"; non se tra le destinazioni c'è l'editor. Pannello senza bordo in basso a destra che compare salendo
  di 96 px mentre sfuma (`SlideLoop`: un passo per fotogramma con `DwmFlush`; finestra sempre `WS_EX_LAYERED`, mai `Opacity`; le miniature aspettano la fine)
  e si chiude perdendo il fuoco (o col pulsante "_" accanto a Impostazioni); il doppio clic sull'icona non fa nulla (`TrayDoubleClick`); lista scrollabile (owner-draw) dei file della cartella catture, al massimo 500;
  le miniature si preparano in background e restano in cache finché il pannello è aperto. La riga selezionata mostra Copia e Modifica; in basso c'è il suggerimento per importare (numero di catture e cartella nel suggerimento al passaggio del mouse). Si importano immagini trascinandole o con Ctrl+V
  (`Destinations.ImportFile`); se il fuoco va a un'altra finestra col tasto premuto, la chiusura aspetta il rilascio (può essere un trascinamento).
- **Default:** destinazioni File + Appunti, cursore escluso, cartella `Immagini\SnapEight` (`AppSettings.DefaultOutputFolder`). `AppSettings.DefaultsVersion` + `MigrateDefaults`
  aggiornano una volta le configurazioni vecchie (versione 2: le catture col nome predefinito passano da `Immagini\Screenshots` alla cartella nuova, `CaptureCleanup.MoveOldCaptures`).
- **Pulizia automatica:** `Output/CaptureCleanup.cs` manda nel Cestino (`Native/Shell32.cs`, `SHFileOperationW` con `FOF_ALLOWUNDO`) le immagini della cartella catture
  più vecchie di `AutoDeleteDays` (default 30, 0 = mai), un minuto dopo l'avvio e poi ogni 6 ore. Mai prima che l'utente abbia scelto (`AutoDeleteAsked`), mai in
  cartelle condivise (`IsSafeFolder`: Immagini, Desktop, Documenti, Download, radici, rete). La scelta: pagina dell'installer → `HKCU\Software\SnapEight\SetupAutoDeleteDays`
  (letta e cancellata da `ApplySetupChoice`); senza (aggiornamento silenzioso, portable) la chiede `AutoDeleteForm` all'avvio; poi impostazioni → Output.
  `AutoDeleteConfigured` nel registro fa saltare la pagina dell'installer a chi ha già scelto.
- **PNG modificabili:** `Editor/EditorProject.cs` mette nel PNG un chunk privato `snEd` (`Output/PngChunks.cs`, CRC a mano) con JSON compresso
  (`ProjectData` in `AppJsonContext`): sfondo senza oggetti, immagini inserite (una volta sola), oggetti con stile (`Style.ToDictionary`).
  `AppController.OpenFile` lo legge e riapre gli oggetti (`Surface.LoadItems`); file rovinati o troppo grandi si aprono come immagine normale.
  Nuovi campi di un oggetto vanno aggiunti in `ToData`/`FromData`.
- **Salvataggio dell'editor:** niente pulsante Salva. Si salva da solo 1,5 s dopo l'ultima modifica (rimandato se `Surface.IsBusy`) e alla chiusura,
  sempre in PNG (`EditorForm.EditablePath`: un JPG aperto lascia un PNG accanto). `Surface.ChangeCount` evita di perdere modifiche fatte durante il salvataggio.
- **✓ / ✗:** dopo un inserimento gli oggetti nuovi restano "in attesa" (`Surface.Pending`) finché sono selezionati; i pulsanti sopra l'angolo
  in alto a destra confermano o tolgono (`ConfirmPending`, `CancelPending`).
- **Trasparenza:** l'editor disegna una scacchiera sotto l'immagine; gli appunti hanno PNG + `CF_DIBV5` a 32 bit con alfa (`ImageWriter.BuildDibV5`,
  pixel trasparenti bianchi per le app che ignorano l'alfa).
- **PDF:** `Output/PdfWriter.cs`, scritto a mano (una pagina, RGB + `ZLibStream`); è un formato di `ImageWriter` solo in scrittura.
- **Tema (stile Windows 11):** `App/Theme.cs` ha le due palette (chiara e scura) coi grigi delle app di Windows 11 e `Theme.Current`; l'accento è quello
  di Windows (`AccentPalette` nel registro: la sfumatura chiara sullo scuro, quella scura sul chiaro; `Theme.AccentFromPalette`, `WithAccent` sceglie
  testo bianco o nero sopra l'accento). `AppSettings.Theme` è `System | Light | Dark`. `Theme.Apply` chiama `Application.SetColorMode` (controlli standard scuri)
  e imposta `ThemedRenderer` come renderer globale di barre e menu. Ogni finestra chiama `Theme.StyleWindow` (barra del titolo dello stesso colore della
  finestra) e `Theme.StyleControls` quando si crea: le finestre già aperte non cambiano tema. Niente `SystemColors`: si usano i colori di `Theme.Current`.
  Misure: angoli di 4 px per i controlli (`Theme.ControlRadius`), 8 per i pannelli; la voce selezionata ha un fondo appena più chiaro (`Palette.SelectedOn`)
  e la barretta d'accento (`Theme.AccentBar`), mai il fondo pieno d'accento, che è solo dell'azione principale. I `Button` restano controlli standard:
  `Theme.StyleButton` ne cambia solo il disegno. Niente Material 3: l'aspetto deve restare quello nativo di Windows.
- **Icone:** Material Symbols di Google (Outlined, peso 400, Apache 2.0) come tracciati SVG in `Editor/Symbols.cs`, disegnati da `Icons.Symbol`
  (`SymbolPath` legge M L H V Q T C S Z; niente archi). Nessun font né immagine da distribuire. Per un'icona nuova: copiare il tracciato del file
  `nome_48px.svg` da `github.com/google/material-design-icons` (`symbols/web/nome/materialsymbolsoutlined`); `SymbolTests` li prova tutti.
- **Editor:** barra dei comandi in alto (48 px: a sinistra cronologia, strumenti sull'immagine, "Immagine" e "Estrai testo"; a destra Copia, Salva ed esci,
  "Salva con nome" e l'azione principale "Copia ed esci"), barra delle proprietà (44 px, col nome dello strumento e "Stili rapidi" a destra) e colonna
  degli strumenti sullo strato del contenuto (`ThemedRenderer.OnLayer`).
- **Impostazioni:** `SettingsPanel` ha la navigazione a sinistra (`NavItem`), in alto nella versione `compact` dello storico, sempre su una riga sola
  (`FitNavRow`: se non ci sta passa ai nomi brevi `settings.xxxShort` e poi a voci più strette). Ogni riga è una `SettingCard` (nome e descrizione a sinistra,
  controllo a destra, o sotto se è largo), le opzioni sì/no sono `ToggleSwitch`; le pagine (`SettingsPage`) dispongono le schede a mano perché i testi vanno
  a capo. In `SettingsForm` Annulla e Salva stanno in basso a destra; Invio/Ctrl+S salvano, Esc annulla.
- **Intestazione comune** (`App/PanelHeader.cs`): titolo a sinistra e azioni a destra su una riga sola, nello storico e nelle impostazioni dentro lo storico
  (lì Annulla e Salva stanno nella riga del titolo). Pulsanti con testo: `ThemedRenderer.Primary` (pieno d'accento) o `ThemedRenderer.Standard`
  (fondo chiaro e bordo sottile). `PanelHeaderTests` controlla che stiano nei 380 px dello storico in italiano e in inglese.
- **Aggiornamenti:** `UpdateChecker` legge l'ultima release di `baleight/SnapEight` su GitHub, 20 s dopo l'avvio e al massimo una volta al giorno
  (`CheckForUpdates`, `LastUpdateCheck` in `settings.json`). Se il tag è più recente avvisa dal tray; al clic scarica `SnapEight-Setup-*.exe` e la sua
  firma `.sig` in `%LOCALAPPDATA%\SnapEight\Updates\<guid>`, verifica la firma ECDSA con `UpdateChecker.PublicKey` e solo allora lo avvia con `/SILENT`.
  Senza `.sig` valido l'aggiornamento non si installa. "Cerca aggiornamenti" nelle impostazioni (Informazioni) fa lo stesso subito, senza passare dal tray
  (`AppController.InstallUpdateAsync`, passato a `SettingsPanel` come `installUpdate`).
- **Rilascio:** `dotnet publish` → ISCC → `dotnet run --project tools/SignRelease -- sign <installer>` → `gh release create vX.Y.Z <installer> <installer>.sig`.
  La chiave privata è in `%USERPROFILE%\.snapeight\release-signing-key.pem` (mai nel repository: `*.pem` è in `.gitignore`); se si perde, serve una
  chiave nuova (`keygen`), la nuova pubblica in `PublicKey` e un'installazione a mano della versione che la contiene.
  Poi il Microsoft Store: `installer\msix\Build-Msix.ps1` con l'identità di Partner Center (versione dal csproj, pacchetto non firmato: lo firma
  Microsoft) e caricamento a mano; testi della scheda, motivazione di `runFullTrust` e note per la certificazione sono in `installer/msix/STORE.md`,
  l'informativa in `PRIVACY.md` (va aggiornata se il programma inizia a usare la rete in altri modi).
- **Sicurezza (non togliere):** DLL di sistema solo da System32 (`DefaultDllImportSearchPaths` in `Program.cs`); cartelle aperte con
  `Destinations.OpenFolder` (`%WINDIR%\explorer.exe`, mai `ShellExecute` su percorsi delle impostazioni); pipe dell'istanza singola solo per
  l'utente corrente e mai dalla rete (`SingleInstance.CreateSecurity`), messaggi ≤ 64 KB e 32 argomenti; `--file` apre solo immagini esistenti;
  in modalità portable una cartella catture di rete vale solo se scelta su questo PC (`HKCU\Software\SnapEight\TrustedOutputFolder`);
  i nomi dei file restano dentro la cartella (`Destinations.InsideFolder`); immagini ≤ 30000 px di lato e 250 milioni di pixel (`ImageWriter.CheckSize`).
- **Log:** `%LOCALAPPDATA%\SnapEight\log.txt`, con i tempi di avvio, dell'overlay e dell'OCR.
- **Publish:** non usare `EnableCompressionInSingleFile`: l'exe scende a 68 MB ma l'avvio raddoppia e la memoria privata
  passa da 29 a 121 MB.
