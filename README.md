# ScreenShootEight

Cattura schermo, annotazione e OCR per Windows 11. Gratuito, veloce e leggero: WinForms + GDI/GDI+, nessuna dipendenza NuGet.

Screen capture, annotation and OCR for Windows 11. Free, fast and lightweight.

## Funzioni

- Cattura di area, finestra, schermo intero o monitor, con hotkey globali e icona nel tray
- Editor con frecce, forme, testo, numeri di passo, timbri, evidenziatore, offuscamento, lente, ritaglio
- **Testo (OCR):** le parole riconosciute si evidenziano direttamente nell'immagine; trascina per selezionarle, Ctrl+C per copiarle (usa il motore OCR integrato in Windows, offline)
- Storico delle catture, interfaccia in italiano e inglese

Le funzioni complete sono in `SPECIFICA_TECNICA.md`.

## Compilare

Serve l'SDK .NET 10 (vedi `global.json`).

```powershell
dotnet build ScreenShootEight.slnx
dotnet test ScreenShootEight.slnx
dotnet publish src\ScreenShootEight\ScreenShootEight.csproj -c Release   # exe autonomo single-file
```

Note per chi contribuisce in `CLAUDE.md`.

## Licenza

MIT, vedi `LICENSE`.
