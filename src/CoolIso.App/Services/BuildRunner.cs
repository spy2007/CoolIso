using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CoolIso.App.Models;
namespace CoolIso.App.Services;

/// <summary>
/// 驱动 <c>Build-SplitDiscs.ps1</c>，把 stdout 中的结构化事件翻译成回调。
///
/// 为什么不让 UI 自己实现拆分逻辑：脚本里那套 DISM / IMAPI2 / UDF 的处理
/// 是经过实测验证的（见 docs/PDR.md），重写一遍等于把所有坑再踩一次。
/// UI 只负责「收集参数 + 展示进度」，执行仍交给脚本。
/// </summary>
public sealed class BuildRunner
{
    private Process? _process;

    // 脚本异常退出时，真正的原因通常在 stderr，容器里只留最后若干行
    private readonly List<string> _stderrTail = new();
    private readonly object _stderrGate = new();

    public event Action<BuildEvent>? EventReceived;
    public event Action<string>? LogReceived;
    public event Action<int>? Exited;

    /// <summary>把 stderr 尾部整理成一句可读的错误原因（没有则返回 null）。</summary>
    public string? GetErrorSummary()
    {
        string[] lines;
        lock (_stderrGate)
        {
            if (_stderrTail.Count == 0) return null;
            lines = _stderrTail.ToArray();
        }

        // 优先找 PowerShell 的错误消息行（形如 "Mount-DiskImage : Access is denied."）
        foreach (var raw in lines)
        {
            string line = raw.Trim();
            if (line.Length == 0) continue;
            if (line.StartsWith("+", StringComparison.Ordinal)) continue;
            if (line.Contains("CategoryInfo", StringComparison.Ordinal)) continue;
            if (line.Contains("FullyQualifiedErrorId", StringComparison.Ordinal)) continue;
            if (line.StartsWith("所在位置", StringComparison.Ordinal)) continue;
            if (line.StartsWith("At ", StringComparison.Ordinal)) continue;

            int colon = line.IndexOf(" : ", StringComparison.Ordinal);
            if (colon > 0 && colon < 120)
                return line.Substring(colon + 3).Trim();

            if (line.Length > 3) return line;
        }

        return lines.Length > 0 ? lines[^1].Trim() : null;
    }

    public bool IsRunning => _process is { HasExited: false };

    /// <summary>脚本所在目录：优先用 App 同级 tools，其次向上找仓库布局。</summary>
    public static string ResolveToolsDir()
    {
        var baseDir = AppContext.BaseDirectory;

        // 1) 便携版布局：exe 同级的 tools\
        var local = Path.Combine(baseDir, "tools");
        if (File.Exists(Path.Combine(local, "Build-SplitDiscs.ps1"))) return local;

        // 2) 开发布局：从 exe 目录往上找 tools\Build-SplitDiscs.ps1
        var dir = new DirectoryInfo(baseDir);
        for (int i = 0; i < 8 && dir is not null; i++, dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "tools");
            if (File.Exists(Path.Combine(candidate, "Build-SplitDiscs.ps1")))
                return candidate;
        }

