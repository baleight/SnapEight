# Genera le icone del pacchetto MSIX da assets\icon_S8.png (quadrato arrotondato trasparente, creato da installer\Make-Icon.py).
param([Parameter(Mandatory)][string]$OutDir)

Add-Type -AssemblyName System.Drawing
New-Item -ItemType Directory -Force $OutDir | Out-Null
$source = [System.Drawing.Image]::FromFile((Join-Path $PSScriptRoot '..\..\assets\icon_S8.png'))

function New-Icon([int]$W, [int]$H, [string]$Path) {
    $bmp = New-Object System.Drawing.Bitmap $W, $H
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.Clear([System.Drawing.Color]::Transparent)
    $g.InterpolationMode = 'HighQualityBicubic'
    $g.PixelOffsetMode = 'HighQuality'
    $g.SmoothingMode = 'AntiAlias'
    # L'icona è quadrata: si centra nel lato corto (le immagini larghe restano con i lati trasparenti)
    $side = [Math]::Min($W, $H)
    $g.DrawImage($source, [int](($W - $side) / 2), [int](($H - $side) / 2), $side, $side)
    $g.Dispose()
    $bmp.Save($Path, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
}

New-Icon 50 50   (Join-Path $OutDir 'StoreLogo.png')
New-Icon 44 44   (Join-Path $OutDir 'Square44x44Logo.png')
New-Icon 150 150 (Join-Path $OutDir 'Square150x150Logo.png')
New-Icon 310 150 (Join-Path $OutDir 'Wide310x150Logo.png')
# Per la scheda del Microsoft Store (si carica a parte, non va nel pacchetto)
New-Icon 300 300 (Join-Path $OutDir 'StoreListing-300x300.png')
$source.Dispose()
