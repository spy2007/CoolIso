using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using IsoSplitter.Core.Iso;

namespace IsoWriterTests;

/// <summary>
/// 端到端验证 Iso9660Writer：
///  A) 结构校验（卷描述符、Joliet 转义序列、扇区对齐）——进程内，无需挂载；
///  B) 进程内回读校验：解析生成的 ISO 字节，遍历 Joliet 目录树，
///     对每个文件按 extent LBA 读取数据并与源文件做 SHA256 比对；
///     同时断言路径表根条目 LEN-DI=1（防止曾经的 CDFS "disk structure corrupted" 回归）；
///  C) 真实挂载回读（Windows Mount-DiskImage）——环境允许时额外执行，失败降级为跳过。
/// </summary>
internal static class Program
{
    private const int Sector = Iso9660Writer.SectorSize;
    private static int _pass, _fail, _skip;

    private static int Main()
    {
        var work = Path.Combine(AppContext.BaseDirectory, "_test-work");
        if (Directory.Exists(work)) Directory.Delete(work, true);
        Directory.CreateDirectory(work);

        try
        {
            RunLayoutChecks(work);
            var iso = BuildSampleIso(work);
            RunParseRoundTrip(iso, work);
            RunMountRoundTrip(iso, work);
            RunLargeDirectoryTest(work);
            LayoutTests.Run(work);
        }
        catch (Exception ex)
        {
            Fail("未捕获异常", ex.ToString());
        }

        Console.WriteLine();
        Console.WriteLine($"通过 {_pass} / 失败 {_fail} / 跳过 {_skip}");
        if (_fail == 0) { try { Directory.Delete(work, true); } catch { } }
        else Console.WriteLine("存在失败项，保留产物：" + work);
        return _fail == 0 ? 0 : 1;
    }

    // ─────────────── A. 结构校验 ───────────────

    private static void RunLayoutChecks(string work)
    {
        var iso = Path.Combine(work, "layout.iso");
        var w = new Iso9660Writer { VolumeId = "TESTLAYOUT" };
        w.AddFile("payload-root.txt", MakeFile(work, "payload-root.txt", 1024));
        w.AddFile("sources/install.swm", MakeFile(work, "sources", "install.swm", 40 * 1024));
        w.Build(iso);

        var b = File.ReadAllBytes(iso);
        Check("ISO 非空", b.Length > 0);
        Check("大小是扇区整数倍", b.Length % Sector == 0);
        Check("PVD@16 类型=1 且 CD001", b[16 * Sector] == 1 && Ascii(b, 16 * Sector + 1, 5) == "CD001");

        bool hasTerm = false;
        for (int i = 16; i < b.Length / Sector; i++)
            if (b[i * Sector] == 255 && Ascii(b, i * Sector + 1, 5) == "CD001") { hasTerm = true; break; }
        Check("存在卷描述符终止符(type=255)", hasTerm);

        int svd = -1;
        for (int i = 17; i < 24; i++)
            if (b[i * Sector] == 2 && Ascii(b, i * Sector + 1, 5) == "CD001") { svd = i; break; }
        Check("存在 Joliet 补充卷描述符(type=2)", svd > 0);
        if (svd > 0)
            Check("Joliet 转义序列 %/E", b[svd * Sector + 88] == 0x25
                && b[svd * Sector + 89] == 0x2F && b[svd * Sector + 90] == 0x45);
        Check("单文件上限常量=4GiB-1", Iso9660Writer.MaxFileLength == 4_294_967_295L);

        // PVD 关键字段的偏移必须精确（曾写错导致光盘无法引导）
        // ECMA-119：文件结构版本在 881；四个 17 字节长日期字段在 813/830/847/864。
        Check("PVD 文件结构版本 @881 == 1（引导失败的直接诱因）", b[16 * Sector + 881] == 1);
        Check("PVD @882 必须为 0（不是文件结构版本）", b[16 * Sector + 882] == 0);
        for (int k = 0; k < 4; k++)
        {
            int off = 16 * Sector + 813 + k * 17;
            bool asciiDigits = true;
            for (int j = 0; j < 16; j++)
            {
                byte ch = b[off + j];
                if (ch is not ((>= (byte)'0') and (<= (byte)'9'))) { asciiDigits = false; break; }
            }
            Check($"PVD 长日期字段 {813 + k * 17} 为 16 个 ASCII 数字", asciiDigits);
            Check($"PVD 长日期字段 {813 + k * 17} 的 GMT 字节为 0", b[off + 16] == 0);
        }
    }

