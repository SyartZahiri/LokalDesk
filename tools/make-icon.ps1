# Erzeugt src\LokalDesk\Assets\LokalDesk.ico: hellblaues Quadrat mit abgerundeten Ecken und einem
# dunkelblauen Bildschirm. Dasselbe Motiv steht als SVG in den beiden HTML-Seiten.
# Aufruf (PowerShell 7 unter Windows):   .\tools\make-icon.ps1
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$target = Join-Path $PSScriptRoot '..\src\LokalDesk\Assets\LokalDesk.ico'
New-Item -ItemType Directory -Force (Split-Path $target) | Out-Null

function New-RoundedRect([single]$x, [single]$y, [single]$w, [single]$h, [single]$r) {
  $path = New-Object System.Drawing.Drawing2D.GraphicsPath
  $d = 2 * $r
  $path.AddArc($x, $y, $d, $d, 180, 90)
  $path.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
  $path.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
  $path.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
  $path.CloseFigure()
  $path
}

function New-IconPng([int]$size) {
  $bitmap = New-Object System.Drawing.Bitmap($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
  $g = [System.Drawing.Graphics]::FromImage($bitmap)
  $g.SmoothingMode = 'AntiAlias'
  $g.PixelOffsetMode = 'HighQuality'
  $g.Clear([System.Drawing.Color]::Transparent)
  $g.ScaleTransform($size / 32, $size / 32) # gezeichnet wird auf einem Raster von 32 x 32

  $blue = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(0x4C, 0xC2, 0xFF))
  $ink = [System.Drawing.Color]::FromArgb(0x00, 0x24, 0x3A)
  $pen = New-Object System.Drawing.Pen($ink, 2.5)
  $pen.StartCap = 'Round'; $pen.EndCap = 'Round'; $pen.LineJoin = 'Round'

  $back = New-RoundedRect 0 0 32 32 7
  $g.FillPath($blue, $back)
  $screen = New-RoundedRect 6 8 20 13 2
  $g.DrawPath($pen, $screen)
  $g.DrawLine($pen, 16, 21, 16, 25)
  $g.DrawLine($pen, 12, 25, 20, 25)

  $stream = New-Object System.IO.MemoryStream
  $bitmap.Save($stream, [System.Drawing.Imaging.ImageFormat]::Png)
  $g.Dispose(); $bitmap.Dispose()
  , $stream.ToArray()
}

$sizes = 16, 20, 24, 32, 48, 64, 256
$images = $sizes | ForEach-Object { , (New-IconPng $_) }

# ICO-Datei: Kopf, ein Verzeichniseintrag pro Grösse, danach die PNG-Daten.
$out = New-Object System.IO.MemoryStream
$writer = New-Object System.IO.BinaryWriter($out)
$writer.Write([uint16]0); $writer.Write([uint16]1); $writer.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
  $dimension = if ($sizes[$i] -ge 256) { 0 } else { $sizes[$i] }
  $writer.Write([byte]$dimension); $writer.Write([byte]$dimension)
  $writer.Write([byte]0); $writer.Write([byte]0)
  $writer.Write([uint16]1); $writer.Write([uint16]32)
  $writer.Write([uint32]$images[$i].Length); $writer.Write([uint32]$offset)
  $offset += $images[$i].Length
}
foreach ($image in $images) { $writer.Write([byte[]]$image) }
$writer.Flush()
[System.IO.File]::WriteAllBytes($target, $out.ToArray())
"{0} geschrieben ({1} Grössen, {2:N0} Bytes)" -f (Resolve-Path $target), $sizes.Count, $out.Length
