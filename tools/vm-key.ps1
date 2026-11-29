# 强制把 VMware 窗口置顶，并向虚拟机发送按键（不依赖前台窗口猜测）
param(
    [byte]$VirtualKey = 0x20,   # 0x20 = 空格
    [int]$Repeat = 1,
    [switch]$Capture,
    [string]$OutPath = 'C:\vmdisc1\vm.png'
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

Add-Type @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Drawing;

public class VmCtl {
    public delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc f, IntPtr l);
    [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr p, EnumProc f, IntPtr l);
    [DllImport("user32.dll")] public static extern int GetWindowTextW(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] public static extern int GetClassNameW(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern void mouse_event(uint f, uint x, uint y, uint d, UIntPtr e);
    [DllImport("user32.dll")] public static extern uint SendInput(uint n, INPUT[] p, int sz);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int c);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool AttachThreadInput(uint a, uint b, bool attach);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern IntPtr SetFocus(IntPtr h);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, IntPtr l);

    public struct RECT { public int L, T, R, B; }
    public struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }
    public struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }
    public struct HARDWAREINPUT { public uint uMsg; public ushort wParamL, wParamH; }
    [StructLayout(LayoutKind.Explicit)]
    public struct INPUT {
        [FieldOffset(0)] public uint type;
        [FieldOffset(4)] public MOUSEINPUT mi;
        [FieldOffset(4)] public KEYBDINPUT ki;
        [FieldOffset(4)] public HARDWAREINPUT hi;
    }

    public static IntPtr MainWindow(uint pid) {
        IntPtr best = IntPtr.Zero; int bestArea = 0;
        EnumWindows((h, l) => {
            uint p; GetWindowThreadProcessId(h, out p);
            if (p != pid || !IsWindowVisible(h)) return true;
            RECT r; GetWindowRect(h, out r);
            int a = (r.R - r.L) * (r.B - r.T);
            if (a > bestArea) { bestArea = a; best = h; }
            return true;
        }, IntPtr.Zero);
        return best;
    }

    public static int[] Rect(IntPtr h) { RECT r; GetWindowRect(h, out r); return new[]{ r.L, r.T, r.R - r.L, r.B - r.T }; }

    // 真正把窗口带到前台：先 TOPMOST，再普通 Z 序，再强制前台
    public static void ForceFront(IntPtr h) {
        ShowWindow(h, 9);
        SetWindowPos(h, (IntPtr)(-1), 0, 0, 0, 0, 0x0001 | 0x0002);   // HWND_TOPMOST, NOSIZE|NOMOVE
        SetWindowPos(h, (IntPtr)(-2), 0, 0, 0, 0, 0x0001 | 0x0002);   // HWND_NOTOPMOST
        SetForegroundWindow(h);
    }

    public static void ClickAt(int x, int y) {
        SetCursorPos(x, y);
        System.Threading.Thread.Sleep(120);
        mouse_event(0x0002, 0, 0, 0, UIntPtr.Zero);   // LEFTDOWN
        System.Threading.Thread.Sleep(60);
        mouse_event(0x0004, 0, 0, 0, UIntPtr.Zero);   // LEFTUP
    }

    public static void Key(ushort vk) {
        var down = new INPUT[1];
        down[0].type = 1; down[0].ki.wVk = vk;
        SendInput(1, down, Marshal.SizeOf(typeof(INPUT)));
        System.Threading.Thread.Sleep(70);
        var up = new INPUT[1];
        up[0].type = 1; up[0].ki.wVk = vk; up[0].ki.dwFlags = 0x0002;   // KEYEVENTF_KEYUP
        SendInput(1, up, Marshal.SizeOf(typeof(INPUT)));
    }

    public static string ForeTitle() {
        var h = GetForegroundWindow();
        var sb = new StringBuilder(256);
        GetWindowTextW(h, sb, 256);
        return sb.ToString();
    }
}
'@ -ReferencedAssemblies System.Drawing

$proc = Get-Process vmware -ErrorAction SilentlyContinue | Where-Object MainWindowTitle | Select-Object -First 1
if (-not $proc) { Write-Error "无 VMware 窗口"; exit 1 }

$h = [VmCtl]::MainWindow([uint32]$proc.Id)
if ($h -eq [IntPtr]::Zero) { Write-Error "无可见主窗口"; exit 1 }

$r = [VmCtl]::Rect($h)
$cx = $r[0] + [int]($r[2] / 2)
$cy = $r[1] + [int]($r[3] / 2)

[VmCtl]::ForceFront($h)
Start-Sleep -Milliseconds 900

# 先把鼠标点进虚拟机画面，确保键盘焦点在 VM 上
[VmCtl]::ClickAt($cx, $cy)
Start-Sleep -Milliseconds 500

for ($i = 0; $i -lt $Repeat; $i++) {
    [VmCtl]::Key([uint16]$VirtualKey)
    Start-Sleep -Milliseconds 250
}

$fg = [VmCtl]::ForeTitle()
Write-Host ("前台窗口: {0}" -f $fg)
Write-Host ("已发送 {0} 次按键 (VK=0x{1:X2})" -f $Repeat, $VirtualKey)

if ($Capture) {
    Start-Sleep -Milliseconds 800
    [VmCtl]::ForceFront($h)
    Start-Sleep -Milliseconds 600
    $r2 = [VmCtl]::Rect($h)
    $bmp = New-Object System.Drawing.Bitmap $r2[2], $r2[3]
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.CopyFromScreen($r2[0], $r2[1], 0, 0, $bmp.Size)
    $bmp.Save($OutPath, [System.Drawing.Imaging.ImageFormat]::Png)
    $g.Dispose(); $bmp.Dispose()
    Write-Host ("截图: {0} ({1:N0} 字节)" -f $OutPath, (Get-Item $OutPath).Length)
}