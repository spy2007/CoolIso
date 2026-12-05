Add-Type -AssemblyName System.Drawing

$dir = $PSScriptRoot
$items = @(
  @{ File = 'draft-a-light.png'; Title = 'A  导航式（NavigationView）'; Sub = '左栏导航 + 设置卡片；最接近 WinUI3 应用骨架' },
  @{ File = 'draft-b-light.png'; Title = 'B  单页设置式（Settings）'; Sub = '单列卡片 + 底部命令栏；最轻、最像系统设置' },
  @{ File = 'draft-c-light.png'; Title = 'C  向导式（Wizard）'; Sub = '步骤导轨 + 单卡片；把主流程拆成 3 屏' },
  @{ File = 'draft-d-dark.png';  Title = 'D  任务面板（Dashboard · 深色）'; Sub = '运行态：进度 + 阶段 + 产物 + 日志双栏' }
)

$cellW = 880
$cellH = 470
$gapX = 28
$gapY = 26
$pad = 36
$headerH = 104
$titleH = 56
$W = $pad * 2 + $cellW * 2 + $gapX
$H = $headerH + ($titleH + $cellH + $gapY) * 2 + 20

$bmp = New-Object System.Drawing.Bitmap($W, $H)
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.SmoothingMode = 'AntiAlias'
$g.InterpolationMode = 'HighQualityBicubic'
$g.PixelOffsetMode = 'HighQuality'
$g.TextRenderingHint = 'ClearTypeGridFit'

$bgBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 243, 243, 243))
$g.FillRectangle($bgBrush, 0, 0, $W, $H)

$titleFont = New-Object System.Drawing.Font('Microsoft YaHei UI', 19, [System.Drawing.FontStyle]::Bold)
$subFont = New-Object System.Drawing.Font('Microsoft YaHei UI', 10.5, [System.Drawing.FontStyle]::Regular)
$cellFont = New-Object System.Drawing.Font('Microsoft YaHei UI', 12.5, [System.Drawing.FontStyle]::Bold)
$cellSubFont = New-Object System.Drawing.Font('Microsoft YaHei UI', 9.5, [System.Drawing.FontStyle]::Regular)
$ink = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 26, 26, 26))
$ink2 = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 92, 92, 92))
$ink3 = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 128, 128, 128))
$cellBg = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 233, 233, 233))

$g.DrawString('CoolIso · WinUI3 样式方向', $titleFont, $ink, $pad, 26)
$g.DrawString('四套候选，先选结构；配色 / 深色 / 细节可在选定方向后统一调整', $subFont, $ink2, $pad + 2, 64)

for ($i = 0; $i -lt $items.Count; $i++) {
  $col = $i % 2
  $row = [int][math]::Floor($i / 2)
  $x = $pad + $col * ($cellW + $gapX)
  $y = $headerH + $row * ($titleH + $cellH + $gapY)

  $it = $items[$i]
  $g.DrawString($it.Title, $cellFont, $ink, $x + 2, $y)
  $g.DrawString($it.Sub, $cellSubFont, $ink3, $x + 2, $y + 24)

  $cellRect = New-Object System.Drawing.Rectangle($x, ($y + $titleH), $cellW, $cellH)
  $g.FillRectangle($cellBg, $cellRect)

  $img = [System.Drawing.Image]::FromFile((Join-Path $dir $it.File))
  $scale = [math]::Min($cellW / $img.Width, $cellH / $img.Height)
  $dw = [int]($img.Width * $scale)
  $dh = [int]($img.Height * $scale)
  $dx = $x + [int](($cellW - $dw) / 2)
  $dy = $y + $titleH + [int](($cellH - $dh) / 2)
  $g.DrawImage($img, (New-Object System.Drawing.Rectangle($dx, $dy, $dw, $dh)))
  Write-Output ("{0}: {1}x{2} -> {3}x{4} at {5},{6}" -f $it.File, $img.Width, $img.Height, $dw, $dh, $dx, $dy)
  $img.Dispose()
}

$outPath = Join-Path $dir 'compare.png'
$bmp.Save($outPath, [System.Drawing.Imaging.ImageFormat]::Png)
$g.Dispose()
$bmp.Dispose()
Write-Output "OK $outPath ${W}x${H}"
