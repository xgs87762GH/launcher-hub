# Launcher Hub icon generator.
#
# Renders the app mark at every shell size instead of downscaling one big bitmap.
# Small sizes get their own geometry (no gradient, thicker strokes) so the
# 16/20/24 px frames stay crisp in the title bar and taskbar.
#
#   .\tools\make-icon.ps1                       rewrite assets\hub.ico + hub-256.png
#   .\tools\make-icon.ps1 -Glyph tiles -Preview  pick another mark, write previews
#   .\tools\make-icon.ps1 -Candidates            contact sheet of all marks (no ico)
#
# Marks: power (start/stop console), tiles (app grid), chevrons (launch),
#        bars (project list with a status dot).
#
# NOTE: this file is intentionally pure ASCII (PowerShell 5.1 reads BOM-less UTF-8
# as ANSI, which breaks on non-ASCII characters).
param(
    [string]$Repo = (Split-Path -Parent $PSScriptRoot),
    [ValidateSet('power', 'tiles', 'chevrons', 'bars', 'rocket', 'bolt')]
    [string]$Glyph = 'power',
    [switch]$Preview,
    [switch]$Candidates,
    [switch]$NoWrite
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$sizes = @(16, 20, 24, 32, 40, 48, 64, 96, 128, 256)
$allGlyphs = @('power', 'tiles', 'chevrons', 'bars', 'rocket', 'bolt')

# Brand blues, deepened at the bottom so the tile has some weight on a light
# taskbar while the mid-point stays close to the #2F6BFF accent used in the app.
$cTop = [System.Drawing.Color]::FromArgb(255, 91, 140, 255)
$cBottom = [System.Drawing.Color]::FromArgb(255, 30, 79, 216)
$cFlat = [System.Drawing.Color]::FromArgb(255, 51, 99, 232)
$cWhite = [System.Drawing.Color]::White
$cTint = [System.Drawing.Color]::FromArgb(255, 220, 232, 255)

function New-SquirclePath {
    param([single]$X, [single]$Y, [single]$W, [single]$H, [single]$N = 4.0, [int]$Steps = 720)
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $pts = New-Object 'System.Drawing.PointF[]' $Steps
    $cx = $X + $W / 2.0
    $cy = $Y + $H / 2.0
    $a = $W / 2.0
    $b = $H / 2.0
    $exponent = 2.0 / $N
    for ($i = 0; $i -lt $Steps; $i++) {
        $t = 2.0 * [Math]::PI * $i / $Steps
        $ct = [Math]::Cos($t)
        $st = [Math]::Sin($t)
        $px = $cx + $a * [Math]::Sign($ct) * [Math]::Pow([Math]::Abs($ct), $exponent)
        $py = $cy + $b * [Math]::Sign($st) * [Math]::Pow([Math]::Abs($st), $exponent)
        $pts[$i] = New-Object System.Drawing.PointF([single]$px, [single]$py)
    }
    $path.AddPolygon($pts)
    return $path
}

function New-RoundRectPath {
    param([single]$X, [single]$Y, [single]$W, [single]$H, [single]$R)
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = $R * 2.0
    if ($d -gt $W) { $d = $W }
    if ($d -gt $H) { $d = $H }
    $path.AddArc($X, $Y, $d, $d, 180, 90)
    $path.AddArc($X + $W - $d, $Y, $d, $d, 270, 90)
    $path.AddArc($X + $W - $d, $Y + $H - $d, $d, $d, 0, 90)
    $path.AddArc($X, $Y + $H - $d, $d, $d, 90, 90)
    $path.CloseFigure()
    return $path
}

function New-GlyphPen {
    param([System.Drawing.Color]$Color, [single]$Width)
    $p = New-Object System.Drawing.Pen($Color, $Width)
    $p.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $p.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
    $p.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Round
    return $p
}

# Per-size tile metrics. pad = breathing room inside the canvas, radius = corner
# radius. Small sizes are square-cornered tiles with no gradient.
function Get-BgMetrics {
    param([int]$Size)
    switch ($Size) {
        16 { return @{ Pad = 0.0; Radius = 4.0; Gradient = $false } }
        20 { return @{ Pad = 0.0; Radius = 5.0; Gradient = $false } }
        24 { return @{ Pad = 1.0; Radius = 6.0; Gradient = $false } }
        32 { return @{ Pad = 1.0; Radius = 8.0; Gradient = $true } }
        40 { return @{ Pad = 2.0; Radius = 10.0; Gradient = $true } }
        48 { return @{ Pad = 2.0; Radius = 12.0; Gradient = $true } }
        64 { return @{ Pad = 3.0; Radius = 16.0; Gradient = $true } }
        96 { return @{ Pad = 5.0; Radius = 24.0; Gradient = $true } }
        128 { return @{ Pad = 6.5; Radius = 32.0; Gradient = $true } }
        256 { return @{ Pad = 13.0; Radius = 64.0; Gradient = $true } }
        default { return @{ Pad = [single]($Size * 0.05); Radius = [single]($Size * 0.25); Gradient = ($Size -ge 32) } }
    }
}

# ---- marks ------------------------------------------------------------------

# Power: the launcher's core verb is start/stop, and this reads at 16 px.
function Draw-Power {
    param($G, [single]$S)
    $small = $S -le 24
    $ringR = if ($small) { $S * 0.255 } else { $S * 0.235 }
    $penW = if ($small) { [Math]::Max(1.6, $S * 0.105) } else { $S * 0.072 }
    $cx = $S / 2.0
    $cy = $S / 2.0
    $gap = if ($small) { 38 } else { 30 }
    $pen = New-GlyphPen $cWhite ([single]$penW)
    $rect = New-Object System.Drawing.RectangleF(($cx - $ringR), ($cy - $ringR), (2 * $ringR), (2 * $ringR))
    $G.DrawArc($pen, $rect, [single](270 + $gap), [single](360 - 2 * $gap))
    # The stem starts on the ring's centreline so its round cap ends exactly at the
    # ring's outer edge: the glyph's bounding box then centres on the canvas.
    $G.DrawLine($pen, [single]$cx, [single]($cy - $ringR), [single]$cx, [single]($cy - $ringR * 0.10))
    $pen.Dispose()
}

# Tiles: a 2x2 app grid, one cell tinted so it is not a flat white block.
function Draw-Tiles {
    param($G, [single]$S)
    $small = $S -le 24
    $span = if ($small) { $S * 0.68 } else { $S * 0.61 }
    $gap = if ($small) { $S * 0.095 } else { $S * 0.072 }
    $tile = ($span - $gap) / 2.0
    $r = [Math]::Max(1.0, $tile * 0.28)
    $x0 = ($S - $span) / 2.0
    $y0 = ($S - $span) / 2.0
    $white = New-Object System.Drawing.SolidBrush($cWhite)
    $tint = New-Object System.Drawing.SolidBrush($cTint)
    for ($j = 0; $j -lt 2; $j++) {
        for ($i = 0; $i -lt 2; $i++) {
            $x = $x0 + $i * ($tile + $gap)
            $y = $y0 + $j * ($tile + $gap)
            $path = New-RoundRectPath -X ([single]$x) -Y ([single]$y) -W ([single]$tile) -H ([single]$tile) -R ([single]$r)
            # Uniform white cells: a tinted cell reads as a disabled tile at 256
            # and as a rendering glitch at 16, so the grid stays monochrome.
            $brush = $white
            $G.FillPath($brush, $path)
            $path.Dispose()
        }
    }
    $white.Dispose()
    $tint.Dispose()
}

# Chevrons: launch/boost, two stacked arrows.
function Draw-Chevrons {
    param($G, [single]$S)
    $small = $S -le 24
    $penW = if ($small) { $S * 0.110 } else { $S * 0.080 }
    $w = if ($small) { $S * 0.48 } else { $S * 0.44 }
    $h = if ($small) { $S * 0.15 } else { $S * 0.155 }
    $cx = $S / 2.0
    $pen = New-GlyphPen $cWhite ([single]$penW)
    foreach ($apexY in @(($S / 2.0 - $S * 0.20), ($S / 2.0 + $S * 0.14))) {
        $pts = New-Object 'System.Drawing.PointF[]' 3
        $pts[0] = New-Object System.Drawing.PointF([single]($cx - $w / 2.0), [single]($apexY + $h))
        $pts[1] = New-Object System.Drawing.PointF([single]$cx, [single]$apexY)
        $pts[2] = New-Object System.Drawing.PointF([single]($cx + $w / 2.0), [single]($apexY + $h))
        $G.DrawLines($pen, $pts)
    }
    $pen.Dispose()
}

# Rocket: the launcher metaphor, front view, with a porthole.
function Draw-Rocket {
    param($G, [single]$S)
    $bw = $S * 0.30
    $bx = ($S - $bw) / 2.0
    $by = $S * 0.20
    $bh = $S * 0.58
    $white = New-Object System.Drawing.SolidBrush($cWhite)

    $body = New-RoundRectPath -X ([single]$bx) -Y ([single]$by) -W ([single]$bw) -H ([single]$bh) -R ([single]($bw / 2.0))
    $G.FillPath($white, $body)
    $body.Dispose()

    $nose = New-Object System.Drawing.Drawing2D.GraphicsPath
    $np = New-Object 'System.Drawing.PointF[]' 3
    $np[0] = New-Object System.Drawing.PointF([single]($S * 0.5), [single]($S * 0.08))
    $np[1] = New-Object System.Drawing.PointF([single]($bx + $bw), [single]($by + $S * 0.12))
    $np[2] = New-Object System.Drawing.PointF([single]$bx, [single]($by + $S * 0.12))
    $nose.AddPolygon($np)
    $G.FillPath($white, $nose)
    $nose.Dispose()

    foreach ($side in @(-1.0, 1.0)) {
        $fin = New-Object System.Drawing.Drawing2D.GraphicsPath
        $fp = New-Object 'System.Drawing.PointF[]' 3
        $fp[0] = New-Object System.Drawing.PointF([single]($S * 0.5 + $side * $bw / 2.0), [single]($S * 0.56))
        $fp[1] = New-Object System.Drawing.PointF([single]($S * 0.5 + $side * ($bw / 2.0 + $S * 0.11)), [single]($S * 0.82))
        $fp[2] = New-Object System.Drawing.PointF([single]($S * 0.5 + $side * $bw / 2.0), [single]($S * 0.80))
        $fin.AddPolygon($fp)
        $G.FillPath($white, $fin)
        $fin.Dispose()
    }

    $wr = $S * 0.062
    $bg = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 67, 116, 239))
    $G.FillEllipse($bg, [single]($S * 0.5 - $wr), [single]($S * 0.34 - $wr), [single](2 * $wr), [single](2 * $wr))
    $bg.Dispose()
    $white.Dispose()
}

