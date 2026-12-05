param(
  [Parameter(Mandatory)][string]$Exe,
  [string]$AppArgs = '',
  [int]$WaitSec = 8
)

Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Drawing

$proc = if ($AppArgs -ne '') {
  Start-Process $Exe -ArgumentList $AppArgs -PassThru
} else {
  Start-Process $Exe -PassThru
}
Start-Sleep -Seconds $WaitSec

if ($proc.HasExited) { Write-Output "EXITED code=$($proc.ExitCode)"; exit 1 }

$root = [System.Windows.Automation.AutomationElement]::RootElement
$cond = New-Object System.Windows.Automation.PropertyCondition(
  [System.Windows.Automation.AutomationElement]::ProcessIdProperty, $proc.Id)
$win = $root.FindFirst([System.Windows.Automation.TreeScope]::Children, $cond)
if ($null -eq $win) { Write-Output 'NO UIA WINDOW'; $proc.Kill(); exit 2 }

$wr = $win.Current.BoundingRectangle
$W = [int]$wr.Width; $H = [int]$wr.Height

# 截取整窗
$bmp = New-Object System.Drawing.Bitmap($W, $H)
$g = [System.Drawing.Graphics]::FromImage($bmp)
$hdc = $g.GetHdc()
$sig = @'
using System;
using System.Runtime.InteropServices;
public class PW {
  [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint f);
}
'@
Add-Type -TypeDefinition $sig -ErrorAction SilentlyContinue
[PW]::PrintWindow($win.Current.NativeWindowHandle, $hdc, 2) | Out-Null
$g.ReleaseHdc($hdc); $g.Dispose()

# 收集文本元素
$all = $win.FindAll([System.Windows.Automation.TreeScope]::Descendants,
  [System.Windows.Automation.Condition]::TrueCondition)

$checked = 0; $noInk = 0
$problems = @()

foreach ($el in $all) {
  try {
    $name = $el.Current.Name
    if ([string]::IsNullOrWhiteSpace($name)) { continue }
    if ($name.Length -gt 60) { continue }   # 跳过整块日志
    $ct = $el.Current.ControlType.ProgrammaticName
    if ($ct -notmatch 'Text|Button|CheckBox|RadioButton') { continue }

    $r = $el.Current.BoundingRectangle
    if ($r.Width -lt 4 -or $r.Height -lt 4) { continue }

    $x0 = [int]($r.X - $wr.X); $y0 = [int]($r.Y - $wr.Y)
    $x1 = [int]($x0 + $r.Width); $y1 = [int]($y0 + $r.Height)
    if ($x0 -lt 0 -or $y0 -lt 0 -or $x1 -gt $W -or $y1 -gt $H) { continue }

    # 背景亮度：取框左侧 8px（控件内部，不是窗口外）
    $bg = 128.0
    $bx = [math]::Max(0, $x0 - 8)
    $c = $bmp.GetPixel($bx, [int](($y0 + $y1) / 2))
    $bg = 0.2126 * $c.R + 0.7152 * $c.G + 0.0722 * $c.B

    $ink = 0
    for ($y = $y0; $y -lt $y1; $y++) {
      for ($x = $x0; $x -lt $x1; $x++) {
        $p = $bmp.GetPixel($x, $y)
        $l = 0.2126 * $p.R + 0.7152 * $p.G + 0.0722 * $p.B
        if ([math]::Abs($l - $bg) -gt 40) { $ink++ }
      }
    }

    $checked++
    if ($ink -eq 0) {
      $noInk++
      $short = if ($name.Length -gt 24) { $name.Substring(0, 24) + '…' } else { $name }
      $problems += "  NO INK  '$short'  box=${x1}-$x0 x $($y1-$y0) bg=$([math]::Round($bg))"
    }
  } catch { }
}

Write-Output "args='$AppArgs' size=${W}x${H} checked=$checked noInk=$noInk"
foreach ($p in $problems) { Write-Output $p }

$bmp.Dispose()
$proc.Kill()
Write-Output 'DONE'
