using System;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace CoolIso.App;

/// <summary>
/// 轻量诊断输出（仅用于开发期定位问题）。
///
/// 与 <see cref="CrashLog"/> 分开：这里记录的是流程节点，不是异常。
/// 仅在设置了环境变量 <c>COOLISO_DIAG=1</c> 时才写文件，正常使用零开销。
/// </summary>
internal static class Diagnostics
{
    private static readonly object Gate = new();
    private static readonly bool Enabled =
        string.Equals(Environment.GetEnvironmentVariable("COOLISO_DIAG"), "1", StringComparison.Ordinal);

    /// <summary>与 exe 同目录的 CoolIso-diagnostics.log。</summary>
    public static string FilePath =>
        Path.Combine(AppContext.BaseDirectory, "CoolIso-diagnostics.log");

    public static void Trace(string message)
    {
        if (!Enabled) return;

        try
        {
            lock (Gate)
            {
                var st = new StackTrace(1, false);
                string caller = st.GetFrame(0)?.GetMethod()?.Name ?? "-";

                File.AppendAllText(
                    FilePath,
                    $"[{DateTime.Now:HH:mm:ss.fff}] [T{Environment.CurrentManagedThreadId}] [{caller}] {message}{Environment.NewLine}",
                    new UTF8Encoding(false));
            }
        }
        catch (Exception)
        {
            // 诊断输出失败绝不影响主流程
        }
    }
}

