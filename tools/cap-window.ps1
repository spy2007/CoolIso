# 用 PrintWindow 抓取指定窗口内容（不需要窗口在前台，不受遮挡影响）
param(
    [Parameter(Mandatory = $true)][long]$Hwnd,
    [Parameter(Mandatory = $true)][string]$OutPath
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

Add-Type @'
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

public class Cap {
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int c);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool UpdateWindow(IntPtr h);
    public struct RECT { public int L, T, R, B; }

    public static bool Capture(IntPtr hwnd, string path) {
        RECT r;
        if (!GetWindowRect(hwnd, out r)) return false;
        int w = r.R - r.L, h = r.B - r.T;
        if (w <= 0 || h <= 0) return false;

        // PrintWindow 需要窗口已渲染；先确保它显示
        ShowWindow(hwnd, 5);   // SW_SHOW
        UpdateWindow(hwnd);

        using (var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb)) {
            using (var g = Graphics.FromImage(bmp)) {
                IntPtr hdc = g.GetHdc();
                // 0x2 = PW_RENDERFULLCONTENT，对 GPU 渲染窗口更可靠
                bool ok = PrintWindow(hwnd, hdc, 0x2);
                g.ReleaseHdc(hdc);
                if (!ok) {
                    hdc = g.GetHdc();
                    ok = PrintWindow(hwnd, hdc, 0);
                    g.ReleaseHdc(hdc);
                }
                if (!ok) return false;
            }
            bmp.Save(path, ImageFormat.Png);
        }
        return true;
    }
}
'@ -ReferencedAssemblies System.Drawing

if ([Cap]::Capture([IntPtr]$Hwnd, $OutPath)) {
    Write-Host "已保存: $OutPath  ({0:N0} 字节)" -f (Get-Item $OutPath).Length
} else {
    Write-Error "PrintWindow 失败"
    exit 1
}