# Bolt: instant launch.
function Draw-Bolt {
    param($G, [single]$S)
    $pts = @(
        @(0.60, 0.08), @(0.28, 0.56), @(0.46, 0.56), @(0.38, 0.92), @(0.72, 0.42), @(0.53, 0.42)
    )
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $f = New-Object 'System.Drawing.PointF[]' $pts.Count
    for ($i = 0; $i -lt $pts.Count; $i++) {
        $f[$i] = New-Object System.Drawing.PointF([single]($pts[$i][0] * $S), [single]($pts[$i][1] * $S))
    }
    $path.AddPolygon($f)
    $white = New-Object System.Drawing.SolidBrush($cWhite)
    $G.FillPath($white, $path)
    $white.Dispose()
    $path.Dispose()
}

# Bars: the project list, with one status dot.
function Draw-Bars {
    param($G, [single]$S)
    $small = $S -le 24
    $barH = if ($small) { $S * 0.098 } else { $S * 0.066 }
    $gap = if ($small) { $S * 0.105 } else { $S * 0.085 }
    $widths = @(0.52, 0.40, 0.28)
    $x0 = $S / 2.0 - $S * 0.30
    $y0 = $S / 2.0 - (3 * $barH + 2 * $gap) / 2.0
    $pen = New-GlyphPen $cWhite ([single]$barH)
    for ($i = 0; $i -lt 3; $i++) {
        $y = $y0 + $i * ($barH + $gap) + $barH / 2.0
        $G.DrawLine($pen, [single]$x0, [single]$y, [single]($x0 + $widths[$i] * $S), [single]$y)
    }
    $pen.Dispose()
    $dotR = [Math]::Max(0.8, $barH * 0.62)
    $dotX = $x0 + 0.52 * $S + $barH * 0.55
    $dotY = $y0 + $barH / 2.0
    $white = New-Object System.Drawing.SolidBrush($cWhite)
    $G.FillEllipse($white, [single]($dotX - $dotR), [single]($dotY - $dotR), [single](2 * $dotR), [single](2 * $dotR))
    $white.Dispose()
}

