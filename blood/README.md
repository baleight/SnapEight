# SnapBlood (versione di prova)

SnapEight riscritto in [Blood](https://github.com/anomalyco/blood): cattura schermo, annotazione e OCR per Windows, in un programma da 1,7 MB.
È un'anteprima: la versione stabile è quella in C#, e questa la sostituirà tra qualche mese, dopo le prove su vari PC.

**[Scarica l'anteprima](https://github.com/baleight/SnapEight/releases/tag/blood-v0.1.15)** · Windows 10 (2004) o Windows 11, 64 bit.

- **Da installare:** `SnapBlood-Setup-0.1.15.exe`.
- **Senza installare:** `SnapBlood-0.1.15-portable.zip`. Estrai la cartella e avvia `SnapBlood.exe`: le impostazioni restano lì, le catture vanno in `Immagini\SnapBlood`.

Può stare accanto a SnapEight: impostazioni e cartella delle catture sono separate. I tasti rapidi predefiniti però sono gli stessi, e vanno a chi parte
per primo: cambiali in una delle due. La versione portable parte senza tasti rapidi.

Hai provato SnapBlood? Scrivi da [Issues](https://github.com/baleight/SnapEight/issues) che PC e quali monitor hai e cosa non va.
Il log è in `%LOCALAPPDATA%\SnapBlood\log.txt`.

## Differenze da SnapEight

- Mancano le parti per il Microsoft Store (pacchetto MSIX, passaggio dalla versione di GitHub) e lo spostamento delle vecchie catture.
- I menu sono quelli nativi scuri di Windows; la finestra dell'editor parte abbastanza grande da mostrare tutti gli strumenti.
- L'istanza singola usa un messaggio tra finestre (`WM_COPYDATA`) invece di una named pipe; lo storico controlla la cartella ogni secondo.
- Nello storico si trascinano file, non immagini prese direttamente dal browser.

## Ancora da provare

Aggiornamento automatico, pulizia automatica, scorrimento con la rotellina, OCR dall'icona, conto alla rovescia; trascinare, incollare ed eliminare
nello storico; più monitor con scale diverse; Windows 10.

## Compilare

Servono Blood 0.0.30, clang e le librerie di Visual Studio Build Tools e del Windows SDK. Da questa cartella:

```powershell
powershell -File tools\Build.ps1          # build\SnapBlood.exe, con icona e manifesto
blood test                                # prove (con SNAPBLOOD_MODELS anche quella di PP-OCRv5)
ISCC.exe /DSourceExe=<cartella>\build\SnapBlood.exe /DAppVersion=0.1.15 /O<uscita> installer\SnapBlood.iss
```

Le release usano tag `blood-vX.Y.Z` e vanno pubblicate come anteprima (`gh release create --prerelease --latest=false`): SnapEight legge `releases/latest` e
si aspetta il suo installer. L'aggiornamento automatico si installa solo se accanto all'installer c'è la firma `.sig`.

## Confronto con SnapEight

`tools/confronto` contiene le prove: `CompareTests.cs` va nei test di SnapEight e scrive i file di riferimento nella cartella indicata da `SNAPCMP`
(con le sottocartelle `in`, `out`, `frames`, `ocr`, `back`, `again`); poi `blood test --release -k "compare with the original"` li rifà con SnapBlood e
`cmp.py` li confronta pixel per pixel. `bench.py` misura tempi e memoria, `clip.py` prova gli appunti in una window station separata.
Gli script si aspettano le due app in `~/blood-setup/cmp`.
