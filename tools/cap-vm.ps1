# 抓取 VMware 虚拟机显示区（不依赖 PrintWindow，直接抓屏 + 前台置顶）
param(
    [Parameter(Mandatory = $true)][string]$OutPath,
    [int]$TitleMatch = 0
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing, System.Windows.Forms

Add-Type @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

public class VmWin {
    public delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc f, IntPtr l);
    [DllImport("user32.dll")] public static extern int GetWindowTextW(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] public static extern int GetClassNameW(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int c);
    [DllImport("user32.dll")] public static extern bool BringWindowToTop(IntPtr h);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    public struct RECT { public int L, T, R, B; }

    // 找最大的可见窗口（VMware 主窗口）
    public static IntPtr FindBiggest(uint pid) {
        IntPtr best = IntPtr.Zero; int bestArea = 0;
        EnumWindows((h, l) => {
            uint p; GetWindowThreadProcessId(h, out p);
            if (p != pid) return true;
            if (!IsWindowVisible(h)) return true;
            RECT r; GetWindowRect(h, out r);
            int area = (r.R - r.L) * (r.B - r.T);
            if (area > bestArea) { bestArea = area; best = h; }
            return true;
        }, IntPtr.Zero);
        return best;
    }
    public static int[] Rect(IntPtr h) {
        RECT r; GetWindowRect(h, out r);
        return new int[] { r.L, r.T, r.R - r.L, r.B - r.T };
    }
    public static void Front(IntPtr h) {
        ShowWindow(h, 9);                    // SW_RESTORE
        SetWindowPos(h, (IntPtr)(-1), 0,0,0,0, 0x0001|0x0002);  // HWND_TOPMOST, NOSIZE|NOMOVE
        BringWindowToTop(h);
        SetForegroundWindow(h);
    }
}
'@ -ReferencedAssemblies System.Drawing

$proc = Get-Process vmware -ErrorAction SilentlyContinue | Select-Object -First 1
if (-not $proc) { Write-Error "找不到 VMware 主窗口"; exit 1 }

$h = [VmWin]::FindBiggest([uint32]$proc.Id)
if ($h -eq [IntPtr]::Zero) { Write-Error "找不到可见窗口"; exit 1 }

[VmWin]::Front($h)
Start-Sleep -Milliseconds 1500

$r = [VmWin]::Rect($h)
Write-Host ("窗口: {0},{1} {2}x{3}" -f $r[0], $r[1], $r[2], $r[3])

$bmp = New-Object System.Drawing.Bitmap $r[2], $r[3]
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.CopyFromScreen($r[0], $r[1], 0, 0, $bmp.Size)
$bmp.Save($OutPath, [System.Drawing.Imaging.ImageFormat]::Png)
$g.Dispose(); $bmp.Dispose()

Write-Host ("已保存: {0} ({1:N0} 字节)" -f $OutPath, (Get-Item $OutPath).Length)