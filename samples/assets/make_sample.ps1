param([string]$root)

Add-Type -AssemblyName System.Drawing
$dir = Join-Path $root "spine-skia-winforms\samples\assets\sample"
New-Item -ItemType Directory -Force -Path $dir | Out-Null

$bmp = New-Object System.Drawing.Bitmap(512, 512, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
$g.Clear([System.Drawing.Color]::Transparent)

function New-Brush([string]$hex) {
    New-Object System.Drawing.SolidBrush([System.Drawing.ColorTranslator]::FromHtml($hex))
}
function New-Pen([string]$hex, [float]$width) {
    New-Object System.Drawing.Pen([System.Drawing.ColorTranslator]::FromHtml($hex), $width)
}
function Fill-Poly([System.Drawing.Graphics]$g, [System.Drawing.Brush]$brush, [int[][]]$pts) {
    $points = @()
    foreach ($p in $pts) { $points += New-Object System.Drawing.Point($p[0], $p[1]) }
    $g.FillPolygon($brush, $points)
}

# ---------- head (0,0,128,128) ----------
$hair   = New-Brush "#2B2B33"
$skin   = New-Brush "#F2C9A0"
$skinD  = New-Brush "#E0AE81"
$dark   = New-Brush "#1B1B22"
$white  = New-Brush "#FFFFFF"
$blush  = New-Brush "#F0A08A"
$horn   = New-Brush "#3A3A45"

Fill-Poly $g $horn @(@(30,36),@(19,2),@(46,26))
Fill-Poly $g $horn @(@(98,36),@(109,2),@(82,26))
$g.FillEllipse($hair, 12, 18, 104, 96)
$g.FillEllipse($skin, 26, 48, 76, 66)
$g.FillEllipse($hair, 22, 40, 84, 30)
$g.FillEllipse($dark, 44, 70, 13, 15)
$g.FillEllipse($dark, 71, 70, 13, 15)
$g.FillEllipse($white, 47, 73, 5, 5)
$g.FillEllipse($white, 74, 73, 5, 5)
$g.FillEllipse($blush, 34, 92, 12, 7)
$g.FillEllipse($blush, 82, 92, 12, 7)
$g.FillEllipse($skinD, 58, 88, 12, 9)
$pen = New-Pen "#C98B6B" 2
$g.DrawArc($pen, 56, 96, 16, 8, 10, 160)
$pen.Dispose()

# ---------- body (128,0,128,160) ----------
$jacket = New-Brush "#3D6EA8"
$jacketD = New-Brush "#345C8C"
$trim   = New-Brush "#E8EDF3"
$belt   = New-Brush "#2A3F55"
$buckle = New-Brush "#D9B44A"

$g.FillRectangle($jacket, 140, 10, 104, 140)
$g.FillEllipse($jacket, 140, 0, 40, 34)
$g.FillEllipse($jacket, 204, 0, 40, 34)
$g.FillRectangle($jacketD, 140, 110, 104, 40)
$g.FillRectangle($trim, 138, 96, 108, 8)
Fill-Poly $g $trim @(@(168,10),@(192,52),@(216,10))
$g.FillRectangle($belt, 138, 104, 108, 14)
$g.FillRectangle($buckle, 186, 104, 14, 14)
$penZip = New-Pen "#22364A" 2
$g.DrawLine($penZip, 192, 52, 192, 104)
$penZip.Dispose()
$g.FillEllipse($jacketD, 148, 60, 18, 26)

# ---------- arm (256,0,48,120) ----------
$sleeve = New-Brush "#35597F"
$cuff   = New-Brush "#E8EDF3"
$g.FillRectangle($sleeve, 262, 6, 36, 84)
$g.FillEllipse($sleeve, 260, 2, 40, 18)
$g.FillRectangle($cuff, 260, 88, 40, 8)
$g.FillEllipse($skin, 261, 92, 38, 28)
$g.FillEllipse($skinD, 261, 104, 38, 12)

# ---------- leg (304,0,56,120) ----------
$pants = New-Brush "#2F3A44"
$boot  = New-Brush "#1D232A"
$sole  = New-Brush "#0F1318"
$g.FillRectangle($pants, 312, 4, 40, 80)
$g.FillEllipse($pants, 312, 2, 40, 14)
$g.FillRectangle($boot, 306, 80, 52, 32)
$g.FillEllipse($boot, 304, 96, 56, 22)
$g.FillRectangle($sole, 304, 112, 56, 8)

# ---------- sword (360,0,40,160) ----------
$blade = New-Brush "#CFD6DD"
$bladeD = New-Brush "#9FAAB6"
$hilt  = New-Brush "#8A5A2B"
$grip  = New-Brush "#5C3A1E"
Fill-Poly $g $blade @(@(378,6),@(388,26),@(384,112),@(378,124),@(372,112),@(368,26))
Fill-Poly $g $bladeD @(@(378,6),@(382,24),@(378,118),@(372,112),@(368,26))
$g.FillRectangle($hilt, 356, 112, 44, 10)
$g.FillRectangle($grip, 371, 122, 14, 26)
$g.FillEllipse($grip, 366, 144, 24, 13)

$g.Dispose()
$path = Join-Path $dir "sample.png"
$bmp.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
$bmp.Dispose()
Write-Host "wrote $path"
