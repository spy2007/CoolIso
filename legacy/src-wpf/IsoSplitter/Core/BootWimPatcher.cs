using System.IO;

namespace IsoSplitter.Core;

/// <summary>
/// FR6：向 boot.wim 的安装程序环境（索引 2，Windows Setup）注入 winpeshl.ini，
/// 使 disc1 开机进入 PE 后自动拉起经典 setup.exe。
///
/// 背景（实测于官方 Windows 10 22H2 x64 ISO 的 boot.wim）：
///   - 索引 1 = "Microsoft Windows PE (x64)"
///   - 索引 2 = "Microsoft Windows Setup (x64)" ← 安装程序环境，setup.exe 在此
///   - 索引 2 内**没有** winpeshl.ini，只有 startnet.cmd（内容仅 "wpeinit"）
///   - winpeshl.exe 存在，因此新建 winpeshl.ini 即可接管启动流程
///   - 映像根有 setup.exe（运行时为 X:\setup.exe），sources\ 下有完整 setup 依赖
///
/// 为什么写进 boot.wim 而不是光盘根目录：
///   winpeshl.exe 只从 PE 自身的 %SystemRoot%\System32\ 读取 winpeshl.ini，
///   放在只读光盘上不会被读取。必须注入映像内部（PDR §D2）。
///
/// 安全考虑：先在**副本**上操作，成功后替换原文件，失败则原文件不受影响。
/// </summary>
public sealed class BootWimPatcher
{
    private readonly ProcessRunner _runner;
    private readonly ToolManager _tools;

    /// <summary>注入的 winpeshl.ini 目标索引（安装程序环境）。</summary>
    public const int SetupIndex = 2;

    public BootWimPatcher(ProcessRunner runner, ToolManager tools)
    {
        _runner = runner;
        _tools = tools;
    }

    public event Action<string>? Log;

    /// <summary>winpeshl.ini 内容:WinPE 启动后自动拉起经典(旧版)安装程序,并带上 /legacy 参数。</summary>
    public const string WinPeShlIni =
        "[LaunchApps]\r\n" +
        "%SystemDrive%\\sources\\setup.exe, /legacy\r\n";