function New-IconBitmap {
    param([int]$Size, [string]$Mark)

    $m = Get-BgMetrics -Size $Size
    $s = [single]$Size
    $bmp = New-Object System.Drawing.Bitmap($Size, $Size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.CompositingQuality = [System.Drawing.Drawing2D.CompositingQuality]::HighQuality
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)

    $rect = New-Object System.Drawing.RectangleF($m.Pad, $m.Pad, ($s - 2 * $m.Pad), ($s - 2 * $m.Pad))

    # Shape: a superellipse reads as a Windows 11 tile; tiny sizes use a plain
    # rounded rect because a squircle at 16 px is just noise.
    if ($Size -ge 32) {
        $shape = New-SquirclePath -X $rect.X -Y $rect.Y -W $rect.Width -H $rect.Height -N 4.0
    } else {
        $shape = New-RoundRectPath -X $rect.X -Y $rect.Y -W $rect.Width -H $rect.Height -R $m.Radius
    }

    if ($m.Gradient) {
        $brush = New-Object System.Drawing.Drawing2D.LinearGradientBrush($rect, $cTop, $cBottom, [System.Drawing.Drawing2D.LinearGradientMode]::ForwardDiagonal)
    } else {
        $brush = New-Object System.Drawing.SolidBrush($cFlat)
    }
    $g.FillPath($brush, $shape)
    $brush.Dispose()

    switch ($Mark) {
        'power' { Draw-Power $g $s }
        'tiles' { Draw-Tiles $g $s }
        'chevrons' { Draw-Chevrons $g $s }
        'bars' { Draw-Bars $g $s }
        'rocket' { Draw-Rocket $g $s }
        'bolt' { Draw-Bolt $g $s }
        default { throw "unknown mark: $Mark" }
    }

    $shape.Dispose()
    $g.Dispose()
    return $bmp
}