    // ─────────────── 构造样例 ISO ───────────────

    private static string BuildSampleIso(string work)
    {
        var iso = Path.Combine(work, "roundtrip.iso");
        var w = new Iso9660Writer
        {
            VolumeId = "CCCOMA_X64FRE_ZH",
            PublisherId = "MICROSOFT CORPORATION",
            ApplicationId = "MICROSOFT CORPORATION",
        };
        w.AddFile("autorun.inf", MakeFile(work, "autorun.inf", 128));
        w.AddFile("setup.exe", MakeFile(work, "setup.exe", 8192));
        w.AddFile("sources/install.swm", MakeFile(work, "sources", "install.swm", 2 * 1024 * 1024));
        w.AddFile("sources/install2.swm", MakeFile(work, "sources", "install2.swm", 3 * 1024 * 1024 + 777));
        w.AddFile("efi/microsoft/boot/efisys_noprompt.bin", MakeFile(work, "efi", "microsoft", "boot", "efisys_noprompt.bin", 1440));
        w.AddFile("boot/etfsboot.com", MakeFile(work, "boot", "etfsboot.com", 2048));
        w.AddFile("boot/boot.sdi", MakeFile(work, "boot", "boot.sdi", 3 * 1024 * 1024));
        w.AddFile("sources/boot.wim", MakeFile(work, "sources", "boot.wim", 5 * 1024 * 1024 + 31));
        w.AddFile("说明文档.txt", MakeFile(work, "说明文档.txt", 666));
        w.AddDirectory("support");
        w.BiosBootImagePath = "boot/etfsboot.com"; w.BiosBootLoadSize = 8;
        w.EfiBootImagePath = "efi/microsoft/boot/efisys_noprompt.bin";
        w.Build(iso);
        return iso;
    }

    // ─────────────── B. 进程内解析回读（核心，无需挂载）───────────────

    private static void RunParseRoundTrip(string iso, string work)
    {
        var b = File.ReadAllBytes(iso);
        long totalSectors = b.Length / Sector;

        // B1: 路径表根条目必须 LEN-DI=1 且 id=0x00（曾经的 CDFS corrupt 根因）
        int pvd = 16 * Sector;
        int ptLba = (int)U32(b, pvd + 140);
        int ptOff = ptLba * Sector;
        Check("ISO9660 路径表根 LEN-DI=1", b[ptOff] == 1);
        Check("ISO9660 路径表根 id=0x00", b[ptOff + 8] == 0x00);

        // 找 Joliet SVD
        int svd = -1;
        for (int i = 17; i < 24; i++)
            if (b[i * Sector] == 2 && Ascii(b, i * Sector + 1, 5) == "CD001") { svd = i * Sector; break; }
        if (svd < 0) { Fail("找到 Joliet SVD", "未找到 type=2 卷描述符"); return; }
        int jptLba = (int)U32(b, svd + 140);
        Check("Joliet 路径表根 LEN-DI=1", b[jptLba * Sector] == 1);

        // B2: 遍历 Joliet 根目录树，逐文件哈希比对
        long jrootLba = U32(b, svd + 158);
        int ok = 0, bad = 0, dirs = 0;
        WalkJoliet(b, totalSectors, jrootLba, "", work, ref ok, ref bad, ref dirs);
        Check($"Joliet 树文件哈希全部一致（{ok} 个文件，{dirs} 个目录）", bad == 0 && ok >= 8);

        // B3: El Torito 引导目录必须与官方 Windows ISO 实测参数一致（V3 可引导性基础）
        CheckBootCatalog(b, iso);
    }

