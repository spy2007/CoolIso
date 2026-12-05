Add-Type -AssemblyName System.Drawing

# 把真实窗口截图拼成四态总览
$items = @(
  @{ File = 'live-idle.png';     Tag = '① 待机'; Sub = '三张设置卡 + 底部命令栏 + 产物预览' },
  @{ File = 'live-running.png';  Tag = '② 运行'; Sub = '进度 / 阶段 / 产物 / 实时日志' },
  @{ File = 'live-done.png';     Tag = '③ 完成'; Sub = '产物清单 + 下一步 + 四项自检' },
  @{ File = 'live-failed.png';   Tag = '④ 失败'; Sub = '原因 + 错误码 + 日志高亮' }
)

$cellW = 900
$cellH = 549          # 1180x720 等比
$gapX = 26
$gapY = 28
$pad = 36
$headerH = 96
$titleH = 54
$W = $pad * 2 + $cellW * 2 + $gapX
$H = $headerH + ($titleH + $cellH + $gapY) * 2

$bmp = New-Object System.Drawing.Bitmap($W, $H)
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.SmoothingMode = 'AntiAlias'
$g.InterpolationMode = 'HighQualityBicubic'
$g.PixelOffsetMode = 'HighQuality'
$g.TextRenderingHint = 'ClearTypeGridFit'

$bg = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 243, 243, 243))
$g.FillRectangle($bg, 0, 0, $W, $H)

$titleFont = New-Object System.Drawing.Font('Microsoft YaHei UI', 19, [System.Drawing.FontStyle]::Bold)
$subFont = New-Object System.Drawing.Font('Microsoft YaHei UI', 10.5, [System.Drawing.FontStyle]::Regular)
$tagFont = New-Object System.Drawing.Font('Microsoft YaHei UI', 10, [System.Drawing.FontStyle]::Bold)
$cellSubFont = New-Object System.Drawing.Font('Microsoft YaHei UI', 10, [System.Drawing.FontStyle]::Regular)
$ink = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 26, 26, 26))
$ink2 = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 92, 92, 92))
$ink3 = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 128, 128, 128))
$cellBg = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 232, 232, 232))
$tagBg = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 0, 95, 184))
$tagInk = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::White)

$g.DrawString('CoolIso · WinUI3 界面（真实运行截图）', $titleFont, $ink, $pad, 24)
$g.DrawString('同一个窗口内四态切换，不跳转、不弹二级窗；截图取自发布包 dist\CoolIso\CoolIso.exe', $subFont, $ink2, $pad + 2, 60)

for ($i = 0; $i -lt $items.Count; $i++) {
  $col = $i % 2
  $row = [int][math]::Floor($i / 2)
  $x = $pad + $col * ($cellW + $gapX)
  $y = $headerH + $row * ($titleH + $cellH + $gapY)
  $it = $items[$i]

  $sz = $g.MeasureString($it.Tag, $tagFont)
  $g.FillRectangle($tagBg, $x, ($y + 2), ($sz.Width + 14), 20)
  $g.DrawString($it.Tag, $tagFont, $tagInk, ($x + 7), ($y + 4))
  $g.DrawString($it.Sub, $cellSubFont, $ink3, ($x + $sz.Width + 22), ($y + 3))

  $rect = New-Object System.Drawing.Rectangle($x, ($y + $titleH), $cellW, $cellH)
  $g.FillRectangle($cellBg, $rect)

  $img = [System.Drawing.Image]::FromFile((Join-Path $PSScriptRoot $it.File))
  $scale = [math]::Min($cellW / $img.Width, $cellH / $img.Height)
  $dw = [int]($img.Width * $scale)
  $dh = [int]($img.Height * $scale)
  $dx = $x + [int](($cellW - $dw) / 2)
  $dy = $y + $titleH + [int](($cellH - $dh) / 2)
  $g.DrawImage($img, (New-Object System.Drawing.Rectangle($dx, $dy, $dw, $dh)))
  $img.Dispose()
}

$out = Join-Path $PSScriptRoot 'flow-live.png'
$bmp.Save($out, [System.Drawing.Imaging.ImageFormat]::Png)
$g.Dispose(); $bmp.Dispose()
Write-Output "OK $out ${W}x${H}"
