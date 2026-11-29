using System.Diagnostics;
using System.Security.Cryptography;
using IsoSplitter.Core;

namespace E2ETests;

/// <summary>
/// 用真实官方 Windows 镜像跑完整拆分流水线(PDR §V2/V4 的前置验证)。
/// 用法:E2ETests.exe &lt;源ISO&gt; &lt;输出目录&gt; [每张上限GiB] [版本索引] [预挂载卷根] [--keep-all]
/// 耗时较长(DISM 导出 + 拆分 + 逐张写 ISO,数分钟到数十分钟)。
/// </summary>
internal static class Program
{
    private const long GiB = 1024L * 1024 * 1024;
    private const long MiB = 1024L * 1024;
    private static int _pass, _fail;

    private static async Task<int> Main(string[] args)
    {
        // --keep-all:保留镜像内全部版本(不 /Export-Image,直接拆分原 install.wim)
        bool keepAll = args.Any(a => string.Equals(a, "--keep-all", StringComparison.OrdinalIgnoreCase));
        args = args.Where(a => !string.Equals(a, "--keep-all", StringComparison.OrdinalIgnoreCase)).ToArray();

        // 只组装模式:跳过 DISM(导出/拆分由外部预先完成),直接验证
        // DiscLayoutPlanner + DiscBuilder + Iso9660Writer 的多盘组装与产物正确性。
        // FR6 验证:WinPE 注入
        if (args.Length >= 1 && args[0] == "--fr6")
        {
            if (args.Length < 3)
            {
                Console.WriteLine("用法: E2ETests.exe --fr6 <源boot.wim> <工作目录>");
                return 2;
            }
            return await Fr6Test.Run(args[1], args[2]);
        }
        if (args.Length >= 1 && args[0] == "--assemble-only")
        {
            if (args.Length < 5)
            {
                Console.WriteLine("用法: E2ETests.exe --assemble-only <源卷根> <分卷目录> <输出目录> <每张上限GiB> [替换boot.wim]");
                return 2;
            }
            string? bootOv = args.Length > 5 ? args[5] : null;
            return await AssembleOnly.Run(args[1], args[2], args[3],
                (long)Math.Floor(double.Parse(args[4], System.Globalization.CultureInfo.InvariantCulture) * GiB), bootOv);
        }

        if (args.Length < 2)
        {
            Console.WriteLine("用法: E2ETests.exe <源ISO> <输出目录> [每张上限GiB=4.38] [版本索引=1] [预挂载卷根] [--keep-all]");
            Console.WriteLine("      预挂载卷根:源 ISO 已挂载的盘符(如 E:\\),提供后流水线不再自行挂载");
            Console.WriteLine("      --keep-all : 保留镜像内全部版本(不导出单版本,直接拆分原 install.wim)");
            return 2;
        }
        string iso = args[0];
        string outDir = args[1];
        double maxGiB = args.Length > 2 && double.TryParse(args[2], out var g) ? g : 4.38;
        int edition = args.Length > 3 && int.TryParse(args[3], out var e) ? e : 1;
        string? premounted = args.Length > 4 && !string.IsNullOrWhiteSpace(args[4]) ? args[4] : null;
        long maxDiscBytes = (long)Math.Floor(maxGiB * GiB);

        Console.WriteLine($"源镜像   : {iso}");
        Console.WriteLine($"输出目录 : {outDir}");
        Console.WriteLine($"每张上限 : {maxGiB} GiB ({maxDiscBytes / MiB} MiB)");
        Console.WriteLine($"版本     : {(keepAll ? "全部版本(保留原 install.wim)" : $"仅索引 {edition}")}");
        Console.WriteLine($"预挂载卷 : {premounted ?? "(由流水线自行挂载)"}");
        Console.WriteLine();

        if (premounted is null && !File.Exists(iso)) { Console.WriteLine("源镜像不存在"); return 2; }

        var sw = Stopwatch.StartNew();
        var job = new SplitJob();
        job.Log += line => Console.WriteLine("  | " + line);
        int lastStage = -1;
        job.StageProgress += (stage, pct) =>
        {
            if (stage != lastStage || pct % 20 == 0)
                Console.WriteLine($"  [{SplitService.Stages[stage]}] {pct}%");
            lastStage = stage;
        };

        SplitJob.Report report;
        try
        {
            report = await job.RunAsync(
                new SplitJob.Options(iso, outDir, maxDiscBytes, edition, premounted,
                    InjectWinPeShl: true, KeepAllEditions: keepAll), CancellationToken.None);
        }
        catch (Exception ex)
        {
            Console.WriteLine();
            Console.WriteLine("流水线异常终止:" + ex.Message);
            Console.WriteLine(ex.StackTrace);
            return 1;
        }
        sw.Stop();
        Console.WriteLine();
        Console.WriteLine($"流水线完成,用时 {sw.Elapsed:hh\\:mm\\:ss}");
        Console.WriteLine();

        // ── 验证 1:产物清单与体积 ──
        Check($"生成 {report.IsoFiles.Count} 张 ISO", report.IsoFiles.Count >= 2 || report.SingleDisc);
        foreach (var name in report.IsoFiles)
        {
            var full = Path.Combine(outDir, name);
            Check($"产物存在 {name}", File.Exists(full));
            if (!File.Exists(full)) continue;
            long len = new FileInfo(full).Length;
            Check($"{name} 体积 {len / (double)MiB:F0} MiB ≤ {maxGiB} GiB", len <= maxDiscBytes);
            Check($"{name} 是扇区整数倍", len % 2048 == 0);
        }
        Check("无布局校验错误", report.ValidationErrors.Count == 0);
        if (report.ValidationErrors.Count > 0)
            foreach (var err in report.ValidationErrors) Console.WriteLine("    ⚠ " + err);

        // ── 验证 2:盘数与分卷一一对应 ──
        Check("盘数等于规划盘数", report.Discs.Count == report.IsoFiles.Count);
        Check("disc1 是引导盘", report.Discs.Count > 0 && report.Discs[0].IsBootDisc);
        Check("非首盘不含引导环境",
            report.Discs.Skip(1).All(d => d.InfraRelativePaths.Count == 0));

        // ── 验证 3:DISM 分卷顺序正确(install.swm, install2.swm, ...)──
        var swmDir = Path.Combine(outDir, "_work", "swm");
        var swms = new List<string>();
        if (Directory.Exists(swmDir))
        {
            string firstSwm = Path.Combine(swmDir, "install.swm");
            if (File.Exists(firstSwm)) swms.Add(firstSwm);
            for (int n = 2; ; n++)
            {
                string p = Path.Combine(swmDir, $"install{n}.swm");
                if (!File.Exists(p)) break;
                swms.Add(p);
            }
        }
        Check($"DISM 产出分卷数 {swms.Count} 与盘数一致", swms.Count == report.IsoFiles.Count);
        if (swms.Count > 0)
        {
            Check("首个分卷名为 install.swm", swms.Any(s => Path.GetFileName(s) == "install.swm"));
            foreach (var s in swms)
                Check($"分卷 {Path.GetFileName(s)} ≤ ISO9660 上限 4095 MiB",
                    new FileInfo(s).Length <= 4095L * MiB);
        }

        // ── 验证 3.5:注入后的 boot.wim 确实被用进 disc1,且 ini 内容逐字正确 ──
        string patchedBootWim = Path.Combine(outDir, "_work", "boot-patched", "boot.wim");
        Check("注入产物 boot-patched\\boot.wim 存在", File.Exists(patchedBootWim));

        // ── 验证 4:disc1 进程内解析(结构/引导/分卷内容一致性)──
        string disc1 = Path.Combine(outDir, report.IsoFiles[0]);
        if (File.Exists(disc1))
        {
            Console.WriteLine();
            Console.WriteLine($"解析 {report.IsoFiles[0]} ...");
            var b = await File.ReadAllBytesAsync(disc1);
            var names = IsoProbe.ListFiles(b);
            Check("disc1 含 boot/etfsboot.com", names.Contains("boot/etfsboot.com"));
            Check("disc1 含 sources/boot.wim", names.Contains("sources/boot.wim"));
            Check("disc1 含 sources/install.swm", names.Contains("sources/install.swm"));
            Check("disc1 含 efi/microsoft/boot/efisys_noprompt.bin",
                names.Contains("efi/microsoft/boot/efisys_noprompt.bin"));
            Check("disc1 含 El Torito 引导目录", IsoProbe.BootCatalogLba(b) > 0);
            Check("disc1 不含 install.wim(已被分卷替代)", !names.Contains("sources/install.wim"));

            // FR6 关键断言:disc1 里的 boot.wim 必须就是注入版
            if (File.Exists(patchedBootWim))
                Check("disc1 内 boot.wim 为注入版(哈希与注入产物一致)",
                    IsoProbe.HashOfFile(b, "sources/boot.wim") == await HashFileAsync(patchedBootWim));

            if (swms.Count > 0)
            {
                var firstSwm = swms.First(s => Path.GetFileName(s) == "install.swm");
                string hIso = IsoProbe.HashOfFile(b, "sources/install.swm");
                string hSrc = await HashFileAsync(firstSwm);
                Check("disc1 内 install.swm 与 DISM 产物逐字节一致", hIso == hSrc);
            }
        }

        // ── 验证 5:disc2 数据盘内容 ──
        if (report.IsoFiles.Count > 1)
        {
            string disc2 = Path.Combine(outDir, report.IsoFiles[1]);
            var b2 = await File.ReadAllBytesAsync(disc2);
            var n2 = IsoProbe.ListFiles(b2);
            Console.WriteLine();
            Console.WriteLine($"解析 {report.IsoFiles[1]} : {string.Join(", ", n2)}");
            Check("disc2 只含一个分卷", n2.Count == 1);
            Check("disc2 分卷在 sources/ 下", n2.Count == 1 && n2[0].StartsWith("sources/"));
            Check("disc2 无引导目录(避免换盘误引导)", IsoProbe.BootCatalogLba(b2) <= 0);
            var secondSwm = swms.FirstOrDefault(s => Path.GetFileName(s) == "install2.swm");
            if (secondSwm is not null && n2.Count == 1)
                Check("disc2 分卷与 DISM install2.swm 一致",
                    IsoProbe.HashOfFile(b2, n2[0]) == await HashFileAsync(secondSwm));
        }

        Console.WriteLine();
        Console.WriteLine($"通过 {_pass} / 失败 {_fail}   总用时 {sw.Elapsed:hh\\:mm\\:ss}");
        return _fail == 0 ? 0 : 1;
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
}