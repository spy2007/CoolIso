using System.IO;
using IsoSplitter.Core.Iso;

namespace IsoSplitter.Core;

/// <summary>一张盘的规划结果。</summary>
public sealed record DiscPlan(
    int DiscNumber,
    /// <summary>该盘要包含的 ISO 内相对路径（不含引导分卷时为空）。</summary>
    IReadOnlyList<string> InfraRelativePaths,
    /// <summary>该盘承载的分卷文件名（install.swm / install2.swm …），放在 \sources\ 下。</summary>
    string SwmFileName,
    long SwmBytes,
    long InfraBytes)
{
    public long TotalBytes => InfraBytes + SwmBytes;
    public bool IsBootDisc => DiscNumber == 1;
    /// <summary>盘上分卷在 ISO 内的完整路径。DISM/setup 要求所有分卷同名同目录，故统一放 \sources\。</summary>
    public string SwmIsoPath => "sources/" + SwmFileName;
}

/// <summary>
/// 多盘布局规划（PDR §FR2/FR5、§D9）。
///
/// 布局模型：
///   disc1 = 引导环境（源 ISO 除 install.wim/esd 外的一切）+ 第 1 个分卷
///   disc2..N = 各自一个分卷
/// 因为 DISM /Split-Image 产生的每个分卷都 ≤ FileSize，所以只要
///   P = min(x - I - 开销, ISO9660 单文件上限)
/// 就能保证每张盘都不超过 x，无需为 disc1 单独算尺寸。
/// </summary>
public static class DiscLayoutPlanner
{
    /// <summary>ISO 结构开销预算（卷描述符/路径表/目录记录/引导目录 + 余量）。</summary>
    public const long OverheadBytes = 8L * 1024 * 1024;

    private const long MiB = 1024 * 1024;

    /// <summary>ISO9660 单文件上限折算成 MiB（向下取整，供 DISM /FileSize 使用）。</summary>
    public static int MaxPartSizeMB => (int)(Iso9660Writer.MaxFileLength / MiB);   // 4095

    /// <summary>
    /// 计算每个分卷的最大字节数 P。
    /// </summary>
    /// <param name="infraBytes">引导环境总字节数（disc1 上除分卷外的全部内容）。</param>
    /// <param name="maxDiscBytes">用户设定的每张盘上限 x。</param>
    public static long ComputePartBytes(long infraBytes, long maxDiscBytes)
    {
        if (maxDiscBytes <= OverheadBytes)
            throw new InvalidOperationException(
                $"每张镜像体积上限 {maxDiscBytes / MiB} MiB 过小，连 ISO 结构开销都不够。");

        long budget = maxDiscBytes - infraBytes - OverheadBytes;
        if (budget < 64 * MiB)
            throw new InvalidOperationException(
                $"引导环境本身占 {infraBytes / (double)MiB:F0} MiB，已逼近单张上限 " +
                $"{maxDiscBytes / (double)MiB:F0} MiB，剩余空间不足以放任何分卷。" +
                "请调大每张镜像体积上限。");

        // 受 ISO9660 单文件 4 GiB-1 硬约束（PDR §D9）
        long cap = Math.Min(budget, Iso9660Writer.MaxFileLength);
        return cap / MiB * MiB;   // 对齐到整 MiB，保证 DISM 的 /FileSize 参数精确可用
    }

    /// <summary>把 P 换算成 DISM /FileSize 需要的 MB 值。</summary>
    public static int ToDismFileSizeMB(long partBytes) => (int)(partBytes / MiB);

    /// <summary>
    /// 规划全部盘。
    /// </summary>
    /// <param name="infraFiles">引导环境文件（ISO 内相对路径 → 字节数），已排除 install.wim/esd。</param>
    /// <param name="swmFiles">DISM 拆分产物的完整路径，顺序即 install.swm, install2.swm, …</param>
    /// <param name="maxDiscBytes">每张盘上限 x。</param>
    public static IReadOnlyList<DiscPlan> Plan(
        IReadOnlyList<(string RelPath, long Bytes)> infraFiles,
        IReadOnlyList<string> swmFiles,
        long maxDiscBytes)
    {
        if (swmFiles.Count == 0)
            throw new InvalidOperationException("没有可分配的分卷文件。");

        // 引导环境中任何单文件超过 ISO9660 上限都无法写入，必须提前拒绝
        foreach (var (rel, bytes) in infraFiles)
            if (bytes > Iso9660Writer.MaxFileLength)
                throw new InvalidOperationException(
                    $"引导环境文件 {rel} 为 {bytes / (double)MiB:F0} MiB，超过 ISO9660 单文件上限 4096 MiB，" +
                    "无法写入本工具生成的镜像（见 PDR §D9/R5）。");

        long infra = infraFiles.Sum(f => f.Bytes);
        long partCap = ComputePartBytes(infra, maxDiscBytes);

        // 校验 DISM 实际产出的分卷是否都落在预算内
        foreach (var swm in swmFiles)
        {
            long len = new FileInfo(swm).Length;
            if (len > partCap)
                throw new InvalidOperationException(
                    $"分卷 {Path.GetFileName(swm)} 为 {len / (double)MiB:F0} MiB，超过本布局允许的单卷上限 " +
                    $"{partCap / (double)MiB:F0} MiB。请重新以更小的体积上限拆分。");
        }

        var discs = new List<DiscPlan>();
        for (int i = 0; i < swmFiles.Count; i++)
        {
            var f = new FileInfo(swmFiles[i]);
            discs.Add(new DiscPlan(
                DiscNumber: i + 1,
                InfraRelativePaths: i == 0 ? infraFiles.Select(t => t.RelPath).ToList() : Array.Empty<string>(),
                SwmFileName: f.Name,
                SwmBytes: f.Length,
                InfraBytes: i == 0 ? infra : 0));
        }
        return discs;
    }

    /// <summary>校验规划结果：每张盘都不超过 x，且每个文件都不超过 ISO9660 上限。</summary>
    public static IReadOnlyList<string> Validate(IReadOnlyList<DiscPlan> discs, long maxDiscBytes)
    {
        var errs = new List<string>();
        foreach (var d in discs)
        {
            if (d.TotalBytes + OverheadBytes > maxDiscBytes)
                errs.Add($"disc{d.DiscNumber} 预计 {d.TotalBytes / (double)MiB:F0} MiB 超过上限 {maxDiscBytes / (double)MiB:F0} MiB");
            if (d.SwmBytes > Iso9660Writer.MaxFileLength)
                errs.Add($"disc{d.DiscNumber} 分卷 {d.SwmFileName} 超过 ISO9660 单文件上限");
        }
        return errs;
    }
}
