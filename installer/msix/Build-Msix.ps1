# Crea il pacchetto MSIX di SnapEight (per il Microsoft Store o per prove locali).
#
# Per il Store: in Partner Center, "Identità del prodotto" dà Name, Publisher e PublisherDisplayName; vanno passati qui.
#   .\installer\msix\Build-Msix.ps1 -IdentityName "<Package/Identity/Name>" -Publisher "CN=<GUID>" -PublisherDisplayName "<nome>"
# Il pacchetto per il Store non va firmato: lo firma Microsoft.
#
# Per una prova locale (solo se il certificato è considerato attendibile, serve amministratore):
#   .\installer\msix\Build-Msix.ps1 -SelfSign
#
# Per una prova locale senza certificato (serve la Modalità sviluppatore di Windows):
#   .\installer\msix\Build-Msix.ps1 -Register
param(
    [string]$IdentityName = 'SnapEight.Dev',
    [string]$Publisher = 'CN=SnapEightDev',
    [string]$PublisherDisplayName = 'SnapEight',
    [string]$Version,
    [string]$OutDir,
    [switch]$SelfSign,
    [switch]$Register
)

$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..\..')

# La versione è quella del progetto; il Store vuole quattro numeri con l'ultimo a 0 (0.1.9 -> 0.1.9.0)
if (-not $Version) {
    $csproj = Get-Content (Join-Path $root 'src\SnapEight\SnapEight.csproj') -Raw
    if ($csproj -notmatch '<Version>(\d+\.\d+\.\d+)</Version>') { throw 'Versione non trovata in SnapEight.csproj' }
    $Version = $Matches[1] + '.0'
}
if ($Version -notmatch '^\d+\.\d+\.\d+\.0$') { throw "Versione non valida per il Store (serve a.b.c.0): $Version" }
if (-not $OutDir) { $OutDir = Join-Path $root 'artifacts\msix' }
$kit = Get-ChildItem 'C:\Program Files (x86)\Windows Kits\10\bin\*\x64\makeappx.exe' | Sort-Object FullName | Select-Object -Last 1
if (-not $kit) { throw 'makeappx.exe non trovato: installa il Windows SDK (winget install Microsoft.WindowsSDK.10.0.26100).' }
$makeappx = $kit.FullName
$signtool = Join-Path (Split-Path $makeappx) 'signtool.exe'

$stage = Join-Path $OutDir 'stage'
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory -Force $stage | Out-Null

# Exe autonomo: nel Store non si può contare sul runtime .NET installato
dotnet publish (Join-Path $root 'src\SnapEight\SnapEight.csproj') -c Release -o $stage
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish fallito' }
Get-ChildItem $stage -Exclude 'SnapEight.exe' | Remove-Item -Recurse -Force

& (Join-Path $PSScriptRoot 'Make-Assets.ps1') -OutDir (Join-Path $stage 'Assets')
Move-Item (Join-Path $stage 'Assets\StoreListing-300x300.png') (Join-Path $OutDir 'StoreListing-300x300.png') -Force

$manifest = Get-Content (Join-Path $PSScriptRoot 'AppxManifest.xml') -Raw -Encoding UTF8
$manifest = $manifest.Replace('@IDENTITY_NAME@', $IdentityName).Replace('@PUBLISHER@', $Publisher).
    Replace('@PUBLISHER_DISPLAY_NAME@', $PublisherDisplayName).Replace('@VERSION@', $Version)
[IO.File]::WriteAllText((Join-Path $stage 'AppxManifest.xml'), $manifest, (New-Object Text.UTF8Encoding $false))

$msix = Join-Path $OutDir "SnapEight-$Version-x64.msix"
if (Test-Path $msix) { Remove-Item $msix -Force }
& $makeappx pack /d $stage /p $msix /o
if ($LASTEXITCODE -ne 0) { throw 'makeappx fallito' }

if ($SelfSign) {
    $cert = New-SelfSignedCertificate -Type Custom -Subject $Publisher -KeyUsage DigitalSignature -FriendlyName 'SnapEight (prova)' `
        -CertStoreLocation 'Cert:\CurrentUser\My' -TextExtension @('2.5.29.37={text}1.3.6.1.5.5.7.3.3', '2.5.29.19={text}')
    $pfx = Join-Path $OutDir 'prova.pfx'
    $pwd = ConvertTo-SecureString -String 'prova' -Force -AsPlainText
    Export-PfxCertificate -Cert $cert -FilePath $pfx -Password $pwd | Out-Null
    Export-Certificate -Cert $cert -FilePath (Join-Path $OutDir 'prova.cer') | Out-Null
    & $signtool sign /fd SHA256 /a /f $pfx /p prova $msix
    if ($LASTEXITCODE -ne 0) { throw 'signtool fallito' }
    Write-Host "Firmato con certificato di prova. Per installarlo importa prova.cer in 'Persone attendibili' (amministratore)."
}

if ($Register) {
    # Prova senza certificato: registra la cartella "stage" così com'è. Serve la Modalità sviluppatore di Windows
    # (Impostazioni -> Sistema -> Per sviluppatori). Per toglierla: Get-AppxPackage $IdentityName | Remove-AppxPackage
    Add-AppxPackage -Register (Join-Path $stage 'AppxManifest.xml')
    Write-Host "Pacchetto di prova registrato: avvialo dal menu Start (SnapEight)."
}

Write-Host "Pacchetto: $msix"
Write-Host ("Dimensione: {0:N1} MB" -f ((Get-Item $msix).Length / 1MB))
