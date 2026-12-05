param(
  [Parameter(Mandatory)][string]$Exe,
  [string]$OutPng = '',
  [int]$WaitSec = 10,
  [string]$SendKeys = '',
  [string]$AppArgs = ''
)

Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms

$sig = @'
using System;
using System.Runtime.InteropServices;
using System.Text;
public class Win32Cap {
  [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
  public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
  [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hWnd);
  [DllImport("user32.dll")] public static extern int GetWindowTextLength(IntPtr hWnd);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetWindowText(IntPtr hWnd, StringBuilder s, int n);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT r);
  [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr hWnd, IntPtr hdc, uint flags);
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
  [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
  [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }

  public static IntPtr FindMain(uint pid) {
    IntPtr found = IntPtr.Zero;
    EnumWindows((h, l) => {
      uint p; GetWindowThreadProcessId(h, out p);
      if (p == pid && IsWindowVisible(h) && GetWindowTextLength(h) > 0) {
        RECT r; GetWindowRect(h, out r);
        if ((r.Right - r.Left) > 200 && (r.Bottom - r.Top) > 150) { found = h; return false; }
      }
      return true;
    }, IntPtr.Zero);
    return found;
  }
}
'@
Add-Type -TypeDefinition $sig
[Win32Cap]::SetProcessDPIAware() | Out-Null

if ($AppArgs -ne '') {
  $proc = Start-Process $Exe -ArgumentList $AppArgs -PassThru
} else {
  $proc = Start-Process $Exe -PassThru
}
Start-Sleep -Seconds $WaitSec

if ($proc.HasExited) {
  Write-Output "EXITED early, code=$($proc.ExitCode)"
  exit 1
}

$h = [Win32Cap]::FindMain([uint32]$proc.Id)
if ($h -eq [IntPtr]::Zero) {
  Write-Output "NO VISIBLE WINDOW (process alive)"
  $proc.Kill()
  exit 2
}

if ($SendKeys -ne '') {
  [Win32Cap]::SetForegroundWindow($h) | Out-Null
  Start-Sleep -Milliseconds 400
  [System.Windows.Forms.SendKeys]::SendWait($SendKeys)
  Start-Sleep -Seconds 2
}

$sb = New-Object System.Text.StringBuilder 512
[Win32Cap]::GetWindowText($h, $sb, 512) | Out-Null
$r = New-Object Win32Cap+RECT
[Win32Cap]::GetWindowRect($h, [ref]$r) | Out-Null
$w = $r.Right - $r.Left
$hgt = $r.Bottom - $r.Top
Write-Output "WINDOW title='$($sb.ToString())' size=${w}x${hgt}"

if ($OutPng -ne '') {
  $bmp = New-Object System.Drawing.Bitmap($w, $hgt)
  $g = [System.Drawing.Graphics]::FromImage($bmp)
  $hdc = $g.GetHdc()
  $ok = [Win32Cap]::PrintWindow($h, $hdc, 2)
  $g.ReleaseHdc($hdc)
  $g.Dispose()
  $bmp.Save($OutPng, [System.Drawing.Imaging.ImageFormat]::Png)

  $colors = @{}
  for ($y = 0; $y -lt $hgt; $y += 3) {
    for ($x = 0; $x -lt $w; $x += 3) {
      $c = $bmp.GetPixel($x, $y)
      $k = "$($c.R),$($c.G),$($c.B)"
      if ($colors.ContainsKey($k)) { $colors[$k]++ } else { $colors[$k] = 1 }
    }
  }
  $bmp.Dispose()
  Write-Output "printWindow=$ok distinctColors=$($colors.Count)"
  $top = $colors.GetEnumerator() | Sort-Object Value -Descending | Select-Object -First 6
  foreach ($t in $top) { Write-Output ("   {0} x{1}" -f $t.Key, $t.Value) }
}

$proc.Kill()
Write-Output "DONE"
