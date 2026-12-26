# Colours the traced artwork (mono-orbit.svg, mono-smoke.svg) in two grays for the notification area: a dark
# slate planet, and the rocket with its trail or smoke in light silver. The shapes and their places are the
# artwork's own; only the colours are set here. The icons show on both a dark and a light taskbar, so there is
# one for each style, not one per theme:
#   windows\OpenDownloadManager\Assets\tray.ico         Orbit
#   windows\OpenDownloadManager\Assets\tray-smoke.ico   Smoke
#
# Usage: powershell -ExecutionPolicy Bypass -File scripts\icon\tray.ps1
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$assets = Join-Path (Split-Path (Split-Path $PSScriptRoot -Parent) -Parent) 'windows\OpenDownloadManager\Assets'

# Which loops of each SVG's path are the planet; the window is the hole in the rocket; the rest is light.
$art = @{
    orbit = @{ File = 'mono-orbit.svg'; Planet = 0, 4; Window = 3 }
    smoke = @{ File = 'mono-smoke.svg'; Planet = 0, 4; Window = 3 }
}

function Get-Color([int]$rgb) { [Drawing.Color]::FromArgb(255, [Drawing.Color]::FromArgb($rgb)) }

# A slanted fade across the artwork, like light from the top left.
function New-Fade([int]$from, [int]$to) {
    New-Object Drawing.Drawing2D.LinearGradientBrush (New-Object Drawing.PointF -30, -30), (New-Object Drawing.PointF 1054, 1054), (Get-Color $from), (Get-Color $to)
}

# The closed loops of an SVG path made of M, L, C and Z, as trace-mono.py writes them.
function Get-Loops([string]$svg) {
    $d = [regex]::Match([IO.File]::ReadAllText($svg), ' d="([^"]+)"').Groups[1].Value
    foreach ($sub in ($d -split '(?=M)' | Where-Object { $_ })) {
        $path = New-Object Drawing.Drawing2D.GraphicsPath
        $at = $null
        foreach ($c in [regex]::Matches($sub, '([MLC])([^MLCZ]*)')) {
            $n = @($c.Groups[2].Value.Trim() -split '[ ,]+' | ForEach-Object { [single]::Parse($_, [Globalization.CultureInfo]::InvariantCulture) })
            $p = @(for ($i = 0; $i -lt $n.Count; $i += 2) { New-Object Drawing.PointF $n[$i], $n[$i + 1] })
            switch ($c.Groups[1].Value) {
                'M' { $at = $p[0] }
                'L' { $path.AddLine($at, $p[0]); $at = $p[0] }
                'C' { $path.AddBezier($at, $p[0], $p[1], $p[2]); $at = $p[2] }
            }
        }
        $path.CloseFigure()
        , $path
    }
}

# Drawn eight times too large, then scaled down.
function New-Tray([int]$size, $style) {
    $loops = @(Get-Loops (Join-Path $PSScriptRoot $style.File))
    $big = $size * 8
    $b = New-Object Drawing.Bitmap $big, $big, ([Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [Drawing.Graphics]::FromImage($b)
    $g.SmoothingMode = 'AntiAlias'; $g.PixelOffsetMode = 'HighQuality'
    $g.ScaleTransform($big / 1064.0, $big / 1064.0)
    $g.TranslateTransform(20, 20)   # room for the outline
    $slate = New-Fade 0x7A8289 0x454C52
    $silver = New-Fade 0xF4F6F8 0xD2D6DA

    $light = 0..($loops.Count - 1) | Where-Object { $_ -notin $style.Planet -and $_ -ne $style.Window }
    foreach ($i in $style.Planet) { $g.FillPath($slate, $loops[$i]) }
    # The thin lines between the shapes, in the planet's slate; they also outline the light parts on a light taskbar.
    $pen = New-Object Drawing.Pen $slate, 76
    $pen.LineJoin = 'Round'
    foreach ($i in $light) { $g.DrawPath($pen, $loops[$i]) }
    foreach ($i in $light) { $g.FillPath($silver, $loops[$i]) }
    $g.FillPath($slate, $loops[$style.Window])
    $g.Dispose()

    $small = New-Object Drawing.Bitmap $size, $size, ([Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $s = [Drawing.Graphics]::FromImage($small)
    $s.InterpolationMode = 'HighQualityBicubic'; $s.PixelOffsetMode = 'HighQuality'; $s.CompositingQuality = 'HighQuality'
    $s.DrawImage($b, 0, 0, $size, $size)
    $s.Dispose(); $b.Dispose()
    $small
}

# An .ico with PNG frames (supported since Windows Vista).
function Write-Ico([string]$path, [int[]]$sizes, $style) {
    $frames = foreach ($size in $sizes) {
        $bmp = New-Tray $size $style
        $ms = New-Object IO.MemoryStream
        $bmp.Save($ms, [Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
        , $ms.ToArray()
    }
    $out = New-Object IO.MemoryStream
    $w = New-Object IO.BinaryWriter $out
    $w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
    $offset = 6 + 16 * $sizes.Count
    for ($i = 0; $i -lt $sizes.Count; $i++) {
        $w.Write([byte]$sizes[$i]); $w.Write([byte]$sizes[$i]); $w.Write([byte]0); $w.Write([byte]0)
        $w.Write([uint16]1); $w.Write([uint16]32); $w.Write([uint32]$frames[$i].Length); $w.Write([uint32]$offset)
        $offset += $frames[$i].Length
    }
    foreach ($f in $frames) { $w.Write([byte[]]$f) }
    [IO.File]::WriteAllBytes($path, $out.ToArray())
}

# 16 px at 100% scale up to 32 at 200%, and 40/48 for 250/300%.
$sizes = 16, 20, 24, 28, 32, 40, 48, 64
Write-Ico (Join-Path $assets 'tray.ico') $sizes $art.orbit
Write-Ico (Join-Path $assets 'tray-smoke.ico') $sizes $art.smoke
Write-Host 'Icons written: tray.ico, tray-smoke.ico'