    /// <summary>
    /// 断言生成的引导目录与官方 Windows ISO 实测值一致。
    /// 官方实测（zh-cn Windows 10 22H2 x64）：
    ///   验证条目 platform=0x00, key=0x55AA, vendor="Microsoft Corporation"
    ///   BIOS 条目  hdr=0x88 media=0(无仿真) loadSeg=0x0000 sysType=0 sectCount=8
    ///   段头       hdr=0x91 platform=0xEF entries=1,段标识全 0
    ///   EFI 条目   hdr=0x88 media=0 loadSeg=0x0000 sysType=0 sectCount=1
    /// </summary>
    private static void CheckBootCatalog(byte[] b, string iso)
    {
        // 先找到 Boot Record Volume Descriptor(type=0)取出引导目录 LBA
        int catLba = -1;
        for (int i = 16; i < 32; i++)
        {
            int o = i * Sector;
            if (o + Sector > b.Length) break;
            if (Ascii(b, o + 1, 5) != "CD001") break;
            if (b[o] == 0) { catLba = (int)U32(b, o + 71); break; }
        }
        if (catLba < 0) { Fail("找到引导记录卷描述符(type=0)", "未找到,ISO 不可引导"); return; }
        Check("存在引导记录卷描述符(type=0)", true);

        int c = catLba * Sector;
        Check("验证条目 headerID=0x01", b[c] == 0x01);
        Check("验证条目 platform=0x00(x86)", b[c + 1] == 0x00);
        Check("验证条目 key=0x55AA", b[c + 30] == 0x55 && b[c + 31] == 0xAA);
        Check("验证条目厂商=Microsoft Corporation",
            Ascii(b, c + 4, 24).TrimEnd('\0', ' ') == "Microsoft Corporation");

        // 校验和:El Torito 1.0 §4.3 要求验证条目 32 字节按 **16 位小端字**累加
        // (忽略进位)结果为 0x0000;尾部 0x55AA 也参与累加。
        //
        // 此处曾按"大端累加 == 0x55AA"断言,等于把写入器的大端算法一起"验证通过"了。
        // 实测官方 Win10/Win11 ISO:小端累加 = 0x0000(合规),大端累加 = 0x04FB(不合规)。
        // 固件按小端校验,故以小端为准;写入器已同步修正。
        int sumLE = 0;
        for (int i = 0; i < 32; i += 2)
            sumLE = (sumLE + (b[c + i] | (b[c + i + 1] << 8))) & 0xFFFF;
        Check("验证条目校验和符合规范(16 位小端字累加 = 0x0000)", sumLE == 0x0000);

        // BIOS 条目
        int p = c + 32;
        Check("BIOS 条目 hdr=0x88(可引导)", b[p] == 0x88);
        Check("BIOS 条目 media=0(无仿真)", b[p + 1] == 0x00);
        Check("BIOS 条目 loadSeg=0x0000(对齐官方)", BitConverter.ToUInt16(b, p + 2) == 0x0000);
        Check("BIOS 条目 sysType=0", b[p + 4] == 0x00);
        Check("BIOS 条目 sectCount=8(对齐官方)", BitConverter.ToUInt16(b, p + 6) == 8);
        Check("BIOS 条目 imageLBA 非零", U32(b, p + 8) != 0);

        // EFI 段头
        p += 32;
        Check("EFI 段头 hdr=0x91(最后一段)", b[p] == 0x91);
        Check("EFI 段头 platform=0xEF", b[p + 1] == 0xEF);
        Check("EFI 段头 entries=1", BitConverter.ToUInt16(b, p + 2) == 1);
        bool segIdZero = true;
        for (int i = 4; i < 32; i++) if (b[p + i] != 0) { segIdZero = false; break; }
        Check("EFI 段头标识全 0(对齐官方)", segIdZero);

        // EFI 条目
        p += 32;
        Check("EFI 条目 hdr=0x88", b[p] == 0x88);
        Check("EFI 条目 media=0(无仿真)", b[p + 1] == 0x00);
        Check("EFI 条目 loadSeg=0x0000", BitConverter.ToUInt16(b, p + 2) == 0x0000);
        Check("EFI 条目 sectCount=1(对齐官方)", BitConverter.ToUInt16(b, p + 6) == 1);
        Check("EFI 条目 imageLBA 非零", U32(b, p + 8) != 0);

        // 引导映像 LBA 必须确实落在对应文件的数据区
        uint biosLba = U32(b, c + 32 + 8);
        uint efiLba = U32(b, c + 96 + 8);
        Check("BIOS 引导映像 LBA 与 EFI 不同（各自独立映像）", biosLba != efiLba);
        Check($"引导映像 LBA 在卷内（bios={biosLba} efi={efiLba} / 总={b.Length / Sector}）",
            biosLba < b.Length / Sector && efiLba < b.Length / Sector);
    }

