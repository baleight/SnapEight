# Genera le icone del pacchetto MSIX (segnaposto: cornice di cattura su fondo blu).
# Per un'icona definitiva basta sostituire i PNG nella cartella di uscita con gli stessi nomi.
param([Parameter(Mandatory)][string]$OutDir)

Add-Type -AssemblyName System.Drawing
New-Item -ItemType Directory -Force $OutDir | Out-Null

function New-Icon([int]$W, [int]$H, [string]$Path) {
    $bmp = New-Object System.Drawing.Bitmap $W, $H
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.Clear([System.Drawing.Color]::Transparent)

    $side = [Math]::Min($W, $H)
    $x0 = ($W - $side) / 2.0
    $y0 = ($H - $side) / 2.0
    $r = $side * 0.22

    # Fondo: quadrato arrotondato con sfumatura blu
    $gp = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = $r * 2
    $gp.AddArc($x0, $y0, $d, $d, 180, 90)
    $gp.AddArc($x0 + $side - $d, $y0, $d, $d, 270, 90)
    $gp.AddArc($x0 + $side - $d, $y0 + $side - $d, $d, $d, 0, 90)
    $gp.AddArc($x0, $y0 + $side - $d, $d, $d, 90, 90)
    $gp.CloseFigure()
    $rect = New-Object System.Drawing.RectangleF $x0, $y0, $side, $side
    $brush = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect,
        ([System.Drawing.Color]::FromArgb(255, 37, 99, 235)), ([System.Drawing.Color]::FromArgb(255, 30, 58, 138)), 45
    $g.FillPath($brush, $gp)

    # Cornice di cattura: quattro angoli bianchi
    $m = $side * 0.24
    $len = $side * 0.20
    $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::White), ([Math]::Max(1.5, $side * 0.07))
    $pen.StartCap = 'Round'; $pen.EndCap = 'Round'
    $l = $x0 + $m; $t = $y0 + $m; $rr = $x0 + $side - $m; $b = $y0 + $side - $m
    $g.DrawLine($pen, $l, $t + $len, $l, $t);   $g.DrawLine($pen, $l, $t, $l + $len, $t)
    $g.DrawLine($pen, $rr - $len, $t, $rr, $t); $g.DrawLine($pen, $rr, $t, $rr, $t + $len)
    $g.DrawLine($pen, $l, $b - $len, $l, $b);   $g.DrawLine($pen, $l, $b, $l + $len, $b)
    $g.DrawLine($pen, $rr - $len, $b, $rr, $b); $g.DrawLine($pen, $rr, $b, $rr, $b - $len)

    # Punto giallo al centro (come le maniglie dell'editor)
    $dot = $side * 0.16
    $cx = $x0 + $side / 2.0; $cy = $y0 + $side / 2.0
    $g.FillEllipse((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 250, 204, 21))),
        $cx - $dot / 2, $cy - $dot / 2, $dot, $dot)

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
