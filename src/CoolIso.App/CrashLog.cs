using System;
using System.IO;
using System.Text;

namespace CoolIso.App;

/// <summary>
/// 崩溃与异常日志。
///
/// 目的：应用崩溃时用户只会看到窗口消失，没有任何线索。
/// 把异常写到固定位置，出问题时有据可查。
/// </summary>
internal static class CrashLog
{
    private static readonly object Gate = new();

    /// <summary>%LOCALAPPDATA%\CoolIso\crash.log</summary>
    public static string FilePath
    {
        get
        {
            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "CoolIso");
            return Path.Combine(dir, "crash.log");
        }
    }

    public static void Write(string context, Exception? ex)
    {
        if (ex is null) return;

        try
        {
            lock (Gate)
            {
                string path = FilePath;
                string? dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

                var sb = new StringBuilder();
                sb.AppendLine("────────────────────────────────────────");
                sb.AppendLine($"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {context}");
                sb.AppendLine($"进程: {Environment.ProcessPath}");
                sb.AppendLine($"版本: {typeof(CrashLog).Assembly.GetName().Version}");
                sb.AppendLine($"线程: {Environment.CurrentManagedThreadId}  UI: {IsUiThread()}");
                sb.AppendLine(ex.ToString());
                sb.AppendLine();

                File.AppendAllText(path, sb.ToString(), new UTF8Encoding(false));
            }
        }
        catch (Exception)
        {
            // 写日志本身失败时不能再次抛出，否则会递归崩溃
        }
    }

    private static bool IsUiThread()
    {
        try
        {
            var queue = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
            return queue is not null && queue.HasThreadAccess;
        }
        catch (Exception)
        {
            return false;
        }
    }
}
