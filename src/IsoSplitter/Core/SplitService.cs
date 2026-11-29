using System.IO;
using System.Text.RegularExpressions;

namespace IsoSplitter.Core;

/// <summary>源镜像探测结果（对应《界面结构设计.md》lbl_iso_info）。</summary>
public sealed record IsoProbeResult(
    bool IsValid,
    string? ErrorMessage,
    string WimRelativePath,          // sources\install.wim 或 sources\install.esd
    bool IsEsd,
    long WimSizeBytes,
    IReadOnlyList<(int Index, string Name)> Editions);

/// <summary>
/// 拆分流水线的底层服务（FR2–FR4）：探测源镜像、导出所选版本、DISM 拆分分卷。
/// 盘片 ISO 的组装由 <see cref="DiscBuilder"/> + 自研 <see cref="Iso.Iso9660Writer"/> 完成，
/// 编排在 <see cref="SplitJob"/>。
/// </summary>
public sealed class SplitService
{
    private readonly ToolManager _tools = new();
    private readonly ProcessRunner _runner = new();

    public event Action<string>? Log
    {
        add => _runner.LineOutput += value;
        remove => _runner.LineOutput -= value;
    }

    public const long GiB = 1024L * 1024 * 1024;

    /// <summary>
    /// DISM 暂存目录与日志文件的所在目录。
    ///
    /// 必须显式指定：DISM 默认把暂存放 <c>C:\Windows\Temp</c>、日志写
    /// <c>C:\Windows\Logs\DISM\dism.log</c>，一旦这两个位置不可写（受限用户环境、
    /// 企业策略、自动化沙箱），DISM 会以 <b>Error 5「拒绝访问」</b>失败 —— 即使
    /// /Get-WimInfo 这类只读操作能成功，/Export-Image 与 /Split-Image 也会失败。
    /// 实测确认：把两者指到可写目录后同一条命令即成功。
    ///
    /// 为 null 时不传这两个参数（保持 DISM 默认行为）。
    /// </summary>
    public string? ScratchDir { get; set; }

    /// <summary>把 DISM 的暂存目录与日志都安置到指定目录下（调用方负责保证可写）。</summary>
    public void UseScratchAt(string dir)
    {
        Directory.CreateDirectory(dir);
        ScratchDir = dir;
    }

    /// <summary>为每条 DISM 命令追加 /ScratchDir 与 /LogPath（若已配置）。</summary>
    private List<string> DismArgs(params string[] args)
    {
        var list = new List<string>(args);
        if (ScratchDir is not null)
        {
            var scratch = Path.Combine(ScratchDir, "dism-scratch");
            Directory.CreateDirectory(scratch);

            var logFile = Path.Combine(ScratchDir, "dism.log");
            // DISM 不会自动创建日志文件所在目录，父目录缺失会直接失败（实测 exit code 3）。
            Directory.CreateDirectory(Path.GetDirectoryName(logFile)!);

            list.Add($"/ScratchDir:{scratch}");
            list.Add($"/LogPath:{logFile}");
        }
        return list;
    }

    /// <summary>阶段名，与界面阶段清单一一对应。</summary>
    public static readonly string[] Stages =
    [
        "读取镜像", "install.esd → wim", "拆分 WIM 分卷", "准备引导环境", "生成可启动 ISO", "整理输出",
    ];

    // ────────────────────────────── 探测 ──────────────────────────────

    /// <summary>挂载源 ISO（只读），定位 install.wim/esd 并读取版本列表。</summary>
    public async Task<IsoProbeResult> ProbeAsync(string isoPath, CancellationToken ct)
    {
        if (!File.Exists(isoPath))
            return Invalid("找不到所选文件。");
        if (!Path.GetExtension(isoPath).Equals(".iso", StringComparison.OrdinalIgnoreCase))
            return Invalid("请选择 .iso 文件。");

        var (letter, dismount) = await MountIsoAsync(isoPath, ct);
        try { return ProbeRoot(letter); }
        finally { dismount(); }
    }

