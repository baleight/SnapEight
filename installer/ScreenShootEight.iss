; Installer di ScreenShootEight (Inno Setup 6). Solo italiano.
;
; Uso (da PowerShell, nella radice del repository):
;   dotnet publish src\ScreenShootEight\ScreenShootEight.csproj -c Release -o <cartella>
;   ISCC.exe /DSourceExe=<cartella>\ScreenShootEight.exe /DAppVersion=0.1.0 /O<uscita> installer\ScreenShootEight.iss

#ifndef AppVersion
  #define AppVersion "0.1.0"
#endif
#ifndef SourceExe
  #error Manca /DSourceExe=<percorso di ScreenShootEight.exe pubblicato>
#endif

#define AppName "ScreenShootEight"
#define AppExe "ScreenShootEight.exe"

[Setup]
; Identificatore fisso: serve per aggiornare sopra una versione già installata. Non cambiarlo.
AppId={{6F1D2B7E-4C5A-4E0B-9A63-5B8E2C7D1F44}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher=ScreenShootEight
AppPublisherURL=https://github.com/baleight/ScreenShootEight
AppSupportURL=https://github.com/baleight/ScreenShootEight/issues
AppUpdatesURL=https://github.com/baleight/ScreenShootEight/releases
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
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
OutputBaseFilename=ScreenShootEight-Setup-{#AppVersion}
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

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Registry]
; Stessa voce che scrive l'opzione "Avvia con Windows" delle impostazioni (App/Autostart.cs).
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "ScreenShootEight"; \
    ValueData: """{app}\{#AppExe}"" --autostart"; Flags: uninsdeletevalue; Tasks: autostart

[Run]
Filename: "{app}\{#AppExe}"; Description: "Avvia {#AppName}"; Flags: nowait postinstall skipifsilent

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
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  ChiudiIstanzaAttiva();
  Result := '';
end;

function InitializeUninstall(): Boolean;
begin
  ChiudiIstanzaAttiva();
  Result := True;
end;
