using System.Diagnostics;
using System.Security.Cryptography;
using IsoSplitter.Core;

namespace E2ETests;

/// <summary>
/// 只组装模式：DISM 导出与拆分由外部（pwsh）预先完成，本模式专注于验证
/// DiscLayoutPlanner + DiscBuilder + Iso9660Writer 组成的多盘组装链路。
///
/// 这样切分的原因：DISM 在被限制的嵌套子进程中会挂起（管道 stdio 边界），
/// 而 ISO 组装是纯托管代码，不派生子进程，可在任何环境稳定验证。
/// </summary>
internal static class AssembleOnly
{
    private const long MiB = 1024L * 1024;
    private static int _pass, _fail;

public static async Task<int> Run(string sourceRoot, string swmDir, string outDir, long maxDiscBytes, string? bootWimOverride = null)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        Console.WriteLine("=== 多盘 ISO 组装验证（只组装模式）===");
        Console.WriteLine($"  源卷根   : {sourceRoot}");
        Console.WriteLine($"  分卷目录 : {swmDir}");
        Console.WriteLine($"  输出目录 : {outDir}");
        Console.WriteLine($"  每张上限 : {maxDiscBytes / (double)MiB:F0} MiB");
        Console.WriteLine();

        if (!Directory.Exists(sourceRoot)) { Console.WriteLine("源卷根不存在"); return 2; }
        if (!Directory.Exists(swmDir)) { Console.WriteLine("分卷目录不存在"); return 2; }
        Directory.CreateDirectory(outDir);