    /// <summary>对一个已经可访问的卷根（已挂载 ISO / 已解压目录）做探测，不再执行挂载。</summary>
    public IsoProbeResult ProbeRoot(string volumeRoot)
    {
        var wim = Path.Combine(volumeRoot, "sources", "install.wim");
        var esd = Path.Combine(volumeRoot, "sources", "install.esd");
        var target = File.Exists(wim) ? wim : esd;
        if (!File.Exists(target))
            return Invalid("这不是有效的 Windows 安装镜像（未找到 sources\\install.wim 或 install.esd）");

        bool isEsd = target == esd;
        // 版本列表需要读取 WIM 头，失败不致命（界面会提示需管理员）
        IReadOnlyList<(int Index, string Name)> editions;
        try { editions = GetEditionsAsync(target, CancellationToken.None).GetAwaiter().GetResult(); }
        catch { editions = Array.Empty<(int, string)>(); }

        return new IsoProbeResult(true, null,
            $"sources\\{(isEsd ? "install.esd" : "install.wim")}", isEsd,
            new FileInfo(target).Length, editions);
    }

    private static IsoProbeResult Invalid(string msg) =>
        new(false, msg, "", false, 0, Array.Empty<(int, string)>());

    public async Task<(string Letter, Action Dismount)> MountIsoAsync(string isoPath, CancellationToken ct)
    {
        // 注意：不要用 -NoWriteAccess —— Windows PowerShell 5.1 的 Mount-DiskImage 没有该参数
        // （只有 -Access），带上会直接报"找不到与参数名称匹配的参数"。ISO 本身即只读介质。
        var cmd =
            "$ErrorActionPreference='Stop';" +
            "$m = Mount-DiskImage -ImagePath '" + isoPath.Replace("'", "''") + "' -PassThru;" +
            "Start-Sleep -Milliseconds 800;" +
            "$d = ($m | Get-Volume).DriveLetter;" +
            "Write-Output ('DRIVE=' + $d)";
        var r = await _runner.RunAsync(_tools.PowerShell,
            ["-NoProfile", "-NonInteractive", "-Command", cmd], ct: ct);
        // 用显式 DRIVE= 协议解析盘符；宽泛正则 @"[A-Z]" 会把错误信息里的任意大写字母误当盘符。
        var m = Regex.Match(r.StdOut, @"DRIVE=([A-Z])");
        if (!m.Success)
            throw new InvalidOperationException(
                "挂载 ISO 失败：" + FirstLine(r.StdErr, r.StdOut) +
                "。若为权限问题，请以管理员身份重新运行本工具。");

        string letter = $"{m.Value[0]}:\\";
        Action dismount = () => _runner.RunAsync(_tools.PowerShell,
            ["-NoProfile", "-NonInteractive", "-Command",
             $"Dismount-DiskImage -ImagePath '{isoPath.Replace("'", "''")}' | Out-Null"]).GetAwaiter().GetResult();
        return (letter, dismount);
    }

    private static string FirstLine(params string[] candidates)
    {
        foreach (var c in candidates)
            foreach (var line in c.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var t = line.Trim();
                if (t.Length > 0) return t;
            }
        return "无详细输出";
    }

    /// <summary>读取 WIM/SWM 版本列表；强制英文输出以稳定解析（中文系统 DISM 会输出中文表头）。</summary>
    public async Task<IReadOnlyList<(int Index, string Name)>> GetEditionsAsync(string wimPath, CancellationToken ct)
    {
        var r = await _runner.RunAsync(_tools.Dism,
            DismArgs("/Get-WimInfo", $"/WimFile:{wimPath}", "/English"), ct: ct);
        var list = new List<(int, string)>();
        foreach (Match mt in Regex.Matches(r.StdOut, @"Index\s*:\s*(\d+)[\s\S]{0,400}?Name\s*:\s*(.+)"))
            list.Add((int.Parse(mt.Groups[1].Value), mt.Groups[2].Value.Trim()));
        return list;
    }

    // ────────────────────────────── 转换 ──────────────────────────────

    /// <summary>
    /// 把源镜像导出为仅含所选版本的 install.wim，供后续拆分。
    /// 官方加密 ESD 需要 wimlib（PDR §D7 内置分发）。
    /// </summary>
    /// <param name="sourceWimOrEsd">源文件路径，可直接指向挂载卷（DISM/wimlib 支持只读源，无需先复制）。</param>
    /// <param name="outWimPath">导出目标路径。必须与源文件不同名，否则会因"已存在"而跳过导出。</param>
    public async Task<string> EnsureWimAsync(string sourceWimOrEsd, bool isEsd, int editionIndex,
        string outWimPath, Action<int> percent, CancellationToken ct)
    {
        if (string.Equals(Path.GetFullPath(sourceWimOrEsd), Path.GetFullPath(outWimPath),
                StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("导出目标与源文件同路径，会覆盖源镜像。");

        // 已有完整产物则复用（断点续跑）
        if (File.Exists(outWimPath) && new FileInfo(outWimPath).Length > 0)
        {
            percent(100);
            return outWimPath;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(outWimPath)!);

        if (!isEsd)
        {
            // 已是 wim：导出所选版本，去除多余版本以缩小体积。
            // 注意选项名必须是 /DestinationImageFile —— 写成 /DestImageFile 会得到
            // Error 87「无法识别 /destimagefile 选项」，与路径是否含中文无关（已 A/B 实测验证）。
            // DISM 文档要求源与目标压缩类型一致，官方 install.wim 为 max 压缩。
            percent(20);
            await _runner.RunAsync(_tools.Dism,
                DismArgs("/Export-Image", $"/SourceImageFile:{sourceWimOrEsd}",
                    $"/SourceIndex:{editionIndex}", $"/DestinationImageFile:{outWimPath}", "/Compress:max"),
                ct: ct, throwOnNonZero: true);
            percent(100);
            return outWimPath;
        }

        var wimlib = _tools.Wimlib
            ?? throw new InvalidOperationException(
                _tools.GetMissingEsdTool(sourceIsEsd: true)
                ?? "缺少 wimlib-imagex，无法解密导出官方加密 install.esd。");

        percent(20);
        await _runner.RunAsync(wimlib,
            ["export", sourceWimOrEsd, editionIndex.ToString(), outWimPath, "--solid"],
            ct: ct, throwOnNonZero: true);
        percent(100);
        return outWimPath;
    }

    // ────────────────────────────── 拆分 ──────────────────────────────

    /// <summary>
    /// DISM /Split-Image：产出 install.swm / install2.swm / install3.swm …，单卷 ≤ fileSizeMB。
    /// </summary>
    /// <returns>按 DISM 卷序（install.swm 最先，其后 install2、install3…）排序的分卷路径。</returns>
    public async Task<IReadOnlyList<string>> SplitWimAsync(string wimPath, string outDir, int fileSizeMB,
        CancellationToken ct)
    {
        Directory.CreateDirectory(outDir);
        // 清理上一次运行的残留，否则会把旧分卷混入本次结果（导致换盘顺序/内容错乱）
        foreach (var stale in Directory.GetFiles(outDir, "install*.swm"))
            File.Delete(stale);

        var swmBase = Path.Combine(outDir, "install.swm");
        await _runner.RunAsync(_tools.Dism,
            DismArgs("/Split-Image", $"/ImageFile:{wimPath}", $"/SWMFile:{swmBase}", $"/FileSize:{fileSizeMB}"),
            ct: ct, throwOnNonZero: true);

        var first = Path.Combine(outDir, "install.swm");
        if (!File.Exists(first))
            throw new InvalidOperationException("DISM /Split-Image 报告成功，但未产出 install.swm。");

        var ordered = new List<string> { first };
        // DISM 命名规则：install.swm, install2.swm, install3.swm …
        // 必须按数字排序，不能按字符串排序（否则 install10 会排在 install2 之前，换盘顺序错乱）。
        for (int n = 2; ; n++)
        {
            var next = Path.Combine(outDir, $"install{n}.swm");
            if (!File.Exists(next)) break;
            ordered.Add(next);
        }

        // 交叉校验：目录里不应有编号不连续或未被收录的分卷
        var all = Directory.GetFiles(outDir, "install*.swm");
        if (all.Length != ordered.Count)
            throw new InvalidOperationException(
                $"分卷编号不连续：目录内有 {all.Length} 个 install*.swm，但按序只能识别 {ordered.Count} 个。");

        return ordered;
    }
}