function Save-Png {
    param([System.Drawing.Bitmap]$Bitmap, [string]$Path)
    $Bitmap.Save($Path, [System.Drawing.Imaging.ImageFormat]::Png)
}

function Write-Ico {
    param([string]$Path, [System.Collections.IDictionary]$Frames, [int[]]$Order)
    $ms = New-Object System.IO.MemoryStream
    $bw = New-Object System.IO.BinaryWriter($ms)
    $bw.Write([uint16]0)
    $bw.Write([uint16]1)
    $bw.Write([uint16]$Order.Count)
    $offset = 6 + 16 * $Order.Count
    foreach ($size in $Order) {
        $png = $Frames[$size]
        $dim = if ($size -ge 256) { 0 } else { $size }
        $bw.Write([byte]$dim)
        $bw.Write([byte]$dim)
        $bw.Write([byte]0)
        $bw.Write([byte]0)
        $bw.Write([uint16]1)
        $bw.Write([uint16]32)
        $bw.Write([uint32]$png.Length)
        $bw.Write([uint32]$offset)
        $offset += $png.Length
    }
    foreach ($size in $Order) { $bw.Write([byte[]]$Frames[$size]) }
    $bw.Flush()
    [System.IO.File]::WriteAllBytes($Path, $ms.ToArray())
    $bw.Dispose()
    $ms.Dispose()
}