        // ── 输入盘点 ──
        // 若提供了替换 boot.wim(注入版),清单体积必须按替换源计算,
        // 否则会低估 disc1 体积,校验就失去意义。
        IReadOnlyDictionary<string, string>? overrides = null;
        if (!string.IsNullOrWhiteSpace(bootWimOverride))
        {
            if (!File.Exists(bootWimOverride))
                throw new FileNotFoundException("boot.wim 替换源不存在", bootWimOverride);
            overrides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["sources/boot.wim"] = bootWimOverride,
            };
            Console.WriteLine($"  替换 boot.wim: {bootWimOverride} ({new FileInfo(bootWimOverride).Length / (double)MiB:F0} MiB)");
        }

        var infra = DiscBuilder.CollectInfraFiles(sourceRoot, overrides);
        long infraBytes = infra.Sum(t => t.Bytes);
        Console.WriteLine($"  引导环境 : {infra.Count} 个文件，{infraBytes / (double)MiB:F0} MiB");
        Check("引导环境非空", infra.Count > 10);
        Check("引导环境排除了 install.wim",
            !infra.Any(t => t.RelPath.EndsWith("install.wim", StringComparison.OrdinalIgnoreCase)));
        Check("引导环境含 boot/etfsboot.com",
            infra.Any(t => t.RelPath.Equals("boot/etfsboot.com", StringComparison.OrdinalIgnoreCase)));
        Check("引导环境含 sources/boot.wim",
            infra.Any(t => t.RelPath.Equals("sources/boot.wim", StringComparison.OrdinalIgnoreCase)));

        // DISM 产出顺序：install.swm, install2.swm, install3.swm …
        var swms = new List<string>();
        string first = Path.Combine(swmDir, "install.swm");
        if (File.Exists(first)) swms.Add(first);
        for (int n = 2; ; n++)
        {
            string p = Path.Combine(swmDir, $"install{n}.swm");
            if (!File.Exists(p)) break;
            swms.Add(p);
        }
        Console.WriteLine($"  分卷     : {swms.Count} 个");
        Check("至少识别出 1 个分卷", swms.Count >= 1);
        if (swms.Count == 0) return Fail();

        var allOnDisk = Directory.GetFiles(swmDir, "install*.swm").Length;
        Check($"分卷编号连续（磁盘 {allOnDisk} 个 = 按序识别 {swms.Count} 个）", allOnDisk == swms.Count);
        foreach (var s in swms)
            Check($"分卷 {Path.GetFileName(s)} ≤ ISO9660 上限 4095 MiB",
                new FileInfo(s).Length <= 4095L * MiB);

        // ── 布局规划 ──
        var discs = DiscLayoutPlanner.Plan(infra, swms, maxDiscBytes);
        var layoutErrors = DiscLayoutPlanner.Validate(discs, maxDiscBytes);
        Check("布局校验无错误", layoutErrors.Count == 0);

        foreach (var e in layoutErrors) Console.WriteLine("    ⚠ " + e);
        Check($"规划盘数 = 分卷数({swms.Count})", discs.Count == swms.Count);
        Check("disc1 为引导盘且含引导环境", discs[0].IsBootDisc && discs[0].InfraRelativePaths.Count == infra.Count);
        Check("disc2..N 为纯数据盘", discs.Skip(1).All(d => !d.IsBootDisc && d.InfraRelativePaths.Count == 0));

        // 预测：disc1 = infra + 分卷1，其余 = 单个分卷
        for (int i = 0; i < discs.Count; i++)
        {
            long expect = discs[i].SwmBytes + (i == 0 ? infraBytes : 0);
            Check($"disc{i + 1} 预计体积算式正确", discs[i].TotalBytes == expect);
            Check($"disc{i + 1} 预计不超上限", discs[i].TotalBytes <= maxDiscBytes);
        }

        // ── 逐张构建 ──
        Console.WriteLine();
        Console.WriteLine("  --- 构建 ISO ---");
        var builder = new DiscBuilder();
        builder.Log += l => Console.WriteLine("    " + l);
        var sw = Stopwatch.StartNew();
        var built = new List<string>();
        for (int i = 0; i < discs.Count; i++)
        {
            var d = discs[i];
            string name = d.IsBootDisc ? "disc1-boot.iso" : $"disc{i + 1}-data.iso";
            string outIso = Path.Combine(outDir, name);
            var t0 = Stopwatch.StartNew();
            await builder.BuildAsync(d, sourceRoot, swmDir, outIso,
DiscBuilder.MakeVolumeId($"WIN_DISC{i + 1}"), bootable: d.IsBootDisc, CancellationToken.None, overrides);
            t0.Stop();
            built.Add(outIso);
            Console.WriteLine($"    → {name}  {new FileInfo(outIso).Length / (double)MiB:F0} MiB  ({t0.Elapsed.TotalSeconds:F0}s)");
        }
        sw.Stop();
        Console.WriteLine($"  构建总用时 {sw.Elapsed.TotalMinutes:F1} 分钟");

        // ── 产物校验 ──
        Console.WriteLine();
        Console.WriteLine("  --- 产物校验 ---");
        Check($"生成 {discs.Count} 张 ISO", built.Count == discs.Count);

        for (int i = 0; i < built.Count; i++)
        {
            string iso = built[i];
            string nm = Path.GetFileName(iso);
            Check($"{nm} 存在", File.Exists(iso));
            if (!File.Exists(iso)) continue;

            var b = await File.ReadAllBytesAsync(iso);
            long len = b.Length;
            Check($"{nm} 体积 {len / (double)MiB:F0} MiB ≤ 上限 {maxDiscBytes / (double)MiB:F0} MiB", len <= maxDiscBytes);
            Check($"{nm} 是扇区整数倍", len % 2048 == 0);

            var names = IsoProbe.ListFiles(b);
            bool bootable = i == 0;
            Check($"{nm} 引导记录{(bootable ? "存在" : "不存在")}",
                bootable ? IsoProbe.BootCatalogLba(b) > 0 : IsoProbe.BootCatalogLba(b) <= 0);

            string expectSwm = "sources/" + Path.GetFileName(swms[i]);
            Check($"{nm} 含本盘分卷 {expectSwm}", names.Contains(expectSwm));
            Check($"{nm} 文件数 = {(bootable ? infra.Count + 1 : 1)}",
                names.Count == (bootable ? infra.Count + 1 : 1));

            if (!bootable)
                Check($"{nm} 不含引导环境（避免换盘误引导）", !names.Contains("boot/etfsboot.com"));

            // 分卷内容必须与 DISM 产物逐字节一致
            string hIso = IsoProbe.HashOfFile(b, expectSwm);
            string hSrc = await HashFileAsync(swms[i]);
            Check($"{nm} 内分卷与 DISM 产物哈希一致", hIso == hSrc);

            if (bootable)
            {
                Check($"{nm} 含 sources/boot.wim", names.Contains("sources/boot.wim"));
                Check($"{nm} 含 efi/microsoft/boot/efisys_noprompt.bin",
                    names.Contains("efi/microsoft/boot/efisys_noprompt.bin"));
                Check($"{nm} 不含 install.wim（已由分卷替代）", !names.Contains("sources/install.wim"));

                // 抽查若干引导环境文件的哈希（含中文名文件，如有）
                var samples = names.Where(n => n != expectSwm)
                    .OrderByDescending(n => new FileInfo(Path.Combine(sourceRoot, n.Replace('/', '\\'))).Length)
                    .Take(6).ToList();
                foreach (var rel in samples)
                {
                    // 若该文件被替换（如注入后的 boot.wim），应与替换源比对，而非源卷里的原版。
                    string srcPath =
                        overrides is not null && overrides.TryGetValue(rel, out var ov)
                            ? ov
                            : Path.Combine(sourceRoot, rel.Replace('/', Path.DirectorySeparatorChar));
                    if (!File.Exists(srcPath)) { Check($"{nm} 引导文件源存在 {rel}", false); continue; }
                    Check($"{nm} 引导文件 {rel} 哈希一致",
                        IsoProbe.HashOfFile(b, rel) == await HashFileAsync(srcPath));
                }

                // 若做了 boot.wim 替换，必须确认 ISO 内确实是替换版（FR6 关键断言）
                if (overrides is not null && overrides.TryGetValue("sources/boot.wim", out var bootOvPath))
                {
                    Check($"{nm} 内 boot.wim 为注入版（哈希与替换源一致）",
                        IsoProbe.HashOfFile(b, "sources/boot.wim") == await HashFileAsync(bootOvPath));
                }

                // El Torito 引导映像必须指向 etfsboot.com 与 efisys_noprompt.bin 的实际数据
                VerifyBootImages(b, names, nm);
            }
        }

        // ── 全部分卷覆盖性：无遗漏、无重复 ──
        Console.WriteLine();
        Console.WriteLine("  --- 分卷覆盖性 ---");
        var collected = new List<string>();
        for (int i = 0; i < built.Count; i++)
        {
            var b = await File.ReadAllBytesAsync(built[i]);
            var swmInDisc = IsoProbe.ListFiles(b).FirstOrDefault(n => n.StartsWith("sources/install") && n.EndsWith(".swm"));
            if (swmInDisc is not null) collected.Add(IsoProbe.HashOfFile(b, swmInDisc));
        }
        Check($"每张盘恰好取出 1 个分卷（{collected.Count}/{built.Count}）", collected.Count == built.Count);
        Check("各盘分卷互不相同", collected.Distinct().Count() == collected.Count);
        var srcHashes = new List<string>();
        foreach (var s in swms) srcHashes.Add(await HashFileAsync(s));
        Check("各盘分卷集合与 DISM 产物集合完全一致",
            collected.OrderBy(x => x).SequenceEqual(srcHashes.OrderBy(x => x)));
        Check("分卷顺序与 DISM 卷序一致（换盘顺序正确）",
            collected.SequenceEqual(srcHashes));

        return Fail();
    }

    /// <summary>验证 El Torito 引导目录里记录的 LBA 确实指向 etfsboot.com / efisys_noprompt.bin 的数据。</summary>
    private static void VerifyBootImages(byte[] b, List<string> names, string nm)
    {
        long catLba = IsoProbe.BootCatalogLba(b);
        if (catLba <= 0) { Check($"{nm} 有引导目录", false); return; }
        int c = (int)(catLba * 2048);

        // 校验条目
        Check($"{nm} 引导校验条目 key=0x55AA", b[c + 30] == 0x55 && b[c + 31] == 0xAA);

        uint biosLba = BitConverter.ToUInt32(b, c + 32 + 8);
        ushort biosSect = BitConverter.ToUInt16(b, c + 32 + 6);
        // EFI 条目位于 c+32(BIOS) + 32(段头) = c+96
        uint efiLba = BitConverter.ToUInt32(b, c + 96 + 8);
        ushort efiSect = BitConverter.ToUInt16(b, c + 96 + 6);
        Check($"{nm} BIOS sectCount=8（对齐官方）", biosSect == 8);
        Check($"{nm} EFI sectCount=1（对齐官方）", efiSect == 1);

        // 与卷内真实文件的 extent 比对
        long etfsLba = IsoProbe.ExtentLbaOf(b, "boot/etfsboot.com");
        long efisysLba = IsoProbe.ExtentLbaOf(b, "efi/microsoft/boot/efisys_noprompt.bin");
        Check($"{nm} BIOS 引导映像 LBA 指向 boot/etfsboot.com（{biosLba} == {etfsLba}）", biosLba == etfsLba);
        Check($"{nm} EFI 引导映像 LBA 指向 efisys_noprompt.bin（{efiLba} == {efisysLba}）", efiLba == efisysLba);
    }

    private static async Task<string> HashFileAsync(string path)
    {
        await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20);
        return Convert.ToHexString(await SHA256.HashDataAsync(fs));
    }

    private static void Check(string name, bool ok)
    {
        if (ok) { _pass++; Console.WriteLine($"  PASS  {name}"); }
        else { _fail++; Console.WriteLine($"  FAIL  {name}"); }
    }

    private static int Fail()
    {
        Console.WriteLine();
        Console.WriteLine($"通过 {_pass} / 失败 {_fail}");
        return _fail == 0 ? 0 : 1;
    }
}
