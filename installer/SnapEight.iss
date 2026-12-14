; Installer di SnapEight (Inno Setup 6). Solo italiano.
;
; Uso (da PowerShell, nella radice del repository):
;   dotnet publish src\SnapEight\SnapEight.csproj -c Release -o <cartella>
;   ISCC.exe /DSourceExe=<cartella>\SnapEight.exe /DAppVersion=0.1.0 /O<uscita> installer\SnapEight.iss

#ifndef AppVersion
  #define AppVersion "0.1.0"
#endif
#ifndef SourceExe
  #error Manca /DSourceExe=<percorso di SnapEight.exe pubblicato>
#endif

#define AppName "SnapEight"
#define AppExe "SnapEight.exe"

[Setup]
; Identificatore fisso: serve per aggiornare sopra una versione già installata. Non cambiarlo.
AppId={{6F1D2B7E-4C5A-4E0B-9A63-5B8E2C7D1F44}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher=SnapEight
AppPublisherURL=https://github.com/baleight/SnapEight
AppSupportURL=https://github.com/baleight/SnapEight/issues
AppUpdatesURL=https://github.com/baleight/SnapEight/releases
VersionInfoVersion={#AppVersion}
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
; Installazione per l'utente corrente (nessuna richiesta di amministratore); la finestra permette di scegliere "per tutti".
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
LicenseFile=..\LICENSE
SetupIconFile=..\src\SnapEight\App\SnapEight.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
OutputBaseFilename=SnapEight-Setup-{#AppVersion}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "italian"; MessagesFile: "compiler:Languages\Italian.isl"

[Tasks]
Name: "autostart"; Description: "Avvia {#AppName} all'accesso a Windows"; GroupDescription: "Opzioni:"
Name: "desktopicon"; Description: "Crea un'icona sul desktop"; GroupDescription: "Opzioni:"; Flags: unchecked

[Files]
Source: "{#SourceExe}"; DestDir: "{app}"; Flags: ignoreversion

[InstallDelete]
; Aggiornamento da una versione con il vecchio nome (ScreenShootEight)
Type: files; Name: "{app}\ScreenShootEight.exe"
Type: files; Name: "{autoprograms}\ScreenShootEight.lnk"
Type: files; Name: "{autodesktop}\ScreenShootEight.lnk"

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Registry]
; Stessa voce che scrive l'opzione "Avvia con Windows" delle impostazioni (App/Autostart.cs).
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "SnapEight"; \
    ValueData: """{app}\{#AppExe}"" --autostart"; Flags: uninsdeletevalue; Tasks: autostart
; Voce di avvio con il vecchio nome: non deve restare e puntare a un exe che non c'è più
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueName: "ScreenShootEight"; Flags: deletevalue

[Run]
Filename: "{app}\{#AppExe}"; Description: "Avvia {#AppName}"; Flags: nowait postinstall

[Code]
// Il programma è un'istanza singola che resta in memoria: prima di sostituire o rimuovere l'exe lo si chiude con --exit.
procedure ChiudiIstanzaAttiva();
var
  Exe: String;
  Codice: Integer;
begin
  Exe := ExpandConstant('{app}\{#AppExe}');
  if FileExists(Exe) then
  begin
    Exec(Exe, '--exit', '', SW_HIDE, ewWaitUntilTerminated, Codice);
    Sleep(800);
  end;
  // Versione con il vecchio nome ancora in esecuzione
  Exe := ExpandConstant('{app}\ScreenShootEight.exe');
  if FileExists(Exe) then
  begin
    Exec(Exe, '--exit', '', SW_HIDE, ewWaitUntilTerminated, Codice);
    Sleep(800);
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  ChiudiIstanzaAttiva();
  Result := '';
end;

// ---- Pagina "Pulizia automatica delle catture" ------------------------------------------------
// La scelta va in HKCU\Software\SnapEight\SetupAutoDeleteDays: SnapEight la legge al primo avvio e la cancella
// (AppSettings.ApplySetupChoice). Se l'utente ha già scelto (AutoDeleteConfigured) la pagina non compare; in
// un'installazione silenziosa (aggiornamento automatico) nemmeno: lì chiede SnapEight all'avvio.
var
  PaginaPulizia: TInputOptionWizardPage;
  PaginaPuliziaMostrata: Boolean;

procedure InitializeWizard();
begin
  PaginaPulizia := CreateInputOptionPage(wpSelectTasks,
    'Pulizia automatica delle catture',
    'Dopo quanto tempo le catture vecchie vanno nel Cestino?',
    'SnapEight salva le catture in Immagini\SnapEight. Quelle più vecchie del periodo scelto vengono spostate nel Cestino, ' +
    'così la cartella non si riempie. Puoi cambiarlo quando vuoi dalle impostazioni (sezione Output).',
    True, False);
  PaginaPulizia.Add('7 giorni');
  PaginaPulizia.Add('14 giorni');
  PaginaPulizia.Add('30 giorni (consigliato)');
  PaginaPulizia.Add('60 giorni');
  PaginaPulizia.Add('90 giorni');
  PaginaPulizia.Add('Mai, le tengo tutte');
  PaginaPulizia.SelectedValueIndex := 2;
end;

function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := (PageID = PaginaPulizia.ID) and RegValueExists(HKCU, 'Software\SnapEight', 'AutoDeleteConfigured');
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  if CurPageID = PaginaPulizia.ID then PaginaPuliziaMostrata := True;
end;

function GiorniScelti(): Cardinal;
begin
  case PaginaPulizia.SelectedValueIndex of
    0: Result := 7;
    1: Result := 14;
    2: Result := 30;
    3: Result := 60;
    4: Result := 90;
  else
    Result := 0;
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if (CurStep = ssPostInstall) and PaginaPuliziaMostrata and not WizardSilent() then
    RegWriteDWordValue(HKCU, 'Software\SnapEight', 'SetupAutoDeleteDays', GiorniScelti());
end;

function InitializeUninstall(): Boolean;
begin
  ChiudiIstanzaAttiva();
  Result := True;
end;
