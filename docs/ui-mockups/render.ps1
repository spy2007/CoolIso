<#
  render.ps1 - Render a XAML mockup to PNG offline (WPF RenderTargetBitmap, no window, no browser).
  Usage:
    powershell -NoProfile -STA -ExecutionPolicy Bypass -File render.ps1 -DraftFile draft-a.xaml -Output draft-a.png -Theme light
    powershell -NoProfile -STA -ExecutionPolicy Bypass -File render.ps1 -DraftFile draft-a.xaml -Audit
#>
param(
  [Parameter(Mandatory)] [string] $DraftFile,
  [string] $Output,
  [ValidateSet('light','dark')] [string] $Theme = 'light',
  [int] $Scale = 2,
  [int] $Width = 1280,
  [int] $Height = 800,
  [int] $WinWidth = 1180,
  [int] $WinHeight = 700,
  [switch] $Audit,
  [switch] $VerifyText
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationFramework, PresentationCore, WindowsBase

$inPath = (Resolve-Path -LiteralPath $DraftFile).Path
$dir    = Split-Path -Parent $inPath

$canvas = @"
<Border xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        Width="$Width" Height="$Height" ClipToBounds="True">
  <Border.Background>
    <LinearGradientBrush StartPoint="0,0" EndPoint="1,1">
      <GradientStop Color="#FF8FA6C4" Offset="0"/>
      <GradientStop Color="#FFA7B6CE" Offset="0.35"/>
      <GradientStop Color="#FFC9B9C8" Offset="0.68"/>
      <GradientStop Color="#FFD8C6B8" Offset="1"/>
    </LinearGradientBrush>
  </Border.Background>
  <Grid>
    <Ellipse Width="900" Height="700" HorizontalAlignment="Left" VerticalAlignment="Top" Margin="-260,-300,0,0">
      <Ellipse.Fill>
        <RadialGradientBrush>
          <GradientStop Color="#66FFFFFF" Offset="0"/>
          <GradientStop Color="#00FFFFFF" Offset="1"/>
        </RadialGradientBrush>
      </Ellipse.Fill>
    </Ellipse>
    <Ellipse Width="1000" Height="800" HorizontalAlignment="Right" VerticalAlignment="Bottom" Margin="0,0,-320,-360">
      <Ellipse.Fill>
        <RadialGradientBrush>
          <GradientStop Color="#4D7E6B9A" Offset="0"/>
          <GradientStop Color="#007E6B9A" Offset="1"/>
        </RadialGradientBrush>
      </Ellipse.Fill>
    </Ellipse>

    <!-- window shadow -->
    <Border Width="$WinWidth" Height="$WinHeight" CornerRadius="14" Background="#3D000000"
            HorizontalAlignment="Center" VerticalAlignment="Center" Margin="0,18,0,-18">
      <Border.Effect>
        <BlurEffect Radius="26" KernelType="Gaussian"/>
      </Border.Effect>
    </Border>

    <!-- window body -->
    <Border Width="$WinWidth" Height="$WinHeight" HorizontalAlignment="Center" VerticalAlignment="Center">
      <Border.OpacityMask>
        <VisualBrush>
          <VisualBrush.Visual>
            <Border Width="$WinWidth" Height="$WinHeight" CornerRadius="8" Background="White"/>
          </VisualBrush.Visual>
        </VisualBrush>
      </Border.OpacityMask>
      <ContentControl Content="{DynamicResource __draft__}"
                      HorizontalContentAlignment="Stretch" VerticalContentAlignment="Stretch"/>
    </Border>
  </Grid>
</Border>
"@

$colorsDict = [System.Windows.Markup.XamlReader]::Parse([System.IO.File]::ReadAllText((Join-Path $dir "_colors-$Theme.xaml")))
$themeDict  = [System.Windows.Markup.XamlReader]::Parse([System.IO.File]::ReadAllText((Join-Path $dir '_theme.xaml')))

$reader  = New-Object System.Xml.XmlTextReader $inPath
$draftEl = [System.Windows.Markup.XamlReader]::Load($reader)
$reader.Close()

$root = [System.Windows.Markup.XamlReader]::Parse($canvas)
$root.Resources.MergedDictionaries.Add($colorsDict)
$root.Resources.MergedDictionaries.Add($themeDict)
$root.Resources['__draft__'] = $draftEl

$root.Measure([System.Windows.Size]::new($Width, $Height))
$root.Arrange([System.Windows.Rect]::new(0, 0, $Width, $Height))
$root.UpdateLayout()

if ($VerifyText) {
  # 渲染整棵树，然后对每个 TextBlock 的包围盒做像素采样：
  # 若盒内没有与背景形成对比的像素 -> 文字没画出来（字体缺失/被遮挡/前景=背景）
  # 若盒内对比像素贴到盒边 -> 文字被裁切
  $rtbV = New-Object -TypeName System.Windows.Media.Imaging.RenderTargetBitmap -ArgumentList @(
    ($Width * $Scale), ($Height * $Scale), (96 * $Scale), (96 * $Scale),
    [System.Windows.Media.PixelFormats]::Pbgra32)
  $rtbV.Render($root)
  $pw = $rtbV.PixelWidth
  $ph = $rtbV.PixelHeight
  $buf = New-Object 'byte[]' ($pw * $ph * 4)
  $rtbV.CopyPixels($buf, $pw * 4, 0)

  function Get-Lum([int]$x, [int]$y) {
    if ($x -lt 0 -or $y -lt 0 -or $x -ge $pw -or $y -ge $ph) { return -1 }
    $i = ($y * $pw + $x) * 4
    return 0.2126 * $buf[$i + 2] + 0.7152 * $buf[$i + 1] + 0.0722 * $buf[$i]
  }

  $bad   = 0
  $total = 0
  $stack = New-Object System.Collections.Stack
  $stack.Push(@($draftEl, 0))
  while ($stack.Count -gt 0) {
    $item = $stack.Pop()
    $node = $item[0]
    if ($null -eq $node) { continue }
    if ($node -is [System.Windows.Controls.TextBlock] -and $node.ActualWidth -gt 0 -and $node.ActualHeight -gt 0) {
      try { $pt = $node.TranslatePoint([System.Windows.Point]::new(0,0), $root) } catch { $pt = $null }
      if ($null -ne $pt) {
        $x0 = [int]($pt.X * $Scale); $y0 = [int]($pt.Y * $Scale)
        $x1 = [int](($pt.X + $node.ActualWidth) * $Scale); $y1 = [int](($pt.Y + $node.ActualHeight) * $Scale)
        # 背景亮度：盒外左侧 4px
        $bg = Get-Lum ([math]::Max(0, $x0 - 6)) ([int](($y0 + $y1) / 2))
        if ($bg -lt 0) { $bg = 255 }
        $inkCount = 0; $minIx = 99999; $maxIx = -1; $minIy = 99999; $maxIy = -1; $tot = 0
        for ($y = $y0; $y -lt $y1; $y++) {
          for ($x = $x0; $x -lt $x1; $x++) {
            $l = Get-Lum $x $y
            if ($l -lt 0) { continue }
            $tot++
            if ([math]::Abs($l - $bg) -gt 40) {
              $inkCount++
              if ($x -lt $minIx) { $minIx = $x }
              if ($x -gt $maxIx) { $maxIx = $x }
              if ($y -lt $minIy) { $minIy = $y }
              if ($y -gt $maxIy) { $maxIy = $y }
            }
          }
        }
        $total++
        $txt = $node.Text
        if ($txt.Length -gt 24) { $txt = $txt.Substring(0,24) + '…' }
        if ($inkCount -eq 0) {
          Write-Output ("  !! NO INK   '{0}'  box={1}x{2} @ {3},{4}" -f $txt, [int]$node.ActualWidth, [int]$node.ActualHeight, [int]$pt.X, [int]$pt.Y)
          $bad++
        }
      }
    }
    $cnt = [System.Windows.Media.VisualTreeHelper]::GetChildrenCount($node)
    for ($i = $cnt - 1; $i -ge 0; $i--) {
      $stack.Push(@([System.Windows.Media.VisualTreeHelper]::GetChild($node, $i), 0))
    }
  }
  Write-Output ("---- text blocks checked: $total, problems: $bad")
  return
}

if ($Audit) {
  $warn  = 0
  $stack = New-Object System.Collections.Stack
  $stack.Push(@($draftEl, 0))
  while ($stack.Count -gt 0) {
    $item  = $stack.Pop()
    $node  = $item[0]
    $depth = [int]$item[1]
    if ($null -eq $node) { continue }
    $pad = ' ' * ($depth * 2)
    if ($node -is [System.Windows.FrameworkElement]) {
      $nm = ''
      if ($node.Name) { $nm = ' #' + $node.Name }
      $tn = $node.GetType().Name
      try { $pt = $node.TranslatePoint([System.Windows.Point]::new(0,0), $draftEl) } catch { $pt = $null }
      if ($null -ne $pt -and $node.ActualWidth -gt 0 -and $node.ActualHeight -gt 0) {
        $lbl = ''
        if ($node -is [System.Windows.Controls.TextBlock]) { $lbl = ' | ' + $node.Text }
        Write-Output ("$pad$tn$nm  {0:N0}x{1:N0} @ {2:N0},{3:N0}$lbl" -f $node.ActualWidth, $node.ActualHeight, $pt.X, $pt.Y)
        if ($pt.X + $node.ActualWidth -gt $draftEl.ActualWidth + 1 -or $pt.Y + $node.ActualHeight -gt $draftEl.ActualHeight + 1) {
          Write-Output ("$pad  !! OVERFLOW right={0:N0} bottom={1:N0}" -f ($pt.X + $node.ActualWidth), ($pt.Y + $node.ActualHeight))
          $warn++
        }
        if ($node -is [System.Windows.Controls.TextBlock] -and $node.TextWrapping -eq 'NoWrap' -and $node.TextTrimming -eq 'None' -and ($node.DesiredSize.Width - $node.Margin.Left - $node.Margin.Right) -gt $node.ActualWidth + 1) {
          Write-Output ("$pad  !! TEXT CLIPPED desired={0:N0} actual={1:N0}" -f $node.DesiredSize.Width, $node.ActualWidth)
          $warn++
        }
      }
    }
    $cnt = [System.Windows.Media.VisualTreeHelper]::GetChildrenCount($node)
    for ($i = $cnt - 1; $i -ge 0; $i--) {
      $stack.Push(@([System.Windows.Media.VisualTreeHelper]::GetChild($node, $i), ($depth + 1)))
    }
  }
  Write-Output "---- warnings: $warn"
  return
}

$rtb = New-Object -TypeName System.Windows.Media.Imaging.RenderTargetBitmap -ArgumentList @(
  ($Width * $Scale), ($Height * $Scale), (96 * $Scale), (96 * $Scale),
  [System.Windows.Media.PixelFormats]::Pbgra32)
$rtb.Render($root)

$enc = New-Object System.Windows.Media.Imaging.PngBitmapEncoder
$enc.Frames.Add([System.Windows.Media.Imaging.BitmapFrame]::Create($rtb))
$outPath = if ([System.IO.Path]::IsPathRooted($Output)) { $Output } else { [System.IO.Path]::GetFullPath((Join-Path (Get-Location) $Output)) }
$fs = [System.IO.File]::Create($outPath)
$enc.Save($fs)
$fs.Close()

Write-Output "OK $outPath"