        return local;
    }

    public async Task<int> RunAsync(BuildOptions options, CancellationToken token)
    {
        string toolsDir = ResolveToolsDir();
        string script = Path.Combine(toolsDir, "Build-SplitDiscs.ps1");

        if (!File.Exists(script))
            throw new FileNotFoundException($"找不到构建脚本：{script}");

        var psi = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = toolsDir
        };

        psi.ArgumentList.Add("-NoProfile");
        psi.ArgumentList.Add("-ExecutionPolicy");
        psi.ArgumentList.Add("Bypass");
        psi.ArgumentList.Add("-File");
        psi.ArgumentList.Add(script);
        psi.ArgumentList.Add("-SourceIso");
        psi.ArgumentList.Add(options.SourceIso);
        psi.ArgumentList.Add("-OutputDir");
        psi.ArgumentList.Add(options.OutputDir);
        psi.ArgumentList.Add("-DiscSizeGiB");
        psi.ArgumentList.Add(options.DiscSizeGiB.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture));
        if (options.KeepWork) psi.ArgumentList.Add("-KeepWork");

        // 让脚本切到 UTF-8 并把事件开关打开
        psi.Environment["COOLISO_EVENT_STREAM"] = "1";
        psi.Environment["PYTHONIOENCODING"] = "utf-8";

        var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
        _process = proc;

        // 清掉上一轮的 stderr 残留，否则失败页可能显示上一次构建的原因
        lock (_stderrGate) { _stderrTail.Clear(); }

        OpenLogFile(options.OutputDir);

        var done = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);

        proc.OutputDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            Dispatch(e.Data);
        };
        proc.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            // 记下最后几行 stderr：脚本以异常退出时，真正的原因通常只在这里，
            // stdout 上往往什么都没有。失败页据此给出可读原因，而不是「退出码 1」。
            lock (_stderrGate)
            {
                _stderrTail.Add(e.Data);
                while (_stderrTail.Count > 20) _stderrTail.RemoveAt(0);
            }
            Diagnostics.Trace("stderr: " + e.Data);
            Raise(() => LogReceived?.Invoke(e.Data));
        };
        proc.Exited += (_, _) =>
        {
            Diagnostics.Trace($"进程退出 code={proc.ExitCode}");
            done.TrySetResult(proc.ExitCode);
        };

        Diagnostics.Trace($"启动: {psi.FileName} 参数=[{string.Join(" ", psi.ArgumentList)}] 工作目录={psi.WorkingDirectory}");
        proc.Start();
        Diagnostics.Trace("proc.Start() 成功");
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();

        using var reg = token.Register(() =>
        {
            try
            {
                if (!proc.HasExited) proc.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
        });

        int code = await done.Task.ConfigureAwait(false);
        CloseLogFile();
        Raise(() => Exited?.Invoke(code));
        return code;
    }

    private void Dispatch(string line)
    {
        // 完整日志落盘：界面只渲染最后若干行，但排错需要全量
        WriteLogLine(line);

        var evt = BuildEvent.TryParse(line);
        if (evt is not null)
        {
            Raise(() => EventReceived?.Invoke(evt));
            return;
        }

        // 非事件行 = 人类可读日志
        if (!string.IsNullOrWhiteSpace(line))
            Raise(() => LogReceived?.Invoke(line));
    }

    /// <summary>
    /// 订阅方抛异常不能把回调线程（线程池）带崩 —— 那会直接终止进程。
    /// </summary>
    private static void Raise(Action action)    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            CrashLog.Write("构建事件订阅者异常", ex);
        }
    }

    // ───────────────────────── 日志文件 ─────────────────────────

    private StreamWriter? _logWriter;
    private readonly object _logGate = new();

    /// <summary>本次构建的完整日志路径。</summary>
    public string? LogFilePath { get; private set; }

    private void OpenLogFile(string outputDir)
    {
        try
        {
            // 日志写在输出目录根，**不能**放进 _work：
            // 不保留中间文件时整个 _work 会被删除，日志必须活下来。
            Directory.CreateDirectory(outputDir);

            LogFilePath = Path.Combine(outputDir, "build.log");
            _logWriter = new StreamWriter(LogFilePath, append: false, new UTF8Encoding(false))
            {
                AutoFlush = true
            };
            _logWriter.WriteLine($"# CoolIso 构建日志  {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logWriter = null;
            LogFilePath = null;
        }
    }

    private void WriteLogLine(string line)
    {
        var writer = _logWriter;
        if (writer is null) return;

        try
        {
            lock (_logGate)
            {
                writer.WriteLine(line);
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // 写盘失败不该影响构建流程
        }
    }

    private void CloseLogFile()
    {
        try
        {
            lock (_logGate)
            {
                _logWriter?.Flush();
                _logWriter?.Dispose();
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
        }
        finally
        {
            _logWriter = null;
        }
    }

    public void Cancel()
    {
        try
        {
            if (_process is { HasExited: false })
                _process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
    }
}
