<#
  compose-flow.ps1 - 把选定方向（B + D）的四态拼成一张流程图
    待机(E) → 运行(D) → 完成(F) → 失败(G)
#>
Add-Type -AssemblyName System.Drawing

$dir = $PSScriptRoot
$items = @(
  @{ File = 'draft-e-light.png'; Tag = '① 待机'; Title = '设置页'; Sub = '三张卡 + 底部命令栏；产物预览在下方' },
  @{ File = 'draft-d-light.png'; Tag = '② 运行'; Title = '任务面板'; Sub = '左进度阶段，右产物日志；原地切换' },
  @{ File = 'draft-f-light.png'; Tag = '③ 完成'; Title = '结果 + 自检'; Sub = '产物清单、下一步引导、结构自检' },
  @{ File = 'draft-g-light.png'; Tag = '④ 失败'; Title = '错误定位'; Sub = '原因、已完成步骤、可续跑；日志展开' }
)

$cellW = 900
$cellH = 480
$gapX = 26
$gapY = 30
$pad = 36
$headerH = 104
$titleH = 58
$W = $pad * 2 + $cellW * 2 + $gapX
$H = $headerH + ($titleH + $cellH + $gapY) * 2 + 16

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
$cellFont = New-Object System.Drawing.Font('Microsoft YaHei UI', 12.5, [System.Drawing.FontStyle]::Bold)
$cellSubFont = New-Object System.Drawing.Font('Microsoft YaHei UI', 9.5, [System.Drawing.FontStyle]::Regular)
$ink = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 26, 26, 26))
$ink2 = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 92, 92, 92))
$ink3 = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 128, 128, 128))
$cellBg = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 233, 233, 233))
$tagBg = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 0, 95, 184))
$tagInk = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::White)

$g.DrawString('CoolIso · 选定方向（B + D）四态', $titleFont, $ink, $pad, 26)
$g.DrawString('同一个窗口，不跳转：设置页原地切换成任务面板，结束后变成结果页', $subFont, $ink2, $pad + 2, 64)

for ($i = 0; $i -lt $items.Count; $i++) {
  $col = $i % 2
  $row = [int][math]::Floor($i / 2)
  $x = $pad + $col * ($cellW + $gapX)
  $y = $headerH + $row * ($titleH + $cellH + $gapY)
  $it = $items[$i]

  $tagSize = $g.MeasureString($it.Tag, $tagFont)
  $g.FillRectangle($tagBg, $x, ($y + 2), ($tagSize.Width + 14), 20)
  $g.DrawString($it.Tag, $tagFont, $tagInk, ($x + 7), ($y + 4))

  $g.DrawString($it.Title, $cellFont, $ink, ($x + $tagSize.Width + 22), ($y + 1))
  $g.DrawString($it.Sub, $cellSubFont, $ink3, ($x + 2), ($y + 26))

  $cellRect = New-Object System.Drawing.Rectangle($x, ($y + $titleH), $cellW, $cellH)
  $g.FillRectangle($cellBg, $cellRect)

  $img = [System.Drawing.Image]::FromFile((Join-Path $dir $it.File))
  $scale = [math]::Min($cellW / $img.Width, $cellH / $img.Height)
  $dw = [int]($img.Width * $scale)
  $dh = [int]($img.Height * $scale)
  $dx = $x + [int](($cellW - $dw) / 2)
  $dy = $y + $titleH + [int](($cellH - $dh) / 2)
  $g.DrawImage($img, (New-Object System.Drawing.Rectangle($dx, $dy, $dw, $dh)))
  $img.Dispose()
}

$outPath = Join-Path $dir 'flow.png'
$bmp.Save($outPath, [System.Drawing.Imaging.ImageFormat]::Png)
$g.Dispose()
$bmp.Dispose()
Write-Output "OK $outPath ${W}x${H}"
