# Compila SnapBlood e mette nell'exe icona, manifesto e versione (assets\SnapBlood.res): Blood non ha un modo suo per farlo.
#   powershell -File tools\Build.ps1 [-Dev] [-Blood <percorso di blood.exe>]
param([switch]$Dev, [string]$Blood = 'blood', [switch]$ResourcesOnly, [string]$Output = "$PSScriptRoot\..\build\SnapBlood.exe")
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
if (-not $ResourcesOnly) {
    Push-Location $root
    try {
        $mode = if ($Dev) { '--dev' } else { '--release' }
        & $Blood build $mode -o $Output
        if ($LASTEXITCODE -ne 0) { throw 'compilazione non riuscita' }
    } finally { Pop-Location }
}
Add-Type -Namespace Snap -Name Res -MemberDefinition @'
[DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] public static extern IntPtr BeginUpdateResourceW(string file, bool delete);
[DllImport("kernel32", SetLastError = true)] public static extern bool UpdateResourceW(IntPtr h, IntPtr type, IntPtr name, ushort lang, byte[] data, uint size);
[DllImport("kernel32", SetLastError = true)] public static extern bool EndUpdateResourceW(IntPtr h, bool discard);
'@
$exe = (Resolve-Path $Output).Path
$res = [IO.File]::ReadAllBytes("$root\assets\SnapBlood.res")
$h = [Snap.Res]::BeginUpdateResourceW($exe, $false)
if ($h -eq [IntPtr]::Zero) { throw "exe non modificabile: $exe" }
# Ogni risorsa: dimensione dei dati, dimensione dell'intestazione, tipo e nome come numeri, poi i dati allineati a 4 byte
$at = 32
while ($at -lt $res.Length) {
    $size = [BitConverter]::ToUInt32($res, $at); $head = [BitConverter]::ToUInt32($res, $at + 4)
    $type = [BitConverter]::ToUInt16($res, $at + 10); $name = [BitConverter]::ToUInt16($res, $at + 14)
    $data = New-Object byte[] $size
    [Array]::Copy($res, $at + $head, $data, 0, $size)
    if (-not [Snap.Res]::UpdateResourceW($h, [IntPtr][int]$type, [IntPtr][int]$name, 0, $data, $size)) { throw "risorsa $type/$name non scritta" }
    $at += [int](($head + $size + 3) -band -bnot 3)
}
if (-not [Snap.Res]::EndUpdateResourceW($h, $false)) { throw 'risorse non salvate' }
"{0}: {1:N0} byte" -f $exe, (Get-Item $exe).Length
