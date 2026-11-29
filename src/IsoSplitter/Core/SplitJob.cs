using System.IO;

namespace IsoSplitter.Core;

/// <summary>整条拆分流水线的编排(FR1–FR6)。UI 只调用 <see cref="RunAsync"/>。</summary>
public sealed class SplitJob
{
    private readonly SplitService _svc = new();
    private readonly DiscBuilder _discBuilder = new();
    private Action<string>? _log;

    public SplitJob()
    {
        // 把子组件的日志转发到本作业的 _log,UI 只需订阅 SplitJob.Log
        _svc.Log += msg => _log?.Invoke(msg);
        _discBuilder.Log += msg => _log?.Invoke(msg);
    }

    public event Action<string>? Log
    {
        add => _log += value;
        remove => _log -= value;
    }

    /// <summary>自定义 add/remove 的事件没有后备字段,类内需通过此方法触发。</summary>
    private void LogMsg(string msg) => _log?.Invoke(msg);

    /// <summary>阶段索引 + 该阶段百分比(0–100)。供界面进度区驱动。</summary>
    public event Action<int, int>? StageProgress;

    public sealed record Options(
        string IsoPath,
        string OutDir,
        /// <summary>每张盘上限 x,字节。</summary>
        long MaxDiscBytes,
        int EditionIndex = 1,
        /// <summary>
        /// 可选:源镜像已挂载的卷根(如 "E:\")。提供后流水线直接读取该卷,
        /// 不自行调用 Mount-DiskImage —— 用于挂载被沙箱/权限限制的环境(如自动化测试)。
        /// 为 null 时由 SplitService 自行挂载并在用完后卸载。
        /// </summary>
        string? PremountedRoot = null,
        /// <summary>
        /// 是否向 boot.wim 注入 winpeshl.ini(FR6),使 disc1 开机自动拉起经典 setup.exe。
        /// 默认 true;注入失败会被记录为警告并降级为"原版 boot.wim",不中断拆分。
        /// </summary>
        bool InjectWinPeShl = true,

        /// <summary>
        /// 为 true 时不导出单一版本,直接用源 install.wim 拆分(保留镜像内全部版本)。
        ///
        /// 体积影响:官方 5 版本镜像的 install.wim 约 7.8 GiB,而单版本导出约 5.5 GiB;
        /// 盘数相应增加(本工具 2 张 → 3 张)。默认 false,保持 PDR §FR3 的单版本行为。
        /// </summary>
        bool KeepAllEditions = false);

    public sealed record Report(
        IReadOnlyList<DiscPlan> Discs,
        IReadOnlyList<string> IsoFiles,
        bool SingleDisc,
        IReadOnlyList<string> ValidationErrors);

    private const long MiB = 1024L * 1024;