function Get-PngBytes {
    param([System.Drawing.Bitmap]$Bitmap)
    $ms = New-Object System.IO.MemoryStream
    $Bitmap.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $bytes = $ms.ToArray()
    $ms.Dispose()
    return $bytes
}

function Render-Set {
    param([string]$Mark)
    $set = @{}
    foreach ($size in $sizes) { $set[$size] = New-IconBitmap -Size $size -Mark $Mark }
    return $set
}

function Dispose-Set {
    param([System.Collections.IDictionary]$Set)
    foreach ($k in $Set.Keys) { $Set[$k].Dispose() }
}

# ---- candidates sheet -------------------------------------------------------

if ($Candidates) {
    $shots = Join-Path $Repo 'docs\shots'
    if (-not (Test-Path $shots)) { New-Item -ItemType Directory -Path $shots | Out-Null }

    $w = 760
    $band = 130
    $h = 40 + $allGlyphs.Count * (2 * $band + 14)
    $sheet = New-Object System.Drawing.Bitmap($w, $h)
    $g = [System.Drawing.Graphics]::FromImage($sheet)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g.Clear([System.Drawing.Color]::FromArgb(255, 255, 255, 255))
    $font = New-Object System.Drawing.Font('Segoe UI', 10)
    $fontBold = New-Object System.Drawing.Font('Segoe UI', 10, [System.Drawing.FontStyle]::Bold)
    $lightBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 247, 248, 250))
    $darkBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 22, 26, 34))
    $grayBrush = [System.Drawing.Brushes]::Gray

    $row = 0
    foreach ($mark in $allGlyphs) {
        $set = Render-Set $mark
        $y = 30 + $row * (2 * $band + 14)
        $g.FillRectangle($lightBrush, 0, $y, $w, $band)
        $g.FillRectangle($darkBrush, 0, $y + $band + 2, $w, $band)
        $g.DrawString($mark, $fontBold, [System.Drawing.Brushes]::Black, 16, $y + 10)
        $g.DrawString($mark, $fontBold, [System.Drawing.Brushes]::White, 16, $y + $band + 12)

        $x = 110
        foreach ($size in @(16, 24, 32, 48, 64, 128)) {
            $g.DrawImage($set[$size], (New-Object System.Drawing.Rectangle($x, [int]($y + ($band - $size) / 2), $size, $size)))
            $g.DrawImage($set[$size], (New-Object System.Drawing.Rectangle($x, [int]($y + $band + 2 + ($band - $size) / 2), $size, $size)))
            if ($size -eq 128) { $g.DrawString('128', $font, $grayBrush, $x, $y + 4) }
            $x += $size + 26
        }
        # 256 native, only on the light band, to judge the master artwork.
        $g.DrawImage($set[256], (New-Object System.Drawing.Rectangle(560, [int]($y + ($band - 120) / 2), 120, 120)))
        Save-Png $set[256] (Join-Path $shots ("candidate-{0}.png" -f $mark))
        Dispose-Set $set
        $row++
    }
    $g.DrawString('native pixels: 16 24 32 48 64 128 / 256 at 120 / light and dark', $font, $grayBrush, 16, 6)
    $g.Dispose()
    $sheetPath = Join-Path $shots 'icon-candidates.png'
    $sheet.Save($sheetPath, [System.Drawing.Imaging.ImageFormat]::Png)
    $sheet.Dispose()
    $lightBrush.Dispose()
    $darkBrush.Dispose()
    Write-Host ("wrote {0}" -f $sheetPath)
    foreach ($mark in $allGlyphs) { Write-Host ("wrote {0}" -f (Join-Path $shots ("candidate-{0}.png" -f $mark))) }
    exit 0
}

# ---- render the chosen mark -------------------------------------------------

