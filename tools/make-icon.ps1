# Generates src\Translator.App\Assets\app.ico (16..256, PNG-compressed entries).
# Design: dark rounded square with a subtle vertical gradient, white speech bubble with a dark sound wave inside.
# Usage: powershell -ExecutionPolicy Bypass -File tools\make-icon.ps1
param([string]$Out = (Join-Path $PSScriptRoot "..\src\Translator.App\Assets\app.ico"))

Add-Type -AssemblyName System.Drawing
$ErrorActionPreference = "Stop"

function New-RoundRect([single]$x, [single]$y, [single]$w, [single]$h, [single]$r) {
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = $r * 2
    $p.AddArc($x, $y, $d, $d, 180, 90)
    $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $p.CloseFigure()
    return $p
}

function New-IconPng([int]$s) {
    $bmp = New-Object System.Drawing.Bitmap $s, $s, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = "AntiAlias"; $g.PixelOffsetMode = "HighQuality"; $g.CompositingQuality = "HighQuality"
    $g.Clear([System.Drawing.Color]::Transparent)

    $m = [single]([Math]::Max(0.5, $s * 0.03))
    $bg = New-RoundRect $m $m ($s - 2 * $m) ($s - 2 * $m) ($s * 0.22)
    $rect = New-Object System.Drawing.RectangleF 0, 0, $s, $s
    $grad = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect, ([System.Drawing.Color]::FromArgb(255, 58, 58, 66)), ([System.Drawing.Color]::FromArgb(255, 14, 14, 17)), 90.0
    $g.FillPath($grad, $bg)
    if ($s -ge 32) {
        $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(70, 255, 255, 255)), ([single]([Math]::Max(1, $s / 128)))
        $g.DrawPath($pen, $bg)
    }

    # speech bubble
    $bx = $s * 0.20; $by = $s * 0.22; $bw = $s * 0.60; $bh = $s * 0.44
    $bubble = New-RoundRect $bx $by $bw $bh ($s * 0.12)
    $tail = New-Object System.Drawing.Drawing2D.GraphicsPath
    $tail.AddPolygon([System.Drawing.PointF[]]@(
        (New-Object System.Drawing.PointF ($s * 0.32), ($by + $bh - 1)),
        (New-Object System.Drawing.PointF ($s * 0.28), ($s * 0.80)),
        (New-Object System.Drawing.PointF ($s * 0.48), ($by + $bh - 1))))
    $white = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 246, 246, 248))
    $g.FillPath($white, $bubble); $g.FillPath($white, $tail)

    # sound wave bars
    $dark = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 20, 20, 24))
    $heights = 0.30, 0.62, 1.0, 0.62, 0.30
    $barW = $bw * 0.085; $gap = $bw * 0.065
    $total = 5 * $barW + 4 * $gap
    $x0 = $bx + ($bw - $total) / 2; $cy = $by + $bh / 2
    for ($i = 0; $i -lt 5; $i++) {
        $h = [single]([Math]::Max($barW, $bh * 0.62 * $heights[$i]))
        $bar = New-RoundRect ([single]($x0 + $i * ($barW + $gap))) ([single]($cy - $h / 2)) ([single]$barW) $h ([single]($barW / 2 - 0.01))
        $g.FillPath($dark, $bar)
    }
    $g.Dispose()
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
    return , $ms.ToArray()
}

$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$images = @(); foreach ($s in $sizes) { $images += , (New-IconPng $s) }

$fs = [System.IO.File]::Create($Out)
$bw = New-Object System.IO.BinaryWriter $fs
$bw.Write([UInt16]0); $bw.Write([UInt16]1); $bw.Write([UInt16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]; $len = $images[$i].Length
    $bw.Write([byte]($(if ($s -ge 256) { 0 } else { $s }))); $bw.Write([byte]($(if ($s -ge 256) { 0 } else { $s })))
    $bw.Write([byte]0); $bw.Write([byte]0); $bw.Write([UInt16]1); $bw.Write([UInt16]32)
    $bw.Write([UInt32]$len); $bw.Write([UInt32]$offset); $offset += $len
}
foreach ($img in $images) { $bw.Write($img) }
$bw.Close()
# also a 256 png preview next to the script output for docs
[System.IO.File]::WriteAllBytes(([System.IO.Path]::ChangeExtension($Out, ".png")), $images[-1])
Write-Host "Icon written to $Out"