    /// <summary>
    /// 把 <paramref name="sourceBootWim"/> 复制到 <paramref name="destBootWim"/>，
    /// 并在副本的索引 2 中注入 winpeshl.ini。
    /// </summary>
    /// <param name="sourceBootWim">源 boot.wim（通常来自只读挂载的 ISO）。</param>
    /// <param name="destBootWim">输出 boot.wim。应与源不同，避免破坏原始镜像。</param>
    /// <param name="scratchDir">DISM 暂存/日志目录（必须是可写位置，见 PDR §R7）。</param>
    public async Task<string> PatchAsync(string sourceBootWim, string destBootWim, string scratchDir,
        CancellationToken ct)
    {
        if (!File.Exists(sourceBootWim))
            throw new FileNotFoundException($"boot.wim 不存在：{sourceBootWim}", sourceBootWim);
        if (string.Equals(Path.GetFullPath(sourceBootWim), Path.GetFullPath(destBootWim),
                StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("注入目标不能与源 boot.wim 相同，会破坏原始镜像。");

        Directory.CreateDirectory(Path.GetDirectoryName(destBootWim)!);
        Directory.CreateDirectory(scratchDir);

        // 1) 复制到目标位置（在副本上操作）
        if (!File.Exists(destBootWim) ||
            new FileInfo(destBootWim).Length != new FileInfo(sourceBootWim).Length)
        {
            Log?.Invoke($"  复制 boot.wim → {Path.GetFileName(destBootWim)}");
            await Task.Run(() => File.Copy(sourceBootWim, destBootWim, overwrite: true), ct);
        }

        // 关键：从只读 ISO 复制出来的文件会继承 ReadOnly 属性，
        // 而 DISM 可写挂载要求文件可写，否则 /Mount-Wim 直接失败（实测返回 0xC14C4A01）。
        var attr = File.GetAttributes(destBootWim);
        if ((attr & FileAttributes.ReadOnly) != 0)
        {
            File.SetAttributes(destBootWim, attr & ~FileAttributes.ReadOnly);
            Log?.Invoke("  已清除 boot.wim 的只读属性（否则无法可写挂载）");
        }

        // 3) 可写挂载 → 写 winpeshl.ini → 提交
        string mountDir = Path.Combine(scratchDir, "mount");
        try
        {
            if (Directory.Exists(mountDir)) Directory.Delete(mountDir, recursive: true);
            Directory.CreateDirectory(mountDir);

            Log?.Invoke("  可写挂载 boot.wim 索引 2 …");
            await DismAsync(["/Mount-Wim", $"/WimFile:{destBootWim}", $"/Index:{SetupIndex}",
                $"/MountDir:{mountDir}"], scratchDir, ct);

            try
            {
                // winpeshl.exe 只从 PE 的 System32 读取该文件
                string sys32 = Path.Combine(mountDir, "Windows", "System32");
                if (!Directory.Exists(sys32))
                    throw new InvalidOperationException($"挂载点内未找到 Windows\\System32：{sys32}");

                string iniPath = Path.Combine(sys32, "winpeshl.ini");
                Log?.Invoke($"  写入 {iniPath}");
                // UTF-8 无 BOM；winpeshl 按 ANSI/UTF-8 均可解析纯 ASCII 内容
                await File.WriteAllTextAsync(iniPath, WinPeShlIni,
                    new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false), ct);

                // 回读校验（防止写入被静默丢弃）
                string readBack = await File.ReadAllTextAsync(iniPath, ct);
                if (readBack != WinPeShlIni)
                    throw new InvalidOperationException("winpeshl.ini 回读内容与写入不一致。");

                Log?.Invoke("  winpeshl.ini 已写入并校验通过");
            }
            catch
            {
                // 失败必须 Discard，否则映像会停留在挂载状态
                await TryUnmountAsync(mountDir, scratchDir, commit: false, ct);
                throw;
            }

            Log?.Invoke("  提交更改 …");
            await DismAsync(["/Unmount-Wim", $"/MountDir:{mountDir}", "/Commit"], scratchDir, ct);
        }
        finally
        {
            // 兜底：确保不留下挂载状态
            if (Directory.Exists(mountDir) && Directory.EnumerateFileSystemEntries(mountDir).Any())
                await TryUnmountAsync(mountDir, scratchDir, commit: false, ct);
            try { if (Directory.Exists(mountDir)) Directory.Delete(mountDir, recursive: true); } catch { }
        }

        return destBootWim;
    }

    /// <summary>从产物中校验注入是否生效：挂载只读并回读 winpeshl.ini。</summary>
    public async Task<bool> VerifyAsync(string bootWim, string scratchDir, CancellationToken ct)
    {
        string mountDir = Path.Combine(scratchDir, "verify-mount");
        try
        {
            if (Directory.Exists(mountDir)) Directory.Delete(mountDir, recursive: true);
            Directory.CreateDirectory(mountDir);

            await DismAsync(["/Mount-Wim", $"/WimFile:{bootWim}", $"/Index:{SetupIndex}",
                $"/MountDir:{mountDir}", "/ReadOnly"], scratchDir, ct);
            try
            {
                string ini = Path.Combine(mountDir, "Windows", "System32", "winpeshl.ini");
                if (!File.Exists(ini)) return false;
                // 必须逐字比对整份内容:只检查两个片段无法发现"内容被改写/少写了参数"的情况
                string content = await File.ReadAllTextAsync(ini, ct);
                return content == WinPeShlIni;
            }
            finally
            {
                await TryUnmountAsync(mountDir, scratchDir, commit: false, ct);
            }
        }
        finally
        {
            try { if (Directory.Exists(mountDir)) Directory.Delete(mountDir, recursive: true); } catch { }
        }
    }

    private Task DismAsync(string[] args, string scratchDir, CancellationToken ct) =>
        RunDismInheritAsync(args, scratchDir, ct);

    /// <summary>
    /// 以「stdio 继承」方式运行 DISM（不重定向输出）。
    ///
    /// 为什么不用 ProcessRunner：DISM 的 /Mount-Wim、/Unmount-Wim 在被重定向
    /// stdout/stderr（匿名管道）的子进程中，于部分受限环境会**挂起不返回**
    /// （实测：CPU 0.02s、日志 0 字节、持续数分钟；见 PDR §R11）。
    /// 改为继承父进程 stdio 后同一命令立即正常完成。
    /// 代价是无法逐行捕获日志，故依赖 DISM 自身的 /LogPath 记录详细过程。
    /// </summary>
    private async Task RunDismInheritAsync(string[] args, string scratchDir, CancellationToken ct)
    {
        var psi = new System.Diagnostics.ProcessStartInfo
        {
            FileName = _tools.Dism,
            UseShellExecute = false,
            RedirectStandardOutput = false,
            RedirectStandardError = false,
            CreateNoWindow = true,
        };
        foreach (var a in DismArgs(args, scratchDir)) psi.ArgumentList.Add(a);

        using var p = new System.Diagnostics.Process { StartInfo = psi };
        if (!p.Start())
            throw new InvalidOperationException("无法启动 DISM。");

        try
        {
            await p.WaitForExitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch { }
            throw;
        }

        if (p.ExitCode != 0)
            throw new InvalidOperationException(
                $"DISM 执行失败（退出码 {p.ExitCode}）：{string.Join(' ', args)}。" +
                $"详细日志见 {Path.Combine(scratchDir, "dism.log")}");
    }

    /// <summary>DISM 必须显式指定 scratch/log（见 PDR §R7），且日志父目录需存在。</summary>
    private static List<string> DismArgs(string[] args, string scratchDir)
    {
        Directory.CreateDirectory(scratchDir);
        var scratch = Path.Combine(scratchDir, "dism-scratch");
        Directory.CreateDirectory(scratch);
        var logFile = Path.Combine(scratchDir, "dism.log");
        Directory.CreateDirectory(Path.GetDirectoryName(logFile)!);

        var list = new List<string>(args) { $"/ScratchDir:{scratch}", $"/LogPath:{logFile}" };
        return list;
    }

    private async Task TryUnmountAsync(string mountDir, string scratchDir, bool commit, CancellationToken ct)
    {
        try
        {
            await RunDismInheritAsync(
                ["/Unmount-Wim", $"/MountDir:{mountDir}", commit ? "/Commit" : "/Discard"],
                scratchDir, ct);
        }
        catch { /* 兜底清理失败不再抛出，避免掩盖原始异常 */ }
    }
}
