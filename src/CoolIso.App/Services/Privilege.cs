using System;
using System.Diagnostics;
using System.Security.Principal;

namespace CoolIso.App.Services;

/// <summary>管理员权限检测与提权重启。</summary>
public static class Privilege
{
    public static bool IsElevated()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// 以管理员身份重新启动自身，并把当前已选的镜像与输出目录带过去。
    /// 成功返回 true（调用方应随后退出）。
    ///
    /// 为什么要带参数：提权后是全新进程，如果不传，用户必须重新选一遍文件和目录 ——
    /// 而这正好发生在他刚点完「开始拆分」的时候。
    /// </summary>
    public static bool RelaunchElevated(string? sourceIso = null, string? outputDir = null)
    {
        try
        {
            string exe = Environment.ProcessPath
                         ?? Process.GetCurrentProcess().MainModule?.FileName
                         ?? throw new InvalidOperationException("无法定位当前可执行文件");

            var psi = new ProcessStartInfo
            {
                FileName = exe,
                UseShellExecute = true,
                Verb = "runas"
            };

            // 透传调试参数（--demo / --theme / --probe）
            foreach (var a in Environment.GetCommandLineArgs()[1..])
            {
                if (a.StartsWith("--demo=", StringComparison.OrdinalIgnoreCase)) continue;
                if (a.StartsWith("--probe=", StringComparison.OrdinalIgnoreCase)) continue;
                if (a.StartsWith("--theme=", StringComparison.OrdinalIgnoreCase)) continue;
                if (a.Equals("--autostart", StringComparison.OrdinalIgnoreCase)) continue;
                psi.ArgumentList.Add(a);
            }

            // 带上用户已做的选择
            if (!string.IsNullOrWhiteSpace(sourceIso))
            {
                psi.ArgumentList.Add($"--probe={sourceIso}");
                psi.ArgumentList.Add("--autostart");
            }

            if (!string.IsNullOrWhiteSpace(outputDir))
                psi.ArgumentList.Add($"--output={outputDir}");

            Process.Start(psi);
            return true;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // 用户在 UAC 上点了「否」
            return false;
        }
    }
}
