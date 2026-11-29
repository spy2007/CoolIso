using IsoSplitter.Core;
using IsoSplitter.Core.Iso;

namespace IsoWriterTests;

/// <summary>DiscLayoutPlanner 与 DiscBuilder 的验证（合成数据，不需要真实 Windows ISO）。</summary>
internal static class LayoutTests
{
    private const long MiB = 1024L * 1024;

    public static void Run(string work)
    {
        Console.WriteLine();
        Console.WriteLine("=== DiscLayoutPlanner / DiscBuilder ===");
        TestPartSizeMath(work);
        TestPlanDiscCount(work);
        TestIso9660CapIsEnforced(work);
        TestTooSmallLimitRejected(work);
        TestInfraFileTooLargeRejected(work);
        TestVolumeIdNormalization();
        TestCollectInfraExcludesInstallImage(work);
        TestDiscBuilderProducesMountedIso(work);
    }

    private static void Check(string name, bool ok)
    {
        if (ok) Program.Pass(name);
        else Program.Fail(name);
    }

    private static void ExpectThrow(string name, Action a)
    {
        try { a(); Program.Fail(name, "未抛出预期异常"); }
        catch (InvalidOperationException) { Program.Pass(name); }
        catch (Exception ex) { Program.Fail(name, $"抛出非预期类型 {ex.GetType().Name}: {ex.Message}"); }
    }

    // 1) P = min(x - I - 开销, 4095MiB) 的算式验证
    private static void TestPartSizeMath(string work)
    {
        long infra = 500 * MiB;
        long x = 4096 * MiB;
        long p = DiscLayoutPlanner.ComputePartBytes(infra, x);
        long expected = x - infra - DiscLayoutPlanner.OverheadBytes;
        expected = expected / MiB * MiB;
        Check($"分卷预算算式正确（infra=500MiB x=4GiB → {p / MiB}MiB）", p == expected);

        // 引导环境很小时，应被 ISO9660 4095MiB 上限截断
        long p2 = DiscLayoutPlanner.ComputePartBytes(10 * MiB, 8192 * MiB);
        Check($"受 ISO9660 上限截断为 {DiscLayoutPlanner.MaxPartSizeMB}MiB", p2 / MiB == DiscLayoutPlanner.MaxPartSizeMB);
        Check("ISO9660 上限折算为 4095 MiB", DiscLayoutPlanner.MaxPartSizeMB == 4095);
        Check("分卷预算不超过 ISO9660 单文件上限", p2 <= Iso9660Writer.MaxFileLength);
    }

    // 2) 盘数 = 分卷数；disc1 带引导环境，其余不带
    private static void TestPlanDiscCount(string work)
    {
        var dir = Path.Combine(work, "plan1");
        Directory.CreateDirectory(dir);
        var infra = new List<(string, long)> { ("boot/etfsboot.com", 4096), ("setup.exe", 74184) };
        var swms = new List<string>();
        for (int i = 1; i <= 3; i++)
        {
            var f = Path.Combine(dir, i == 1 ? "install.swm" : $"install{i}.swm");
            WriteSparse(f, 300L * MiB);   // 只需长度元数据，稀疏创建避免真实占用
            swms.Add(f);
        }

        var discs = DiscLayoutPlanner.Plan(infra, swms, 4096 * MiB);
        Check("盘数等于分卷数(3)", discs.Count == 3);
        Check("disc1 标记为引导盘", discs[0].IsBootDisc && discs[0].DiscNumber == 1);
        Check("disc1 含引导环境", discs[0].InfraRelativePaths.Count == 2 && discs[0].InfraBytes == 4096 + 74184);
        Check("disc2/3 不含引导环境", discs[1].InfraRelativePaths.Count == 0 && discs[2].InfraBytes == 0);
        Check("分卷按序分配", discs[0].SwmFileName == "install.swm"
            && discs[1].SwmFileName == "install2.swm" && discs[2].SwmFileName == "install3.swm");
        Check("分卷 ISO 内路径统一在 sources/", discs.All(d => d.SwmIsoPath.StartsWith("sources/install")));
        Check("校验通过", DiscLayoutPlanner.Validate(discs, 4096 * MiB).Count == 0);
        foreach (var f in swms) File.Delete(f);
    }

