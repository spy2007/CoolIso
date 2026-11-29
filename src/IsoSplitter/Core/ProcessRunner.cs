using System.Diagnostics;
using System.Text;

namespace IsoSplitter.Core;

/// <summary>
/// 统一的外部控制台命令执行器：流式回调 stdout/stderr、支持取消、返回退出码。
/// 所有 DISM / Mount-DiskImage / oscdimg 调用都经由此类（见 PDR §FR7 日志、NFR5 心跳进度）。
/// </summary>
public sealed class ProcessRunner
{
    public sealed record Result(int ExitCode, string StdOut, string StdErr)
    {
        public bool Success => ExitCode == 0;
    }

    /// <summary>逐行输出回调（stdout 与 stderr 合并，供界面日志区显示）。</summary>
    public event Action<string>? LineOutput;

    public async Task<Result> RunAsync(
        string fileName,
        IEnumerable<string> args,
        string? workingDirectory = null,
        IProgress<int>? percent = null,
        CancellationToken ct = default,
        bool throwOnNonZero = false)
    {
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            WorkingDirectory = workingDirectory ?? Environment.CurrentDirectory,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        LineOutput?.Invoke($"$ {fileName} {string.Join(' ', args)}");

        using var proc = new Process { StartInfo = psi };
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();

        proc.OutputDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            stdout.AppendLine(e.Data);
            LineOutput?.Invoke(e.Data);
        };
        proc.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            stderr.AppendLine(e.Data);
            LineOutput?.Invoke(e.Data);
        };

        try
        {
            if (!proc.Start())
                throw new InvalidOperationException($"无法启动进程：{fileName}");
        }
        catch (Exception ex)
        {
            LineOutput?.Invoke($"! 启动失败: {ex.Message}");
            return new Result(-1, "", ex.Message);
        }

        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();

        // percent 由调用方在命令输出解析中驱动；此处仅提供取消轮询。
        try
        {
            await proc.WaitForExitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { /* best effort */ }
            LineOutput?.Invoke("! 已取消");
            throw;
        }

        var result = new Result(proc.ExitCode, stdout.ToString(), stderr.ToString());
        if (throwOnNonZero && !result.Success)
            throw new CommandFailedException(fileName, proc.ExitCode, result);
        return result;
    }
}

public sealed class CommandFailedException : Exception
{
    public int ExitCode { get; }
    public ProcessRunner.Result Result { get; }

    public CommandFailedException(string file, int exitCode, ProcessRunner.Result r)
        : base($"{file} 执行失败（退出码 {exitCode}）：{r.StdErr}")
    {
        ExitCode = exitCode;
        Result = r;
    }
}
