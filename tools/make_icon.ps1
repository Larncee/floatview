# Generates assets\icon.ico (PNG-compressed entries at 16/32/48/256 px) and assets\logo.png.
Add-Type -AssemblyName System.Drawing

$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $root 'assets\icon.ico'
New-Item -ItemType Directory -Force (Split-Path $out) | Out-Null

function New-IconPng([int]$s) {
    $bmp = New-Object System.Drawing.Bitmap $s, $s, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.Clear([System.Drawing.Color]::Transparent)

    $pad = [Math]::Max(1, $s * 0.06); $size = $s - 2 * $pad; $rad = $size * 0.22
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $path.AddArc($pad, $pad, 2 * $rad, 2 * $rad, 180, 90)
    $path.AddArc($pad + $size - 2 * $rad, $pad, 2 * $rad, 2 * $rad, 270, 90)
    $path.AddArc($pad + $size - 2 * $rad, $pad + $size - 2 * $rad, 2 * $rad, 2 * $rad, 0, 90)
    $path.AddArc($pad, $pad + $size - 2 * $rad, 2 * $rad, 2 * $rad, 90, 90)
    $path.CloseFigure()
    $rect = New-Object System.Drawing.RectangleF $pad, $pad, $size, $size
    $grad = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect, ([System.Drawing.Color]::FromArgb(255, 124, 77, 255)), ([System.Drawing.Color]::FromArgb(255, 0, 176, 255)), 45.0
    $g.FillPath($grad, $path)
    $g.SetClip($path)

    $white = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(235, 255, 255, 255))
    $soft = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(150, 255, 255, 255))
    $g.FillEllipse($white, $s * 0.60, $s * 0.20, $s * 0.18, $s * 0.18)                 # sun
    $back = [System.Drawing.PointF[]]@((New-Object System.Drawing.PointF ($s * 0.45), ($s)), (New-Object System.Drawing.PointF ($s * 0.72), ($s * 0.48)), (New-Object System.Drawing.PointF ($s * 1.05), ($s)))
    $g.FillPolygon($soft, $back)                                                         # far mountain
    $front = [System.Drawing.PointF[]]@((New-Object System.Drawing.PointF (-$s * 0.05), ($s)), (New-Object System.Drawing.PointF ($s * 0.36), ($s * 0.38)), (New-Object System.Drawing.PointF ($s * 0.78), ($s)))
    $g.FillPolygon($white, $front)                                                       # near mountain
    $g.Dispose()

    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
    return , $ms.ToArray()
}

$sizes = 16, 32, 48, 256
$pngs = @($sizes | ForEach-Object { , (New-IconPng $_) })
[System.IO.File]::WriteAllBytes((Join-Path $root 'assets\logo.png'), $pngs[-1])   # 256px logo for the README

$fs = [System.IO.File]::Create($out)
$w = New-Object System.IO.BinaryWriter $fs
$w.Write([UInt16]0); $w.Write([UInt16]1); $w.Write([UInt16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $dim = if ($sizes[$i] -ge 256) { 0 } else { $sizes[$i] }
    $w.Write([byte]$dim); $w.Write([byte]$dim); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([UInt16]1); $w.Write([UInt16]32)
    $w.Write([UInt32]$pngs[$i].Length); $w.Write([UInt32]$offset)
    $offset += $pngs[$i].Length
}
foreach ($p in $pngs) { $w.Write($p) }
$w.Close()
Write-Host "Wrote $out"