    // 3) 分卷超出预算时必须拒绝（防止产出装不进 DVD 的盘）
    private static void TestIso9660CapIsEnforced(string work)
    {
        var dir = Path.Combine(work, "plan2");
        Directory.CreateDirectory(dir);
        var big = Path.Combine(dir, "install.swm");
        WriteSparse(big, 4200L * MiB);   // > 4095MiB，稀疏创建避免占用真实磁盘/内存
        ExpectThrow("分卷超过 ISO9660 上限时被拒绝",
            () => DiscLayoutPlanner.Plan(new List<(string, long)> { ("setup.exe", 1024) }, new List<string> { big }, 4500 * MiB));
        File.Delete(big);
    }

    // 4) 用户给的 x 太小 → 明确报错而不是静默产出坏盘
    private static void TestTooSmallLimitRejected(string work)
    {
        ExpectThrow("每张上限小于开销时报错", () => DiscLayoutPlanner.ComputePartBytes(0, 1 * MiB));
        ExpectThrow("引导环境挤占全部空间时报错", () => DiscLayoutPlanner.ComputePartBytes(4000 * MiB, 4010 * MiB));
    }

    // 5) 引导环境中若有 >4GiB 文件必须提前拒绝（官方 install.wim 正属此类，须已排除）
    private static void TestInfraFileTooLargeRejected(string work)
    {
        var dir = Path.Combine(work, "plan3");
        Directory.CreateDirectory(dir);
        var huge = Path.Combine(dir, "sources", "install.wim");
        Directory.CreateDirectory(Path.GetDirectoryName(huge)!);
        WriteSparse(huge, 6L * 1024 * MiB);   // 模拟 6GiB，稀疏创建，不占真实磁盘
        ExpectThrow("引导环境含超 4GiB 文件时被拒绝",
            () => DiscLayoutPlanner.Plan(
                new List<(string, long)> { ("sources/install.wim", 6L * 1024 * MiB) },
                new List<string> { huge }, 8192L * MiB));
        File.Delete(huge);
    }

    // 6) 卷标规范化：ISO9660 Level-1 只允许 A-Z 0-9 _，上限 32 字符
    private static void TestVolumeIdNormalization()
    {
        Check("小写转大写", DiscBuilder.MakeVolumeId("ccoma_x64fre") == "CCOMA_X64FRE");
        Check("非法字符替换为下划线", DiscBuilder.MakeVolumeId("WIN-11 DISC.1") == "WIN_11_DISC_1");
        var longName = new string('A', 50);
        Check("截断到 32 字符", DiscBuilder.MakeVolumeId(longName).Length == 32);
        Check("空卷标回退为 WIN_DISC", DiscBuilder.MakeVolumeId("") == "WIN_DISC");
        Check("中文卷标被规范化为下划线", DiscBuilder.MakeVolumeId("镜像1") == "__1");
    }

    // 7) 引导环境收集必须排除 install.wim / install.esd
    private static void TestCollectInfraExcludesInstallImage(string work)
    {
        var fake = Path.Combine(work, "fakesource");
        foreach (var sub in new[] { "boot", "sources", "efi\\microsoft\\boot", "support" })
            Directory.CreateDirectory(Path.Combine(fake, sub));
        Write(Path.Combine(fake, "autorun.inf"), 128);
        Write(Path.Combine(fake, "setup.exe"), 74184);
        Write(Path.Combine(fake, "boot", "etfsboot.com"), 4096);
        Write(Path.Combine(fake, "efi", "microsoft", "boot", "efisys_noprompt.bin"), 1440);
        Write(Path.Combine(fake, "sources", "boot.wim"), 2048);
        Write(Path.Combine(fake, "sources", "install.wim"), 4096);
        Write(Path.Combine(fake, "sources", "install.esd"), 4096);

        var infra = DiscBuilder.CollectInfraFiles(fake);
        Check("排除了 install.wim", !infra.Any(t => t.RelPath.EndsWith("install.wim", StringComparison.OrdinalIgnoreCase)));
        Check("排除了 install.esd", !infra.Any(t => t.RelPath.EndsWith("install.esd", StringComparison.OrdinalIgnoreCase)));
        Check("保留其余 5 个文件", infra.Count == 5);
        Check("相对路径使用正斜杠", infra.All(t => !t.RelPath.Contains('\\')));
        Check("包含 boot/etfsboot.com", infra.Any(t => t.RelPath == "boot/etfsboot.com"));
        Directory.Delete(fake, true);
    }