$rendered = Render-Set $Glyph
$frames = @{}
foreach ($size in $sizes) {
    $frames[$size] = Get-PngBytes -Bitmap $rendered[$size]
    Write-Host ("  {0,3}x{0,-3} {1,6} bytes  {2}" -f $size, $frames[$size].Length, $Glyph)
}

if (-not $NoWrite) {
    $assets = Join-Path $Repo 'assets'
    if (-not (Test-Path $assets)) { New-Item -ItemType Directory -Path $assets | Out-Null }
    Write-Ico -Path (Join-Path $assets 'hub.ico') -Frames $frames -Order $sizes
    $rendered[256].Save((Join-Path $assets 'hub-256.png'), [System.Drawing.Imaging.ImageFormat]::Png)
    Write-Host ("wrote {0}" -f (Join-Path $assets 'hub.ico'))
}

if ($Preview) {
    $gridW = 1200; $gridH = 620
    $sheet = New-Object System.Drawing.Bitmap($gridW, $gridH)
    $g = [System.Drawing.Graphics]::FromImage($sheet)
    $g.Clear([System.Drawing.Color]::FromArgb(255, 248, 249, 251))
    $darkBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 22, 26, 34))
    $g.FillRectangle($darkBrush, 0, 300, $gridW, 320)
    $font = New-Object System.Drawing.Font('Segoe UI', 9)

    $x = 24
    foreach ($size in @(16, 20, 24, 32, 40, 48, 64, 96, 128)) {
        $g.DrawImage($rendered[$size], (New-Object System.Drawing.Rectangle($x, 70, $size, $size)))
        $g.DrawImage($rendered[$size], (New-Object System.Drawing.Rectangle($x, 370, $size, $size)))
        $g.DrawString("$size", $font, [System.Drawing.Brushes]::Black, $x, 44)
        $g.DrawString("$size", $font, [System.Drawing.Brushes]::White, $x, 344)
        $x += [Math]::Max(($size + 26), 76)
    }

    $g.DrawImage($rendered[256], (New-Object System.Drawing.Rectangle(920, 30, 256, 256)))
    $g.DrawImage($rendered[256], (New-Object System.Drawing.Rectangle(920, 330, 256, 256)))
    $g.DrawString('256', $font, [System.Drawing.Brushes]::Black, 920, 10)
    $g.DrawString('256', $font, [System.Drawing.Brushes]::White, 920, 310)
    $g.DrawString(("native size, light / dark - mark: " + $Glyph), $font, [System.Drawing.Brushes]::Gray, 24, 10)

    $g.Dispose()
    $previewPath = Join-Path $Repo 'docs\shots\icon-preview.png'
    $sheet.Save($previewPath, [System.Drawing.Imaging.ImageFormat]::Png)
    $sheet.Dispose()
    $darkBrush.Dispose()
    Write-Host ("wrote {0}" -f $previewPath)

    $zoomSizes = @(16, 20, 24, 32, 48)
    $zoom = New-Object System.Drawing.Bitmap(1100, 260)
    $zg = [System.Drawing.Graphics]::FromImage($zoom)
    $zg.Clear([System.Drawing.Color]::FromArgb(255, 248, 249, 251))
    $zg.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::NearestNeighbor
    $zg.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::Half
    $zx = 24
    foreach ($size in $zoomSizes) {
        $d = $size * 4
        $zg.DrawImage($rendered[$size], (New-Object System.Drawing.Rectangle($zx, 50, $d, $d)))
        $zg.DrawString("$size px at 4x", $font, [System.Drawing.Brushes]::Black, $zx, 22)
        $zx += $d + 40
    }
    $zg.Dispose()
    $zoomPath = Join-Path $Repo 'docs\shots\icon-zoom.png'
    $zoom.Save($zoomPath, [System.Drawing.Imaging.ImageFormat]::Png)
    $zoom.Dispose()
    Write-Host ("wrote {0}" -f $zoomPath)
}

Dispose-Set $rendered
Write-Host ("icon sizes: " + ($sizes -join ', '))
