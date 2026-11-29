using System.IO;
using IsoSplitter.Core.Iso;

namespace IsoSplitter.Core;

/// <summary>
/// 单张盘 ISO 的组装(PDR §FR5)。
///
/// 引导映像策略:官方 Windows ISO 的 El Torito 引导映像是**隐藏区**文件,
/// 但实测其内容与卷内可见的 `boot\etfsboot.com`、`efi\microsoft\boot\efisys_noprompt.bin`
/// 逐字节相同。因此直接引用可见文件即可,无需提取隐藏区(也无需 oscdimg)。
///
/// 盘型:
///   disc1 = 引导环境(源 ISO 除 install.wim/esd 外的一切)+ 第 1 个分卷,BIOS+UEFI 可引导
///   disc2..N = 仅承载一个分卷的数据盘,**不可引导**(避免换盘时误引导进 PE)
/// </summary>
public sealed class DiscBuilder
{
    /// <summary>ISO9660 Level-1 卷标上限 32 字符,且只允许 A-Z 0-9 _。</summary>
    public const int MaxVolumeIdLength = 32;

    public event Action<string>? Log;

    /// <summary>
    /// 从源 ISO 卷(已挂载)收集引导环境文件清单,排除 install.wim / install.esd。
    ///
    /// <paramref name="overrides"/> 表示某些文件将被替换为外部文件(典型场景:disc1 用的是
    /// **注入过 winpeshl.ini 的 boot.wim**)。清单里的体积必须取自替换源的实际大小 ——
    /// 否则布局规划会低估 disc1 体积,注入让 boot.wim 变大后 disc1 就会悄悄超出单张 DVD 上限。
    /// </summary>
    public static IReadOnlyList<(string RelPath, long Bytes)> CollectInfraFiles(
        string sourceRoot, IReadOnlyDictionary<string, string>? overrides = null)
    {
        var root = Path.GetFullPath(sourceRoot);
        var result = new List<(string, long)>();
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(root, file).Replace('\\', '/');
            // 排除要被分卷替代的镜像本体
            if (string.Equals(rel, "sources/install.wim", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(rel, "sources/install.esd", StringComparison.OrdinalIgnoreCase))
                continue;
            // 被替换的文件按替换源的实际体积计入
            string physical = overrides is not null && overrides.TryGetValue(rel, out var over) ? over : file;
            result.Add((rel, new FileInfo(physical).Length));
        }
        return result.OrderBy(t => t.Item1, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>规范化卷标:转大写、非法字符替换为 _、截断到 32 字符。</summary>
    public static string MakeVolumeId(string raw)
    {
        var sb = new System.Text.StringBuilder(MaxVolumeIdLength);
        foreach (var ch in raw.ToUpperInvariant())
        {
            if (sb.Length >= MaxVolumeIdLength) break;
            sb.Append(ch is >= 'A' and <= 'Z' or >= '0' and <= '9' or '_' ? ch : '_');
        }
        var s = sb.ToString();
        return s.Length == 0 ? "WIN_DISC" : s;
    }

    /// <summary>
    /// 构建一张盘。
    /// </summary>
    /// <param name="plan">盘片规划。</param>
    /// <param name="sourceRoot">源 ISO 挂载根(引导环境文件来源)。</param>
    /// <param name="swmDir">分卷所在目录。</param>
    /// <param name="outputIso">输出 ISO 完整路径。</param>
    /// <param name="volumeId">卷标(≤32 字符,A-Z 0-9 _)。</param>
    /// <param name="bootable">是否写入 El Torito 引导记录(仅 disc1 为 true)。</param>
    /// <param name="ct"></param>
    public async Task BuildAsync(DiscPlan plan, string sourceRoot, string swmDir, string outputIso,
        string volumeId, bool bootable, CancellationToken ct,
        IReadOnlyDictionary<string, string>? fileOverrides = null)
    {
        await Task.Yield();
        var w = new Iso9660Writer
        {
            VolumeId = MakeVolumeId(volumeId),
            PublisherId = "MICROSOFT CORPORATION",
            ApplicationId = "MICROSOFT CORPORATION",
            VolumeSetId = MakeVolumeId(volumeId),
        };

        // 1) 引导环境(仅 disc1)
        if (plan.IsBootDisc)
        {
            foreach (var rel in plan.InfraRelativePaths)
            {
                ct.ThrowIfCancellationRequested();

                // 允许替换特定文件:disc1 必须用【已注入 winpeshl.ini 的 boot.wim】,
                // 否则开机不会自动拉起经典 setup(PDR §FR6)。
                string physical =
                    fileOverrides is not null && fileOverrides.TryGetValue(rel, out var over)
                        ? over
                        : Path.Combine(sourceRoot, rel.Replace('/', Path.DirectorySeparatorChar));

                if (!File.Exists(physical))
                    throw new FileNotFoundException($"引导环境文件缺失:{rel} → {physical}", physical);

                w.AddFile(rel, physical);
            }
            Log?.Invoke($"  disc{plan.DiscNumber}: 已加入引导环境 {plan.InfraRelativePaths.Count} 个文件");
        }

        // 2) 本盘承载的分卷(统一放 \sources\,DISM/setup 要求全部分卷同目录)
        var swmSource = Path.Combine(swmDir, plan.SwmFileName);
        if (!File.Exists(swmSource))
            throw new FileNotFoundException($"分卷缺失:{swmSource}", swmSource);
        w.AddFile(plan.SwmIsoPath, swmSource);

        // 3) 引导记录(仅 disc1)
        if (bootable)
        {
            const string bios = "boot/etfsboot.com";
            const string efi = "efi/microsoft/boot/efisys_noprompt.bin";
            if (!plan.InfraRelativePaths.Contains(bios, StringComparer.OrdinalIgnoreCase))
                throw new InvalidOperationException(
                    $"源镜像缺少 {bios},无法生成 BIOS 可引导盘。");
            w.BiosBootImagePath = bios;
            w.BiosBootLoadSize = 8;          // 官方实测值
            if (plan.InfraRelativePaths.Contains(efi, StringComparer.OrdinalIgnoreCase))
            {
                w.EfiBootImagePath = efi;
                w.EfiBootLoadSize = 1;       // 官方实测值
            }
            else
            {
                Log?.Invoke($"  disc{plan.DiscNumber}: 源镜像无 {efi},仅生成 BIOS 可引导盘");
            }
        }

        Log?.Invoke($"  disc{plan.DiscNumber}: 写入 {outputIso}");
        await Task.Run(() => w.Build(outputIso), ct);
        ct.ThrowIfCancellationRequested();
        Log?.Invoke($"  disc{plan.DiscNumber}: 完成,{new FileInfo(outputIso).Length / (double)(1024*1024):F0} MiB");
    }
}