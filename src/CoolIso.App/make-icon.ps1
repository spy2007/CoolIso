Add-Type -AssemblyName System.Drawing

# 生成 CoolIso 图标：深蓝圆角方块 + 光盘同心圆
function New-IconBitmap([int]$size) {
  $bmp = New-Object System.Drawing.Bitmap($size, $size)
  $g = [System.Drawing.Graphics]::FromImage($bmp)
  $g.SmoothingMode = 'AntiAlias'
  $g.Clear([System.Drawing.Color]::Transparent)

  $accent = [System.Drawing.Color]::FromArgb(255, 0, 95, 184)
  $brush = New-Object System.Drawing.SolidBrush($accent)
  $r = [int]($size * 0.22)
  $path = New-Object System.Drawing.Drawing2D.GraphicsPath
  $d = $r * 2
  $path.AddArc(0, 0, $d, $d, 180, 90)
  $path.AddArc($size - $d, 0, $d, $d, 270, 90)
  $path.AddArc($size - $d, $size - $d, $d, $d, 0, 90)
  $path.AddArc(0, $size - $d, $d, $d, 90, 90)
  $path.CloseFigure()
  $g.FillPath($brush, $path)

  $white = New-Object System.Drawing.Pen([System.Drawing.Color]::White, [float]([math]::Max(1, $size * 0.055)))
  $m = [int]($size * 0.20)
  $g.DrawEllipse($white, $m, $m, ($size - 2 * $m), ($size - 2 * $m))
  $hole = [int]($size * 0.38)
  $g.FillEllipse((New-Object System.Drawing.SolidBrush([System.Drawing.Color]::White)), $hole, $hole, ($size - 2 * $hole), ($size - 2 * $hole))

  $g.Dispose()
  $white.Dispose()
  $brush.Dispose()
  return $bmp
}

$sizes = @(16, 24, 32, 48, 64, 128, 256)
$bitmaps = $sizes | ForEach-Object { New-IconBitmap $_ }

$out = Join-Path $PSScriptRoot 'Assets\CoolIso.ico'
$fs = [System.IO.File]::Create($out)
$bw = New-Object System.IO.BinaryWriter($fs)

$bw.Write([UInt16]0)          # reserved
$bw.Write([UInt16]1)          # type = icon
$bw.Write([UInt16]$bitmaps.Count)

$pngs = @()
foreach ($b in $bitmaps) {
  $ms = New-Object System.IO.MemoryStream
  $b.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
  $pngs += ,$ms.ToArray()
  $ms.Dispose()
}

$offset = 6 + 16 * $bitmaps.Count
for ($i = 0; $i -lt $bitmaps.Count; $i++) {
  $b = $bitmaps[$i]
  $w = if ($b.Width -ge 256) { 0 } else { $b.Width }
  $bw.Write([Byte]$w)
  $bw.Write([Byte]$w)
  $bw.Write([Byte]0)
  $bw.Write([Byte]0)
  $bw.Write([UInt16]1)
  $bw.Write([UInt16]32)
  $bw.Write([UInt32]$pngs[$i].Length)
  $bw.Write([UInt32]$offset)
  $offset += $pngs[$i].Length
}
foreach ($p in $pngs) { $bw.Write($p) }

$bw.Flush(); $bw.Close(); $fs.Close()
foreach ($b in $bitmaps) { $b.Dispose() }
Write-Output "icon written: $out ($((Get-Item $out).Length) bytes)"