    private static void WalkJoliet(byte[] b, long totalSectors, long dirLba, string prefix,
        string work, ref int ok, ref int bad, ref int dirs)
    {
        long o = dirLba * Sector;
        long p = o;
        while (p < o + Sector)
        {
            int len = b[p];
            if (len == 0) break;
            int idLen = b[p + 32];
            if (idLen > 1) // 跳过 '.' (0x00) 与 '..' (0x01)
            {
                string name = Encoding.BigEndianUnicode.GetString(b, (int)p + 33, idLen);
                bool isDir = (b[p + 25] & 0x02) != 0;
                long extLba = U32(b, (int)p + 2);
                long extLen = U32(b, (int)p + 10);
                string rel = prefix + name;
                if (isDir)
                {
                    dirs++;
                    WalkJoliet(b, totalSectors, extLba, rel + "\\", work, ref ok, ref bad, ref dirs);
                }
                else
                {
                    string src = Path.Combine(work, rel);
                    if (!File.Exists(src)) { Console.WriteLine($"    NOSRC {rel}"); bad++; }
                    else
                    {
                        var slice = new byte[extLen];
                        Array.Copy(b, extLba * Sector, slice, 0, extLen);
                        string hIso = Convert.ToHexString(SHA256.HashData(slice));
                        string hSrc = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(src)));
                        if (hIso == hSrc) ok++;
                        else { Console.WriteLine($"    FAIL {rel}"); bad++; }
                    }
                }
            }
            p += len;
        }
    }

    // ─────────────── D. 大目录回归（目录记录跨扇区补白）───────────────

    /// <summary>
    /// 回归测试：目录条目多到需要跨多个扇区时，ComputeDirSizes 的预留长度必须与
    /// BuildDirRecords 的实际写入长度完全一致。
    ///
    /// 曾经的缺陷：计算目录大小时未模拟"目录记录不得跨扇区"的补白，导致大目录
    /// （官方 Win10 ISO 的 sources\ 有 850+ 条目）预留空间不足、记录溢出并破坏
    /// 后续区域，表现为 Joliet 树里部分文件丢失（Windows 报 disk structure corrupted）。
    /// 小目录测试永远触发不到该路径，故必须专门覆盖。
    /// </summary>
    private static void RunLargeDirectoryTest(string work)
    {
        Console.WriteLine();
        Console.WriteLine("=== 大目录回归（跨扇区补白）===");
        var big = Path.Combine(work, "big");
        Directory.CreateDirectory(big);

        // 一个目录塞 1200 个文件：每条约 60 字节 → 目录记录约 72KB，跨约 35 个扇区
        var src = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < 1200; i++)
        {
            string rel = $"sources/file{i:D4}.dat";
            src[rel] = MakeFile(big, "sources", $"file{i:D4}.dat", 64 + i % 512);
        }
        // 深层嵌套 + 宽目录，覆盖多级目录的跨界
        for (int i = 0; i < 300; i++)
        {
            string rel = $"efi/microsoft/boot/fonts/font{i:D3}.ttf";
            src[rel] = MakeFile(big, "efi", "microsoft", "boot", "fonts", $"font{i:D3}.ttf", 256);
        }
        // 长文件名（超出 8.3，考验 Level-1 截断与 Joliet 并存）
        for (int i = 0; i < 120; i++)
        {
            string rel = $"support/a-very-long-resource-file-name-{i:D3}.mui";
            src[rel] = MakeFile(big, "support", $"a-very-long-resource-file-name-{i:D3}.mui", 128);
        }

        var iso = Path.Combine(work, "big.iso");
        var w = new Iso9660Writer { VolumeId = "BIGDIRTEST" };
        foreach (var (rel, path) in src) w.AddFile(rel, path);
        w.AddDirectory("emptydir");
        w.Build(iso);

        var b = File.ReadAllBytes(iso);
        Check($"大目录 ISO 生成（{src.Count} 个文件，{b.Length / Sector} 扇区）", b.Length > 0);

        // 1) 目录区不得互相重叠（溢出会直接表现为区间重叠）
        var dirs = CollectDirExtents(b, out int isoRootLba, out int jolietRootLba);
        bool overlap = false;
        var sorted = dirs.OrderBy(d => d.Lba).ToList();
        for (int i = 1; i < sorted.Count; i++)
        {
            var prev = sorted[i - 1];
            long prevEnd = prev.Lba + (prev.Len + Sector - 1) / Sector;
            if (prevEnd > sorted[i].Lba) { overlap = true; break; }
        }
        Check($"目录区间无重叠（共 {dirs.Count} 个目录区）", !overlap);

        // 2) Joliet 树必须完整且每个文件内容正确
        int jok = 0, jbad = 0, jdirs = 0;
        WalkAndVerifyJoliet(b, b.Length / Sector, jolietRootLba, RootDirLen(b, true), "", big, ref jok, ref jbad, ref jdirs);
        Check($"Joliet 树文件全部可解析且哈希一致（{jok}/{src.Count}）", jbad == 0 && jok == src.Count);

        // 3) ISO9660 树条目数应与 Joliet 一致（溢出会导致两侧不一致）
        int iok = 0, ibad = 0, idirs = 0;
        WalkCountIso9660(b, isoRootLba, RootDirLen(b, false), "", ref iok, ref ibad, ref idirs);
        Check($"ISO9660 树文件数与 Joliet 一致（{iok} vs {jok}）", iok == jok);

        // 4) 空目录仍在
        bool hasEmpty = false;
        foreach (var d in WalkIsoNames(b, jolietRootLba, RootDirLen(b, true), "")) if (d == "emptydir/") hasEmpty = true;
        Check("空目录 emptydir 保留", hasEmpty);
    }

    private record struct DirExtent(long Lba, long Len);

    /// <summary>从 PVD/SVD 根开始收集全部目录 extent（用于重叠检测）。</summary>
    private static List<DirExtent> CollectDirExtents(byte[] b, out int isoRootLba, out int jolietRootLba)
    {
        // 根目录的 LBA 与长度都在卷描述符的根目录记录里（@158 = LBA, @166 = 长度）
        isoRootLba = (int)U32(b, 16 * Sector + 158);
        int isoRootLen = (int)U32(b, 16 * Sector + 166);
        jolietRootLba = -1;
        int jolRootLen = 0;
        for (int i = 17; i < 32; i++)
        {
            int o = i * Sector;
            if (o + 6 > b.Length) break;
            if (Ascii(b, o + 1, 5) != "CD001") break;
            if (b[o] == 2) { jolietRootLba = (int)U32(b, o + 158); jolRootLen = (int)U32(b, o + 166); break; }
            if (b[o] == 255) break;
        }

        var result = new List<DirExtent>();
        if (isoRootLba > 0) { result.Add(new DirExtent(isoRootLba, isoRootLen)); CollectIso(b, isoRootLba, isoRootLen, result); }
        if (jolietRootLba > 0) { result.Add(new DirExtent(jolietRootLba, jolRootLen)); CollectJol(b, jolietRootLba, jolRootLen, result); }
        return result;
    }

    private static void CollectIso(byte[] b, long dirLba, long dirLen, List<DirExtent> sink)
    {
        foreach (var e in ReadEntries(b, dirLba, dirLen, joliet: false))
            if (e.IsDir)
            {
                sink.Add(new DirExtent(e.Lba, e.Len));
                CollectIso(b, e.Lba, e.Len, sink);
            }
    }

    private static void CollectJol(byte[] b, long dirLba, long dirLen, List<DirExtent> sink)
    {
        foreach (var e in ReadEntries(b, dirLba, dirLen, joliet: true))
            if (e.IsDir)
            {
                sink.Add(new DirExtent(e.Lba, e.Len));
                CollectJol(b, e.Lba, e.Len, sink);
            }
    }

    private record struct RawEntry(string Name, long Lba, long Len, bool IsDir);

    /// <summary>
    /// 读取一个目录区的全部记录。必须按 <paramref name="dirLen"/>（目录记录里的真实长度）
    /// 跨多个扇区扫描：大目录（如 1200 条目 ≈ 35 扇区）只读一个扇区会漏掉绝大部分条目。
    /// </summary>
    private static List<RawEntry> ReadEntries(byte[] b, long dirLba, long dirLen, bool joliet)
    {
        var list = new List<RawEntry>();
        long o = dirLba * Sector;
        if (o >= b.Length) return list;
        if (dirLen <= 0) dirLen = Sector;   // 防御：长度缺失时至少扫一个扇区
        long end = Math.Min(o + dirLen, b.Length);
        long p = o;
        while (p < end)
        {
            int len = b[p];
            if (len < 2)
            {
                // 记录长度 0 表示扇区内的填充，跳到下一扇区继续
                long next = (p / Sector + 1) * Sector;
                if (next <= p || next >= end) break;
                p = next;
                continue;
            }
            if (p + len > b.Length) break;
            int idLen = b[p + 32];
            if (idLen > 1 && p + 33 + idLen <= b.Length)
            {
                string nm = joliet
                    ? Encoding.BigEndianUnicode.GetString(b, (int)p + 33, idLen)
                    : Encoding.ASCII.GetString(b, (int)p + 33, idLen);
                list.Add(new RawEntry(nm, U32(b, (int)p + 2), U32(b, (int)p + 10), (b[p + 25] & 0x02) != 0));
            }
            p += len;
        }
        return list;
    }

    /// <summary>目录区长度：根目录取卷描述符，子目录取父目录记录中的长度。</summary>
    private static long RootDirLen(byte[] b, bool joliet)
    {
        int vd = 16 * Sector;
        if (joliet)
        {
            for (int i = 17; i < 32; i++)
            {
                int o = i * Sector;
                if (o + 6 > b.Length) break;
                if (Ascii(b, o + 1, 5) != "CD001") break;
                if (b[o] == 2) { vd = o; break; }
                if (b[o] == 255) break;
            }
        }
        return U32(b, vd + 166);
    }

    private static void WalkAndVerifyJoliet(byte[] b, long totalSectors, long dirLba, long dirLen, string prefix,
        string srcRoot, ref int ok, ref int bad, ref int dirs)
    {
        foreach (var e in ReadEntries(b, dirLba, dirLen, joliet: true))
        {
            string rel = prefix + e.Name;
            if (e.IsDir)
            {
                dirs++;
                WalkAndVerifyJoliet(b, totalSectors, e.Lba, e.Len, rel + "/", srcRoot, ref ok, ref bad, ref dirs);
            }
            else
            {
                string srcFile = Path.Combine(srcRoot, rel.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(srcFile)) { Console.WriteLine($"    NOSRC {rel}"); bad++; continue; }
                if (e.Lba * Sector + e.Len > b.Length) { Console.WriteLine($"    OOB {rel}"); bad++; continue; }
                var slice = new byte[e.Len];
                Array.Copy(b, e.Lba * Sector, slice, 0, (int)e.Len);
                if (Convert.ToHexString(SHA256.HashData(slice)) ==
                    Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(srcFile)))) ok++;
                else { Console.WriteLine($"    HASHFAIL {rel}"); bad++; }
            }
        }
    }

    private static void WalkCountIso9660(byte[] b, long dirLba, long dirLen, string prefix, ref int files, ref int bad, ref int dirs)
    {
        foreach (var e in ReadEntries(b, dirLba, dirLen, joliet: false))
        {
            if (e.IsDir) { dirs++; WalkCountIso9660(b, e.Lba, e.Len, prefix + e.Name + "/", ref files, ref bad, ref dirs); }
            else files++;
        }
    }

    private static IEnumerable<string> WalkIsoNames(byte[] b, long dirLba, long dirLen, string prefix)
    {
        foreach (var e in ReadEntries(b, dirLba, dirLen, joliet: true))
        {
            if (e.IsDir)
            {
                yield return prefix + e.Name + "/";
                foreach (var s in WalkIsoNames(b, e.Lba, e.Len, prefix + e.Name + "/")) yield return s;
            }
        }
    }

    // ─────────────── C. 真实挂载（环境允许时）───────────────

    private static void RunMountRoundTrip(string iso, string work)
    {
        var cmd = "$ErrorActionPreference='Stop';" +
                  "$m = Mount-DiskImage -ImagePath '" + iso + "' -PassThru;" +
                  "Start-Sleep -Milliseconds 2000;" +
                  "$d = ($m | Get-Volume).DriveLetter;" +
                  "Write-Output ('DRIVE=' + $d)";
        var (exit, so, se) = Run("powershell.exe",
            ["-NoProfile", "-NonInteractive", "-Command", cmd], TimeSpan.FromSeconds(90));
        var m = System.Text.RegularExpressions.Regex.Match(so, @"DRIVE=([A-Z])");
        if (exit != 0 || !m.Success)
        {
            Console.WriteLine("  [挂载回读跳过：环境不允许子进程挂载] " + FirstLine(se, so));
            _skip++;
            return;
        }
        string vol = m.Groups[1].Value + ":\\";
        try
        {
            var files = Directory.GetFiles(vol, "*", SearchOption.AllDirectories);
            Check($"挂载后可枚举文件（{files.Length} 个）", files.Length >= 9);
            int ok = 0;
            foreach (var f in files)
            {
                var rel = f.Substring(vol.Length);
                var src = Path.Combine(work, rel);
                if (File.Exists(src) && Hash(f) == Hash(src)) ok++;
            }
            Check($"挂载后按名读取哈希一致（{ok} 个）", ok >= 8);
            Check("挂载后空目录 support 存在", Directory.Exists(Path.Combine(vol, "support")));
        }
        finally
        {
            Run("powershell.exe", ["-NoProfile", "-NonInteractive", "-Command",
                $"Dismount-DiskImage -ImagePath '{iso}' | Out-Null"], TimeSpan.FromSeconds(60));
        }
    }

    // ─────────────── 辅助 ───────────────

    private static uint U32(byte[] b, int off) => BitConverter.ToUInt32(b, off);
    private static string Ascii(byte[] b, int off, int n) => Encoding.ASCII.GetString(b, off, n);

    private static (int Exit, string Out, string Err) Run(string file, string[] args, TimeSpan timeout)
    {
        var psi = new ProcessStartInfo(file) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        try
        {
            using var p = Process.Start(psi)!;
            string o = "", e = "";
            var t1 = Task.Run(() => o = p.StandardOutput.ReadToEnd());
            var t2 = Task.Run(() => e = p.StandardError.ReadToEnd());
            if (!p.WaitForExit((int)timeout.TotalMilliseconds)) { try { p.Kill(true); } catch { } return (-1, o, "timeout"); }
            Task.WaitAll(t1, t2);
            return (p.ExitCode, o, e);
        }
        catch (Exception ex) { return (-1, "", ex.Message); }
    }

    private static string FirstLine(params string[] cs)
    {
        foreach (var c in cs)
            foreach (var ln in c.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            { var t = ln.Trim(); if (t.Length > 0) return t; }
        return "";
    }

    /// <summary>在 dir 下按任意层级子目录创建伪随机文件；最后一个参数是字节大小，其余为路径片段。</summary>
    private static string MakeFile(string dir, params object[] args)
    {
        int size = Convert.ToInt32(args[^1]);
        var parts = args[..^1].Select(a => (string)a).ToArray();
        var d = Path.Combine(new[] { dir }.Concat(parts[..^1]).ToArray());
        Directory.CreateDirectory(d);
        var path = Path.Combine(d, parts[^1]);
        var data = new byte[size];
        new Random(parts[^1].GetHashCode() ^ size).NextBytes(data);
        File.WriteAllBytes(path, data);
        return path;
    }

    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    private static void Check(string name, bool ok)
    {
        if (ok) Pass(name);
        else Fail(name);
    }

    // 供 LayoutTests 共用同一套计数器与输出格式
    internal static void Pass(string name) { _pass++; Console.WriteLine($"  PASS  {name}"); }
    internal static void Fail(string name, string? why = null)
    {
        _fail++;
        Console.WriteLine(why is null ? $"  FAIL  {name}" : $"  FAIL  {name}  ({why})");
    }
}