    // 8) 端到端：DiscBuilder 造出的 disc1 能被 Windows 挂载，且结构与引导参数正确
    private static void TestDiscBuilderProducesMountedIso(string work)
    {
        var fake = Path.Combine(work, "buildsrc");
        Directory.CreateDirectory(Path.Combine(fake, "boot"));
        Directory.CreateDirectory(Path.Combine(fake, "efi", "microsoft", "boot"));
        Directory.CreateDirectory(Path.Combine(fake, "sources"));
        Write(Path.Combine(fake, "autorun.inf"), 128);
        Write(Path.Combine(fake, "setup.exe"), 74184);
        Write(Path.Combine(fake, "boot", "etfsboot.com"), 4096);
        Write(Path.Combine(fake, "boot", "boot.sdi"), 3 * 1024 * 1024);
        Write(Path.Combine(fake, "efi", "microsoft", "boot", "efisys_noprompt.bin"), 1440);
        Write(Path.Combine(fake, "efi", "microsoft", "boot", "bcd"), 16384);
        Write(Path.Combine(fake, "sources", "boot.wim"), 2 * 1024 * 1024);

        var swmDir = Path.Combine(work, "swms");
        Directory.CreateDirectory(swmDir);
        Write(Path.Combine(swmDir, "install.swm"), 4 * 1024 * 1024 + 123);

        var infra = DiscBuilder.CollectInfraFiles(fake);
        var discs = DiscLayoutPlanner.Plan(infra, new List<string> { Path.Combine(swmDir, "install.swm") }, 4096 * MiB);
        Check("构建场景规划出 1 张盘", discs.Count == 1);

        var outIso = Path.Combine(work, "disc1-boot.iso");
        var builder = new DiscBuilder();
        builder.Log += l => Console.WriteLine("      " + l);
        builder.BuildAsync(discs[0], fake, swmDir, outIso, "WIN10_DISC1", bootable: true, CancellationToken.None)
            .GetAwaiter().GetResult();

        Check("disc1 ISO 已生成", File.Exists(outIso));
        var bytes = File.ReadAllBytes(outIso);
        Check("disc1 含 El Torito 引导记录", HasBootRecord(bytes));
        // 注意：必须用 long 比较，4096*MiB 会溢出 int（编译器 CS0652）
        Check($"disc1 体积未超上限（{(bytes.Length / (double)MiB):F0}MiB ≤ 4096MiB）",
            (long)bytes.Length <= 4096L * MiB);
        Check("卷标写入正确", ReadVolumeId(bytes) == "WIN10_DISC1");

        // 进程内解析：分卷与引导环境都应在
        var names = IsoParse.ListAllFiles(bytes);
        Check("分卷在 sources/install.swm", names.Contains("sources/install.swm"));
        Check("引导环境 boot/etfsboot.com 在", names.Contains("boot/etfsboot.com"));
        Check("引导环境 efi/microsoft/boot/efisys_noprompt.bin 在",
            names.Contains("efi/microsoft/boot/efisys_noprompt.bin"));
        Check("分卷内容哈希一致", IsoParse.HashOf(bytes, "sources/install.swm")
            == HashFile(Path.Combine(swmDir, "install.swm")));
    }

    private static bool HasBootRecord(byte[] b)
    {
        for (int i = 16; i < 32; i++)
        {
            int o = i * Iso9660Writer.SectorSize;
            if (o + 6 > b.Length) break;
            if (System.Text.Encoding.ASCII.GetString(b, o + 1, 5) != "CD001") break;
            if (b[o] == 0) return true;
        }
        return false;
    }

    private static string ReadVolumeId(byte[] b) =>
        System.Text.Encoding.ASCII.GetString(b, 16 * Iso9660Writer.SectorSize + 40, 32).TrimEnd('\0', ' ');

    private static void Write(string path, int size)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var data = new byte[size];
        new Random(path.GetHashCode() ^ size).NextBytes(data);
        File.WriteAllBytes(path, data);
    }

    /// <summary>
    /// 稀疏创建一个指定大小的文件：只设置长度，不写入真实数据。
    /// 用于那些只读取文件长度（FileInfo.Length）做规划的测试，避免占用 GB 级磁盘/内存。
    /// </summary>
    private static void WriteSparse(string path, long size)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write);
        fs.SetLength(size);
    }

    private static string HashFile(string path) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)));
}