    public async Task<Report> RunAsync(Options o, CancellationToken ct)
    {
        long maxDiscBytes = o.MaxDiscBytes;
        Directory.CreateDirectory(o.OutDir);
        var work = Path.Combine(o.OutDir, "_work");
        Directory.CreateDirectory(work);
        var swmDir = Path.Combine(work, "swm");
        Directory.CreateDirectory(swmDir);

        // 关键:把 DISM 的暂存目录与日志指到可写的工作目录。
        // DISM 默认写 C:\Windows\Temp 与 C:\Windows\Logs\DISM\dism.log,
        // 这两处不可写时会以 Error 5「拒绝访问」失败(只读操作却能成功,极具迷惑性)。
        _svc.UseScratchAt(Path.Combine(work, "dism"));

        // ── 阶段 0:读取镜像 + 采集引导环境清单 ──
        // 若调用方已提供预挂载卷根(PremountedRoot),直接读取,不自行挂载;
        // 否则由 SplitService 挂载并在用完后卸载。两种情况用统一的 Acquire/Release 抽象。
        StageProgress?.Invoke(0, 0);
        var (root1, release1) = await AcquireSourceAsync(o, ct);
        IsoProbeResult probe;
        string srcImage;
        IReadOnlyList<(string RelPath, long Bytes)> infra;
        try
        {
            probe = _svc.ProbeRoot(root1);
            if (!probe.IsValid)
                throw new InvalidOperationException(probe.ErrorMessage ?? "镜像无效");

            srcImage = Path.Combine(root1, probe.WimRelativePath);
            if (!File.Exists(srcImage))
                throw new FileNotFoundException($"源卷内未找到 {probe.WimRelativePath}", srcImage);

            // 引导环境 = 源镜像里除 install.wim/esd 外的一切
            infra = DiscBuilder.CollectInfraFiles(root1);
            LogMsg($"引导环境:{infra.Count} 个文件,{infra.Sum(t => t.Bytes) / (double)MiB:F0} MiB");
            StageProgress?.Invoke(0, 100);
        }
        catch { release1(); throw; }

        // ── WinPE 注入(FR6)──
        // 必须放在"计算分卷尺寸"之前:注入会让 boot.wim 变大。若仍按原版 boot.wim 规划,
        // disc1 = 引导环境 + 首卷 就会因这部分增量而悄悄超出单张 DVD 上限(x)。
        // 顺序:先注入 → 再用注入后的真实体积重算引导环境清单 → disc1 体积预估才准确。
        IReadOnlyDictionary<string, string>? overrides = null;
        if (o.InjectWinPeShl)
        {
            var bwp = new BootWimPatcher(new ProcessRunner(), new ToolManager());
            bwp.Log += LogMsg;

            string srcBootWim = Path.Combine(root1, "sources", "boot.wim");
            if (!File.Exists(srcBootWim))
            {
                LogMsg("源镜像无 sources\\boot.wim,跳过 WinPE 注入(disc1 按原样引导)");
            }
            else
            {
                try
                {
                    string patched = Path.Combine(work, "boot-patched", "boot.wim");
                    LogMsg("注入 winpeshl.ini 到 boot.wim 索引 2(自动拉起经典 setup)...");
                    await bwp.PatchAsync(srcBootWim, patched, Path.Combine(work, "dism-bootwim"), ct);
                    overrides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    {
                        ["sources/boot.wim"] = patched,
                    };
                    // 用注入后的实际体积重算清单,让 disc1 的体积预算包含 boot.wim 的增量
                    infra = DiscBuilder.CollectInfraFiles(root1, overrides);
                    long delta = new FileInfo(patched).Length - new FileInfo(srcBootWim).Length;
                    LogMsg($"已注入并提交;disc1 将使用注入后的 boot.wim(体积变化 {(delta >= 0 ? "+" : "")}{delta} 字节)");
                }
                catch (Exception ex)
                {
                    // 注入失败不应让整个拆分失败:仍产出可引导盘(开机进 Setup 环境但不自动拉起)。
                    LogMsg($"WARN: WinPE 注入失败,disc1 将使用原版 boot.wim:{ex.Message}");
                }
            }
        }
        else
        {
            LogMsg("已按选项跳过 WinPE 注入;disc1 开机后不会自动拉起经典 setup");
        }

        long infraBytes = infra.Sum(t => t.Bytes);
        LogMsg($"引导环境(按最终内容计):{infra.Count} 个文件,{infraBytes / (double)MiB:F0} MiB");
        // 分卷上限:必须为 disc1 上的引导环境预留空间(否则 disc1 超出单张 DVD)
        long partBytes = DiscLayoutPlanner.ComputePartBytes(infraBytes, maxDiscBytes);
        int dismFileSizeMB = DiscLayoutPlanner.ToDismFileSizeMB(partBytes);
        LogMsg($"单卷上限 = {partBytes / (double)MiB:F0} MiB(DISM /FileSize:{dismFileSizeMB})");

        IReadOnlyList<string> parts;
        bool single;
        IReadOnlyList<DiscPlan> discs;
        List<string> errors;
        var isoFiles = new List<string>();

        // 阶段 1–4 全程需要源卷,用单一 try/finally 保证任何异常都能释放(含自行挂载的情况)
        try
        {
            // ── 阶段 1:准备镜像源(单版本导出,或保留全部版本)──
            // 起始进度一律为 0:若按"非 ESD 就直接标 100%",随后 EnsureWimAsync 回报 20%
            // 会让界面进度条从 100% 倒退,观感上像卡住。
            StageProgress?.Invoke(1, 0);
            string outWim = Path.Combine(work, "exported", "install.wim");
            string wim;
            if (o.KeepAllEditions)
            {
                // 直接把原 install.wim 拿去拆分,不做 /Export-Image:
                // 这样镜像里的全部版本都保留(/Split-Image 按卷拆分,不挑版本)。
                wim = srcImage;
                LogMsg($"保留全部版本:直接拆分源 {probe.WimRelativePath}({new FileInfo(wim).Length / (double)MiB:F0} MiB)");
            }
            else
            {
                wim = await _svc.EnsureWimAsync(srcImage, probe.IsEsd, o.EditionIndex, outWim,
                    p => StageProgress?.Invoke(1, p), ct);
            }

            // ── 阶段 2:拆分 WIM(用规划出的分卷上限)──
            StageProgress?.Invoke(2, 0);
            parts = await _svc.SplitWimAsync(wim, swmDir, dismFileSizeMB, ct);
            single = parts.Count == 1;
            LogMsg(single
                ? "镜像可容纳于单张盘,未实际拆分(仍会重建为可引导 ISO)"
                : $"拆分完成:{parts.Count} 个分卷");
            StageProgress?.Invoke(2, 100);

            // ── 阶段 3:布局规划 + 校验 ──
            StageProgress?.Invoke(3, 0);
            discs = DiscLayoutPlanner.Plan(infra, parts, maxDiscBytes);
            errors = new List<string>(DiscLayoutPlanner.Validate(discs, maxDiscBytes));
            if (errors.Count > 0)
                throw new InvalidOperationException("盘片布局校验失败:" + string.Join(";", errors));
            StageProgress?.Invoke(3, 100);

            // ── 阶段 4:逐张生成可启动 ISO(复用已获取的源卷读取引导环境内容)──
            StageProgress?.Invoke(4, 0);
            int total = discs.Count;
            for (int i = 0; i < total; i++)
            {
                ct.ThrowIfCancellationRequested();
                var d = discs[i];
                bool bootable = d.IsBootDisc;
                string name = bootable
                    ? (single ? "install-boot.iso" : "disc1-boot.iso")
                    : $"disc{i + 1}-data.iso";
                string outIso = Path.Combine(o.OutDir, name);
                LogMsg($"生成 {name}({(bootable ? "可引导" : "数据盘")},预计 {d.TotalBytes / (double)MiB:F0} MiB)");
                await _discBuilder.BuildAsync(d, root1, swmDir, outIso,
                    DiscBuilder.MakeVolumeId($"WIN_DISC{i + 1}"), bootable, ct, overrides);
                isoFiles.Add(outIso);
                StageProgress?.Invoke(4, (int)((i + 1) * 100.0 / total));
            }
        }
        finally { release1(); }   // 源卷自此不再需要

        // ── 阶段 5:整理输出 + 体积复核 ──
        StageProgress?.Invoke(5, 0);
        foreach (var iso in isoFiles)
        {
            long len = new FileInfo(iso).Length;
            LogMsg($"  {Path.GetFileName(iso)}  {len / (double)MiB:F0} MiB  {(len > maxDiscBytes ? "⚠ 超出上限!" : "✔")}");
            if (len > maxDiscBytes)
                errors.Add($"{Path.GetFileName(iso)} 实际 {len / (double)MiB:F0} MiB 超过上限 {maxDiscBytes / (double)MiB:F0} MiB");
        }
        StageProgress?.Invoke(5, 100);

        return new Report(discs, isoFiles.Select(Path.GetFileName).ToList()!, single, errors);
    }

    /// <summary>
    /// 获取源卷根路径与对应的释放动作。
    /// 提供 <see cref="Options.PremountedRoot"/> 时直接使用该卷且释放为空操作;
    /// 否则挂载 ISO,并在释放时卸载。
    /// </summary>
    private async Task<(string Root, Action Release)> AcquireSourceAsync(Options o, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(o.PremountedRoot))
        {
            var root = o.PremountedRoot!;
            if (!Directory.Exists(root))
                throw new DirectoryNotFoundException($"预挂载卷根不存在:{root}");
            if (!File.Exists(Path.Combine(root, "sources", "install.wim")) &&
                !File.Exists(Path.Combine(root, "sources", "install.esd")))
                throw new InvalidOperationException(
                    $"预挂载卷 {root} 内未找到 sources\\install.wim 或 install.esd");
            LogMsg($"使用已挂载卷:{root}");
            return (root, () => { });
        }

        var (letter, dismount) = await _svc.MountIsoAsync(o.IsoPath, ct);
        return (letter, dismount);
    }
}