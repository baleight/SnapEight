# Specifica tecnica – SnapEight

Strumento di cattura schermo per Windows, più leggero e veloce di Greenshot e Screenpresso.

Questo documento elenca tutte le funzionalità dei due progetti presenti nella cartella e indica quali portare nel nuovo programma, e in che ordine.

---

## 0. Cosa contengono davvero i due progetti

| Cartella | Contenuto reale |
|---|---|
| `greenshot-main` | Sorgente completo di **Greenshot 1.4 "vNext"** (C#, .NET Framework 4.8, GPLv3): applicazione, editor, 13 plugin, server MCP, estensione browser, CLI e proxy nativi in C, test, installer. |
| `Screenpresso-Pro-main` | **Non contiene codice di Screenpresso.** Ci sono gli script di build e installer di Greenshot (chocolatey, portable, build-runner), un README promozionale con le funzioni di Screenpresso, due screenshot dell'editor e un `index.html` **malevolo** (vedi sotto). |

### ⚠️ Avviso di sicurezza

`Screenpresso-Pro-main\index.html` è un loader offuscato. Ricompone da Base64 e da esadecimale l'URL `https://laterploat.com/garle.kosin`, scarica quel file e lo **esegue come JavaScript** nella pagina. La pagina è dichiarata in russo e non ha contenuto visibile. È lo schema tipico dei repository GitHub "Pro/Crack" usati per distribuire malware.

- **Non aprire quel file nel browser** e non pubblicare la cartella come sito.
- Il resto della cartella (script `.ps1`, `.nsh`, chocolatey) è materiale originale di Greenshot e non contiene nulla di anomalo.
- In `greenshot-main` non risulta codice offuscato né esecuzione di script remoti. Gli unici download a runtime sono la DLL di SkiaSharp (plugin GreenBoard) e onnxruntime con i modelli OCR (plugin RapidOcr). Entrambi sono verificati con SHA-256 e partono solo dopo il consenso dell'utente.

Le funzioni di Screenpresso descritte qui vengono dal README e dagli screenshot, non dal codice.

---

## 1. Obiettivi del nuovo programma

1. **Veloce:** dalla pressione del tasto all'overlay di selezione in meno di 150 ms; avvio a freddo in meno di 1 s.
2. **Semplice:** un solo eseguibile, niente plugin dinamici, niente motore "recipe", niente IPC multi-processo.
3. **Leggero:** meno di 60 MB di RAM a riposo nel tray.
4. **Funzioni utili:** si tengono le funzioni dei due prodotti che servono nell'uso quotidiano, cioè catturare, annotare, salvare o copiare e fare OCR.

### Stack consigliato

| Aspetto | Scelta | Motivo |
|---|---|---|
| Runtime | .NET 8/10, `net8.0-windows` | Avvio più rapido di .NET Framework 4.8, single-file e ReadyToRun |
| UI | **WinForms**, sia per l'overlay sia per l'editor | Una sola tecnologia. Greenshot mescola WPF e WinForms, con costi di avvio e di memoria. |
| Grafica | GDI+ (`System.Drawing`) | Sufficiente; l'editor di Greenshot è già GDI+ |
| Configurazione | Un file JSON (`settings.json`) con `System.Text.Json` | Più semplice di Dapplo.Ini con i suoi tre livelli e le policy |
| Log | File di testo semplice, oppure Serilog con un solo sink | Al posto di log4net |
| Distribuzione | Exe self-contained single-file, x64, modalità portable se accanto all'exe c'è `settings.json` | |

---

## 2. Inventario completo delle funzionalità

Legenda della priorità per il nuovo programma:
- **P0** = MVP, da avere subito.
- **P1** = seconda versione.
- **P2** = opzionale o futuro.
- **✗** = escluso.

Fonte: **G** = Greenshot (codice), **S** = Screenpresso (README e screenshot).

### 2.1 Modalità di cattura

| Funzione | Fonte | Come la fa Greenshot | Priorità |
|---|---|---|---|
| Cattura regione interattiva | G, S | Overlay su schermo "congelato" (screenshot di tutti i monitor preso prima di mostrare l'overlay) | **P0** |
| Cattura ultima regione | G | Riusa `LastCapturedRegion` | **P0** |
| Cattura finestra (clic sulla finestra evidenziata) | G, S | `EnumWindows` in ordine Z, scende nelle finestre figlie fino alla più interna sotto il cursore, Tab per scorrerle | **P0** |
| Cattura finestra attiva (senza interazione) | G | Finestra in primo piano, bounds da `DwmGetWindowAttribute(DWMWA_EXTENDED_FRAME_BOUNDS)` | **P0** |
| Schermo intero: monitor sotto il mouse, tutti i monitor, monitor N | G | `ScreenCaptureMode` Auto / FullScreen / Fixed | **P0** |
| Cattura di una regione con rettangolo fisso da riga di comando | S (`--rect 'x;y;w;h'`) | – | P1 |
| Regione di dimensione fissa (640x480, 1280x720, 1920x1080…) con ancora | G (tasto `F`) | Elenco `FixedCaptureSizes` | P1 |
| Cattura testo (OCR) direttamente dalla selezione | G (tasto `T`), S | Windows OCR (`Windows.Media.Ocr`) | P1 |
| Apri immagine da appunti nell'editor | G | – | P1 |
| Apri file immagine o progetto nell'editor | G | – | **P0** |
| Cattura con scorrimento (scrolling capture) | S | Non presente in Greenshot | P2 |
| Registrazione video MP4 (area, audio, webcam, ritaglio e velocità) | S; Greenshot ha un abbozzo WGC in `Greenshot.Base\Video` | – | P2 |
| Cattura da webcam o capture card | G (solo beta) | – | ✗ |
| Cattura del browser tramite estensione e native messaging | G | – | ✗ |

#### Dettagli tecnici della cattura

**Backend**
- Principale: **GDI** con `CreateCompatibleDC` + `CreateDIBSection` + `BitBlt(SRCCOPY | CAPTUREBLT)` dal DC del desktop. È velocissimo ed è sufficiente.
- Opzionale (P2): **Windows.Graphics.Capture**, utile per catturare una finestra coperta da altre e per l'HDR. Greenshot lo usa per primo e ricade su GDI se fallisce.
- `PrintWindow` non serve.

**Multi-monitor:** cattura il rettangolo virtuale di tutti gli schermi. Le zone fuori dai monitor restano trasparenti (ARGB 32bpp).

**DPI:** manifest **PerMonitorV2**. Tutte le coordinate sono in pixel fisici.

**Cursore:** con `GetCursorInfo` + `GetIconInfo` si salva il cursore a parte (immagine e hotspot), così l'editor lo mostra come oggetto spostabile o eliminabile.
- Impostazione `CaptureMousePointer` (default sì).
- Tasto `M` nell'overlay per attivarlo o disattivarlo per una sola cattura.

**Ritardo:** `CaptureDelayMs` (default 0) con finestra di conto alla rovescia annullabile se il ritardo è di 1 s o più.

**Suono:** suono "fotocamera" opzionale (`PlayCameraSound`, default no).

**Pulizia del titolo finestra:** regex configurabili che tolgono, per esempio, `" - Google Chrome"` dal titolo usato nel nome file.

### 2.2 Overlay di selezione

Riferimenti: `CaptureWindow.xaml.cs` in Greenshot e `docs\vNext\capture-user-guide.md`.

**P0**
- Schermo congelato a tutto monitor, con oscuramento leggero fuori dalla selezione.
- Mirino (crosshair) a tutto schermo con le coordinate X,Y finché non si inizia a trascinare.
- **Lente d'ingrandimento (zoomer)** accanto al cursore: circa 1/5 del lato corto del monitor, griglia sui pixel, croce centrale e colore del pixel. Tasto `Z` per mostrarla o nasconderla.
- Etichetta con la dimensione L×A della selezione.
- Snap automatico alla finestra sotto il mouse (evidenziata con un bordo). Il clic semplice cattura la finestra; il trascinamento cattura una regione.

**Tasti (P0)**

| Tasto | Azione |
|---|---|
| `Esc` | Annulla |
| `Spazio` | Passa da regione a finestra e viceversa |
| `Invio` | Conferma |
| Frecce | Sposta di 1 px (`Ctrl` per 10 px) |
| `Shift` | Blocca l'asse |
| `Tab` / `Shift+Tab` | Finestra successiva / precedente |
| `M` | Cursore sì / no |

**Tasti (P1)**

| Tasto | Azione |
|---|---|
| `F` | Dimensione fissa |
| `T` | OCR |
| `F1` | Pannello con l'aiuto sui tasti |
| `L` | Schermo live invece che congelato |

**Ricorda:** l'ultima regione e le ultime 5 aree catturate.

**Ottimizzazione RDP:** in una sessione remota niente animazioni e niente mirino.

### 2.3 Hotkey, tray e avvio

| Funzione | Dettaglio | Priorità |
|---|---|---|
| Hotkey globali | Regione `Stamp`, Finestra `Alt+Stamp`, Schermo intero `Ctrl+Stamp`, Ultima regione `Shift+Stamp`, tutte configurabili | **P0** |
| Meccanismo hotkey | Greenshot usa un hook di tastiera di basso livello (`WH_KEYBOARD_LL`, accordi multipli). Per il clone basta **`RegisterHotKey`**, più semplice e senza costo su ogni tasto. Il PrintScreen va gestito disattivando l'opzione di Windows 11 "Usa Stamp per aprire lo Strumento di cattura" (`HKCU\Control Panel\Keyboard\PrintScreenKeyForSnippingEnabled=0`); il programma deve proporlo. | **P0** |
| Icona tray | Clic sinistro: storico catture (§2.7). Tasto destro, menu: Cattura regione / ultima regione / finestra / schermo intero (sottomenu per monitor) / finestra dall'elenco · Apri file · Apri dagli appunti · Apri cartella catture · Impostazioni · Info · Esci | **P0** |
| Clic e doppio clic sul tray | Clic apre lo storico; doppio clic non fa nulla (configurabile: cartella catture, cattura regione, impostazioni) | **P0** |
| Avvio con Windows | `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` con l'argomento `--autostart` | **P0** |
| Istanza singola | Mutex con nome. La seconda istanza passa i propri argomenti alla prima, per esempio con `WM_COPYDATA` o con una named pipe minimale. | **P0** |
| Riga di comando | `app.exe --region`, `--window`, `--fullscreen [--monitor N]`, `--rect x;y;w;h`, `--out <file>`, `--clipboard`, `--file <img>` (ispirata alla CLI di Screenpresso e a `greenshot-cli`) | P1 |
| Notifiche | Toast di Windows o balloon del tray: "Salvato in …" con miniatura; il clic apre il file o la cartella | P1 |
| Controllo aggiornamenti | Feed JSON ogni N giorni | P2 |

### 2.4 Destinazioni (dove finisce la cattura)

| Destinazione | Dettaglio | Priorità |
|---|---|---|
| **Editor** | Apre l'immagine nell'editor | **P0** |
| **Salva su file** (senza dialogo) | Cartella e modello di nome dalle impostazioni | **P0** |
| **Salva con nome** | Dialogo standard | **P0** |
| **Appunti** | Formati **PNG + DIBV5 con trasparenza** (Windows ne ricava DIB e bitmap per le app vecchie), per la compatibilità con Office e con il browser. Opzione per copiare il percorso del file dopo il salvataggio. | **P0** |
| **Picker** | Menu a comparsa dopo la cattura con tutte le destinazioni, ognuna con una lettera di scelta rapida. | **P0** |
| Stampa | Opzioni: adatta, centra, ruota, scala di grigi | P1 |
| Email (MAPI) | `MAPISendMail` con allegato | P2 |
| Condivisione Windows | Share UI | P2 |
| OCR verso gli appunti | Windows OCR | P1 |
| Visualizzatore "pin" | Finestra sempre in primo piano con la cattura | P2 |
| PDF | Formato di salvataggio (§2.5): una pagina grande quanto l'immagine, scritta a mano in `PdfWriter` (RGB + zlib, senza perdita). Documenti da più immagini: vedi §2.7. | **Fatto** |
| Comando esterno | Lancia un programma con il file come argomento | P2 |
| Office, Jira/Confluence, Box, Dropbox, upload personalizzato, ricerca immagine, Publish cloud | Plugin di Greenshot e pulsante "Publier" di Screenpresso | ✗ |

È possibile impostare più destinazioni insieme. **Default: File + Appunti** (la cattura finisce nella cartella dello storico ed è subito incollabile). Le configurazioni vecchie con solo Picker passano una volta a File + Appunti (`AppSettings.MigrateDefaults`).

### 2.5 Output: formati, nomi file, qualità

**Formati di salvataggio**
- PNG (default), JPG, BMP, GIF, TIFF, PDF: **P0**. Il PDF si scrive soltanto: non si riapre e non compare nello storico.
- WebP, ICO: P2.

**Formato progetto** (immagine + oggetti modificabili): **P1**.
- Greenshot usa `.greenshot`: PNG + blob BinaryFormatter + lunghezza + marcatore `"GreenshotXX.YY"` in coda.
- Nel clone **non usare BinaryFormatter**, che è insicuro e deprecato. Usare un file ZIP con `image.png` + `objects.json`, oppure un PNG con un chunk `iTXt` che contiene il JSON degli oggetti, così il file si apre anche come PNG normale.

**Qualità e colori**
- Qualità JPEG 80 (default), richiesta della qualità a ogni salvataggio opzionale.
- Compressione PNG; palette a 8 bit automatica se i colori sono 256 o meno.
- Riduzione a 256 colori: P2.

**Cartella:** default `%USERPROFILE%\Pictures\SnapEight` (solo di SnapEight: in `Screenshots` salva anche Windows).

**Modello del nome file**, default `{yyyy}-{MM}-{dd}_{HH}{mm}{ss}_{title}`, con queste variabili:
- `{yyyy} {MM} {dd} {HH} {mm} {ss}`
- `{title}`: titolo della finestra, ripulito
- `{process}`
- `{num:000}`: contatore incrementale
- `{user}`, `{machine}`
- `{w}`, `{h}`
- Un `\` nel modello crea una sottocartella.

Il motore di Greenshot (`${payload.time:...}`, funzioni, contatori con scope) è sovradimensionato per questo uso.

**Sanificazione:** i caratteri `\/:*?"<>|` diventano `_`; massimo 80 caratteri.

**Se il file esiste:** sovrascrivi, chiedi oppure aggiungi un numero (`nome (2).png`).

### 2.6 Editor di immagini

Funzioni unite di Greenshot (`Greenshot.Editor`) e di Screenpresso (screenshot in `Screenpresso-Pro-main\tools`).

#### 2.6.1 Architettura (modello Greenshot, semplificato)

- **Superficie (Surface):** un controllo personalizzato con l'immagine di sfondo, la lista ordinata degli oggetti (z-order), la selezione, lo strumento corrente, lo zoom e lo stato "modificato".
- **Oggetto disegnabile (Drawable):** classe base con Bounds, `Draw(Graphics, RenderMode Edit|Export)`, `HitTest`, maniglie (8 di ridimensionamento; 2 estremi per linee e frecce; punta del fumetto) e proprietà.
- **Proprietà:** dizionario tipizzato per oggetto: colore linea, riempimento, spessore, ombra, font, dimensione, grassetto, corsivo, allineamento, punte freccia, raggio blur, dimensione pixel, fattore di ingrandimento.
  - La barra delle proprietà mostra solo i controlli che gli oggetti selezionati hanno in comune; la modifica si applica a tutti.
  - **Ultimi valori usati, per ciascuno strumento**, salvati nelle impostazioni.
- **Undo e redo:** pattern Command o Memento con due stack.
  - Le modifiche consecutive dello stesso tipo, come spostamenti e cambi di proprietà, si uniscono in un solo passo.
  - Le operazioni distruttive sull'immagine (ritaglio, ridimensionamento, effetti) salvano una copia della bitmap; limite di memoria di circa 256 MB, poi si eliminano i passi più vecchi.
- **Rendering:**
  - Disegno diretto con `ScaleTransform`. Se ci sono filtri (blur o pixelate) o lo zoom è oltre il 100%, si usa un buffer fuori schermo.
  - Zoom oltre il 100% in nearest-neighbour; zoom sotto il 100% con interpolazione morbida.
  - L'esportazione usa `RenderMode.Export`, cioè senza maniglie.

#### 2.6.2 Strumenti di disegno

| Strumento | Tasto | Proprietà e default | Fonte | Priorità |
|---|---|---|---|---|
| Selezione | `Esc` | Clic, `Shift`+clic, rettangolo di selezione | G, S | **P0** |
| Rettangolo | `R` | Linea rossa da 2 px, riempimento trasparente, ombra | G, S | **P0** |
| Ellisse | `E` | Come il rettangolo | G, S | **P0** |
| Linea | `L` | Rossa da 2 px; snap a 15° con `Shift` | G, S | **P0** |
| Freccia | `A` | Rossa da 2 px; punte: fine / inizio / entrambe / nessuna | G, S | **P0** |
| Mano libera | `F` | Rossa da 3 px, smussata con curve di Bézier | G, S | **P0** |
| Testo | `T` | Font sans-serif 11, colore, grassetto, corsivo, allineamento orizzontale e verticale, bordo opzionale. Modifica in una TextBox sovrapposta; `Invio` o `Esc` chiude, `Shift+Invio` va a capo, doppio clic per rimodificare. | G, S | **P0** |
| Fumetto (speech bubble / callout) | `S` | Rettangolo arrotondato con coda trascinabile; bordo blu, sfondo bianco, testo in grassetto 20 | G, S | **P0** |
| Numero di passo (step counter) | `I` | Cerchio da 30 px rosso scuro con numero bianco. Si rinumera da solo quando se ne elimina uno; valore iniziale configurabile. | G, S | **P0** |
| Evidenziatore testo | `H` | Giallo in modalità "multiply" | G, S | **P0** |
| Offusca: pixelate / blur | `O` | Pixel 5 (minimo 2) / raggio blur 6 | G, S | **P0** |
| Evidenzia area | (modalità di `H`) | Fuori dall'area: scurimento + blur | G | P1 |
| Scala di grigi fuori dall'area | (modalità di `H`) | | G | P2 |
| Lente d'ingrandimento sull'immagine | `G` | Cerchio collegato con un cono alla zona ingrandita (maniglia gialla); fattore 2–8. Ingrandisce solo lo sfondo. | G, S | ✓ |
| Immagine inserita (incolla, trascina o pulsante "Immagine") | – | Dimensione originale, "Ripristina dimensione" | G, S | P1 |
| Cursore catturato come oggetto | – | | G | P1 |
| Timbri | `M` | Selettore con dimensione (50–300%), recenti, icone vettoriali (classici, frecce, mouse, timbri di testo), emoji a colori (Direct2D/DirectWrite), "I miei timbri" (cartella `Stamps` accanto alle impostazioni). Proporzioni bloccate. | G, S | ✓ |
| Parentesi graffa `}` | `B` | Verticale o orizzontale secondo il rettangolo; "Capovolgi" nel menu contestuale | S | ✓ |
| Poligono / spezzata | `P` | Un clic per vertice; doppio clic, `Invio`, `Esc` o clic destro per finire; `Shift` a 15°. Con riempimento è un poligono chiuso. | S | ✓ |

**Varianti grafiche:** freccia classica, affusolata o a blocco; angoli arrotondati per rettangolo e testo; effetti del testo (contorno, ombra,
alone) con un colore di contorno; fumetto arrotondato, rettangolare, ovale o etichetta senza coda; numero di passo a cerchio, quadrato,
segnaposto o solo numero, con numeri o lettere e un puntatore facoltativo (maniglia gialla).

**Stili rapidi** (ispirati a Screenpresso): ogni strumento ha un pannello di stili pronti con anteprime disegnate dal codice degli oggetti.
Si apre con un secondo clic sullo strumento attivo o con il clic destro; `+` salva lo stile corrente, × elimina, "Ripristina predefiniti".
I tasti `1`–`9` applicano lo stile allo strumento o agli oggetti selezionati (annullabile). Salvati in `ToolPresets`.
| QR code o codice a barre (lettura e inserimento) | – | Plugin Zxing | G | ✗ |
| Oscura testo tramite OCR e regex | – | Solo beta | G | P2 |

**Ombra:** 5 passi spostati di 1 px ciascuno, con alpha da 100 a 20 (come Greenshot).

**Comportamento comune degli strumenti**
- Un oggetto più piccolo di 5×5 diventa 25×25.
- Dopo il disegno l'oggetto resta selezionato.
- `Invio` disegna l'oggetto corrente a 160×80 al centro della vista.
- Con `Shift` il ridimensionamento mantiene le proporzioni; con `Ctrl` ridimensiona dal centro.

#### 2.6.3 Operazioni sull'immagine

| Operazione | Dettaglio | Priorità |
|---|---|---|
| **Ritaglia** (`C`) | Rettangolo + conferma con `Invio` o ✓, annulla con `Esc` o ✗. Gli oggetti completamente fuori vengono rimossi. | **P0** |
| Ritaglio automatico | Toglie i bordi di colore uniforme (tolleranza `AutoCropDifference`) | P1 |
| **Taglia fuori** (cut-out) verticale o orizzontale | Rimuove una fascia e unisce le due parti, con segno di taglio opzionale (linea, zigzag, onda, strappo). È il "Réduire" di Screenpresso. | P1 |
| **Ridimensiona** (`Z`) | L×A con proporzioni bloccate | **P0** |
| **Ruota** 90° orario o antiorario (`Ctrl+.` / `Ctrl+,`) | Gli oggetti ruotano insieme all'immagine | **P0** |
| **Bordo** (`Ctrl+B`) | Spessore da 1 a 100 (default 2), colore | **P0** |
| Ombra esterna (`Ctrl+Q`) | Intensità, dimensione, offset | P1 |
| Bordo strappato (`Ctrl+T`) | Altezza e passo dei denti, lati da applicare | P1 |
| Scala di grigi (`Ctrl+G`), Inverti (`Ctrl+I`) | | P1 |
| Allarga o riduci la tela (`Ctrl+Shift++` / `Ctrl+Shift+−`) | +25 px per lato / ritaglio automatico. È la "Zone de travail" di Screenpresso. | P1 |
| Rimuovi trasparenza | Con colore di sfondo | P2 |
| Cambia l'immagine principale mantenendo gli oggetti | Funzione di Screenpresso ("Change main image") | P2 |
| Nuova immagine vuota | 500×500 bianca | P2 |

#### 2.6.4 Interfaccia dell'editor

**Barra superiore** (stile Screenpresso: grandi pulsanti con etichetta):
- **Copia ed esci** ("Valider"; azione predefinita, `Ctrl+Invio`)
- Salvataggio automatico in PNG modificabile (gli oggetti restano modificabili riaprendo il file; `Ctrl+S` salva subito) / Salva con nome (`Ctrl+Shift+S`) / Salva ed esci
- ✓ / ✗ in alto a destra dell'oggetto appena inserito: conferma o toglie
- Stampa (`Ctrl+P`)
- Copia immagine (`Ctrl+Shift+C`)
- Annulla / Ripeti
- Ritaglia, Taglia fuori, Ridimensiona, Tela, Bordo
- Menu "Effetti"

**Barra strumenti verticale a sinistra:** gli strumenti di 2.6.2, con l'icona del numero di passo che mostra il prossimo numero.

**Barra proprietà** contestuale: colore linea, colore riempimento (selettore con i colori recenti e contagocce), spessore, font, dimensione, B/I, allineamento, ombra, punte freccia, raggio o pixel, numero iniziale.

**Barra di stato:** dimensioni dell'immagine e messaggio "Salvato in …" (un clic offre "Copia percorso" o "Apri cartella"). Slider di zoom stile Screenpresso.

**Zoom**
- Livelli 25 / 50 / 66 / 75 / 100 / 200 / 300 / 400 / 600 %.
- `Ctrl`+rotella, `Ctrl+0` = 100%, `Ctrl+9` = adatta alla finestra.
- La finestra si dimensiona sull'immagine (minimo 650×530).

**Menu contestuale di un oggetto**
- Porta in primo piano / avanti / indietro / in fondo (`Home` / `PgSu` / `PgGiù` / `Fine`).
- Duplica (`Ctrl+D`, +10 px), Copia, Taglia, Elimina.
- Copia stile / Applica stile.
- Allinea al bordo della tela.
- Ripristina dimensione.
- Opzioni di disegno.

**Tastiera sulla selezione**
- Frecce: sposta di 1 px (`Shift` per 10 px).
- `Ctrl`+frecce: ridimensiona.
- `Tab`: oggetto successivo.
- `Ctrl+A`: seleziona tutto. `Canc`: elimina.
- Colori rapidi (P2): `Ctrl+0…9` per il riempimento, `Ctrl+Shift+0…9` per la linea.

**Appunti e drag & drop.** Incolla in quest'ordine di priorità:
1. Oggetti dell'editor, con un formato appunti personalizzato in JSON.
2. Immagini o file, che diventano oggetti immagine.
3. Testo semplice, che diventa un oggetto testo.

Si possono trascinare file nell'editor.

**Più catture:** schede nella stessa finestra (`Ctrl+W` chiude, `Ctrl+Tab` passa alla successiva). P1.

**Chiusura con modifiche non salvate:** Salva / Non salvare / Annulla; oppure una lista con "Salva tutto" se le schede sono più di una.

### 2.7 Area di lavoro (galleria) – stile Screenpresso

| Funzione | Dettaglio | Priorità |
|---|---|---|
| Galleria delle ultime catture | Finestra o pannello con le miniature delle catture nella cartella di output, ordinate per data. Doppio clic apre l'editor; trascinamento verso altre app (Outlook, Teams, Word); clic destro per copia, elimina, rinomina, apri cartella. Si aggiungono immagini trascinandole sul pannello (file, immagini dal browser) o con Ctrl+V: i file si copiano col loro nome, le immagini si salvano come una cattura. | P1 |
| Apri l'ultima cattura nell'editor | Voce del tray | P1 |
| Generatore di documenti | Si selezionano N catture, si aggiungono titolo e didascalia per ognuna, poi si esporta in HTML (semplice) o PDF. Il DOCX richiede librerie esterne. | P2 |

### 2.8 OCR

| Funzione | Dettaglio | Priorità |
|---|---|---|
| OCR della selezione verso gli appunti | **Windows.Media.Ocr** (WinRT, integrato in Windows 10/11, offline, senza dipendenze). Lingua configurabile. | P1 |
| OCR dell'immagine aperta nell'editor | Mostra il testo in un pannello per revisionarlo e copiarlo (consiglio del README di Screenpresso: confrontare sempre il testo con l'originale) | P1 |
| Motore OCR alternativo (RapidOcr con ONNX) | Plugin di Greenshot | ✗ |

### 2.9 Impostazioni

Una finestra con poche schede. In Greenshot ce ne sono 10, più le policy di sistema.

| Scheda | Opzioni |
|---|---|
| Generale | Lingua, avvio con Windows, tema chiaro o scuro, controllo aggiornamenti |
| Cattura | Includi il cursore (spento di default), ritardo, suono, schermo congelato o live, lente sì o no, opacità della lente |
| Hotkey | 4 o 5 campi per catturare le combinazioni di tasti, con verifica dei conflitti |
| Output | Destinazioni predefinite, cartella, modello del nome, formato, qualità JPEG, comportamento se il file esiste, copia il percorso negli appunti |
| Editor | Apri a dimensione dell'immagine, schede o finestre, colori e spessori predefiniti |

**File di configurazione**
- `%APPDATA%\SnapEight\settings.json`; per la versione portable, accanto all'exe.
- Facoltativo (P2), per l'uso in azienda: `settings.defaults.json` (valori iniziali) e `settings.fixed.json` (valori bloccati), come i tre livelli INI di Greenshot.

**Localizzazione:** file JSON o `.resx` per lingua (`it`, `en`). Greenshot usa INI `greenshot.<lingua>.ini` con circa 1500 chiavi in 40 lingue; per il clone bastano italiano e inglese.

### 2.10 Varie

| Funzione | Fonte | Priorità |
|---|---|---|
| Log su file con rotazione (1 MB × 3) in `%LOCALAPPDATA%` | G | **P0** |
| Gestore globale delle eccezioni con una finestra "Segnala errore" | G | P1 |
| Finestra di benvenuto al primo avvio, con la proposta di prendere il tasto Stamp | G | P1 |
| Metadati EXIF (data di cattura) | G | P2 |
| Installer (Inno Setup) e zip portable | G | P1 |
| Server MCP per gli strumenti AI, motore "recipe" con editor a nodi, GreenBoard (disegno live sullo schermo), Collage, Stamps, plugin cloud e Office, estensione browser, criteri di gruppo (policy) ADMX | G | ✗ |

---

## 3. Architettura proposta

```
SnapEight/
├─ src/SnapEight/              (un solo progetto WinForms, net8.0-windows)
│  ├─ Program.cs                      Main: mutex istanza singola, argomenti, avvio tray
│  ├─ App/
│  │  ├─ TrayApp.cs                   NotifyIcon + ContextMenuStrip
│  │  ├─ HotkeyService.cs             RegisterHotKey su una finestra nascosta (NativeWindow)
│  │  ├─ SingleInstance.cs            Mutex + WM_COPYDATA verso l'istanza attiva
│  │  └─ CommandLine.cs               --region --window --fullscreen --rect --out --clipboard --file
│  ├─ Capture/
│  │  ├─ ScreenGrabber.cs             BitBlt GDI, multi-monitor, PerMonitorV2
│  │  ├─ CursorGrabber.cs             GetCursorInfo/GetIconInfo
│  │  ├─ WindowFinder.cs              EnumWindows + figli, DWM extended frame bounds
│  │  ├─ CaptureResult.cs             Bitmap + cursore + titolo + processo + data
│  │  └─ Overlay/
│  │     ├─ SelectionOverlay.cs       Form senza bordi a tutto schermo virtuale, doppio buffer
│  │     ├─ Magnifier.cs
│  │     └─ OverlayKeys.cs
│  ├─ Output/
│  │  ├─ IDestination.cs              Name, Shortcut, Task<ExportResult> ExportAsync(CaptureResult/Bitmap)
│  │  ├─ FileDestination.cs, SaveAsDestination.cs, ClipboardDestination.cs,
│  │  │  PrinterDestination.cs, EditorDestination.cs, PickerDestination.cs, OcrDestination.cs
│  │  ├─ FileNameTemplate.cs          {yyyy}{MM}{title}{num}…
│  │  └─ ImageWriter.cs               PNG/JPG/BMP/GIF/TIFF + qualità
│  ├─ Editor/
│  │  ├─ EditorForm.cs                Barre, schede, zoom, stato
│  │  ├─ Surface.cs                   Rendering, input mouse e tastiera, selezione
│  │  ├─ Drawables/                   Rect, Ellipse, Line, Arrow, Freehand, Text, Bubble,
│  │  │                               StepLabel, Highlight, Obfuscate, Image, Cursor
│  │  ├─ Filters/                     Pixelate, Blur, Highlight, Brightness, Magnifier
│  │  ├─ Effects/                     Crop, CutOut, Resize, Rotate, Border, Shadow, TornEdge, Grayscale, Invert
│  │  ├─ History/                     UndoStack, comandi (Add, Delete, Move/Resize, ChangeProp, ReplaceBitmap)
│  │  └─ ProjectFile.cs               Salvataggio e caricamento .sse (zip: image.png + objects.json)
│  ├─ Ocr/WindowsOcr.cs               Windows.Media.Ocr
│  ├─ Gallery/GalleryForm.cs          (P1)
│  ├─ Settings/
│  │  ├─ AppSettings.cs               POCO + caricamento e salvataggio JSON
│  │  └─ SettingsForm.cs
│  └─ Localization/ (it.json, en.json)
└─ tests/SnapEight.Tests/      xUnit: modello nomi file, undo/redo, serializzazione progetto, crop
```

### Flusso di una cattura

```
Hotkey o voce del tray
  → ScreenGrabber cattura TUTTI i monitor (bitmap congelata) + cursore + elenco finestre (snapshot)
  → SelectionOverlay mostra la bitmap e l'utente sceglie una regione o una finestra (oppure nessun overlay per schermo intero o finestra attiva)
  → ritaglio della bitmap congelata (nessuna seconda cattura: istantaneo)
  → CaptureResult
  → destinazioni configurate (Editor / File / Appunti / Picker …), eseguite in sequenza
  → notifica con l'esito
```

### Interventi per le prestazioni

- **Pre-riscaldamento:** all'avvio, in background, creare una volta (nascosti) l'overlay e l'editor, così JIT e handle GDI sono già pronti. Greenshot fa lo stesso con `PrewarmCapture` e `PrewarmEditor`.
- **Compilazione:** ReadyToRun + TieredPGO; niente WPF.
- **Overlay:** un solo form sullo schermo virtuale con `DoubleBuffered`. Ridisegnare solo i rettangoli invalidati (vecchia selezione ∪ nuova selezione ∪ area della lente).
- **Elenco finestre:** costruirlo una sola volta all'apertura dell'overlay, non a ogni movimento del mouse.
- **Lavoro in background:** salvataggio su file e codifica PNG in un task; la copia negli appunti sul thread UI (STA).
- **Memoria:** rilasciare le bitmap grandi (`Dispose`) non appena si chiude l'overlay.

---

## 4. Piano di sviluppo

| Fase | Contenuto |
|---|---|
| **1 – MVP** | Tray, hotkey, istanza singola, cattura regione / finestra / schermo intero / ultima regione con overlay e lente, destinazioni File, Salva con nome, Appunti, Picker ed Editor. Editor con selezione, rettangolo, ellisse, linea, freccia, mano libera, testo, fumetto, numero di passo, evidenziatore, pixelate/blur, ritaglio, ridimensiona, ruota, bordo, undo/redo, zoom, Copia ed esci. Impostazioni JSON e log. |
| **2** | OCR, dimensioni fisse, ritardo, riga di comando, stampa, notifiche toast, file progetto `.sse`, schede nell'editor, taglia fuori, ombra, bordo strappato, ritaglio automatico, galleria, installer e versione portable. |
| **3** | Cattura a scorrimento, registrazione video MP4, generatore di documenti (HTML/PDF), Windows.Graphics.Capture, emoji, impostazioni aziendali bloccate (`fixed`). |

---

## 5. Riferimenti nel codice di Greenshot (da consultare durante lo sviluppo)

Riferimenti per capire il funzionamento, non da copiare. Greenshot è GPLv3: se si copia codice, anche il nuovo programma deve essere GPLv3.

| Argomento | File |
|---|---|
| Cattura GDI e multi-monitor | `greenshot-main\src\Greenshot.Base\Capturing\GdiCaptureBackend.cs`, `Core\WindowCapture.cs` |
| Windows.Graphics.Capture | `greenshot-main\src\Greenshot.Base\Native\WindowsGraphicsCaptureInterop.cs` |
| Rilevamento finestre | `greenshot-main\src\Greenshot.Base\Core\WindowHelper.cs` |
| Overlay e lente | `greenshot-main\src\Greenshot\Capturing\Views\CaptureWindow.xaml.cs`, `Capturing\Tools\*`, `docs\vNext\capture-user-guide.md` |
| Hotkey | `greenshot-main\src\Greenshot.Base\Core\HotkeyManager.cs` |
| Tray | `greenshot-main\src\Greenshot\Shell\TrayIcon.cs`, `TrayMenu.cs` |
| Appunti (PNG + DIB) | `greenshot-main\src\Greenshot.Base\Core\ClipboardHelper.cs` |
| Nomi file | `greenshot-main\src\Greenshot.Base\Expressions\*`, `docs\vNext\variables.md` |
| Editor: superficie | `greenshot-main\src\Greenshot.Editor\Drawing\Surface.cs` |
| Editor: oggetti | `greenshot-main\src\Greenshot.Editor\Drawing\*Container.cs` |
| Editor: proprietà | `greenshot-main\src\Greenshot.Editor\Drawing\Fields\FieldAggregator.cs`, `FieldType.cs` |
| Editor: undo | `greenshot-main\src\Greenshot.Editor\Memento\*.cs` |
| Editor: filtri | `greenshot-main\src\Greenshot.Editor\Drawing\Filters\*.cs` |
| Effetti | `greenshot-main\src\Greenshot.Base\Effects\*Effect.cs` |
| Tasti dell'editor | `greenshot-main\src\Greenshot.Editor\Forms\ImageEditorForm.cs` (circa righe 2220–2650) |
| Scrittore PDF minimale | `greenshot-main\src\Greenshot.Plugin.Pdf\PdfDocumentWriter.cs` |
| OCR Windows | `greenshot-main\src\Greenshot\Native\Win10OcrProvider.cs` |
