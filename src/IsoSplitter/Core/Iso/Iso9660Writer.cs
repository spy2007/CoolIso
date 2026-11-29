using System.IO;
using System.Text;

namespace IsoSplitter.Core.Iso;

/// <summary>
/// 原生 ISO9660 + Joliet + El Torito 镜像写入器（ECMA-119 / 系统区 2048 字节扇区）。
///
/// 为什么自己写而不用 oscdimg/xorriso：满足 PDR §D7「零额外安装」——用户机不需要 ADK，
/// 工具也不必再分发第三方 GPL 二进制；同时能精确控制多盘布局与 BIOS/UEFI 双引导记录。
///
/// 已知硬约束（ISO9660 目录记录的 extent 长度为 32 位）：
///   单文件 ≤ 4,294,967,295 字节（4.00 GiB）。超过需用 UDF，本版不支持。
///   这也是 PDR §D5 中「每张体积上限」实际可取到的最大值来源。
///
/// 名称策略：ISO9660 主卷描述符使用 Level 1 兼容的 8.3 大写名（保证最老驱动器可读），
/// 真实文件名（含小写、长名、中文）由 Joliet 补充卷描述符承载 —— 与微软官方 Windows ISO 一致。
/// </summary>
public sealed class Iso9660Writer
{
    public const int SectorSize = 2048;
    public const long MaxFileLength = uint.MaxValue; // 4 GiB - 1

    // ── 卷标识 ──
    public string VolumeId { get; set; } = "WINDOWS_ISO";
    public string SystemId { get; set; } = "";
    // 卷集标识符：官方 ISO 用卷标本身填充（不是空）。某些固件会检查此字段。
    public string VolumeSetId { get; set; } = "";
    public string PublisherId { get; set; } = "IsoSplitter";
    // 应用标识符：官方 Windows ISO 由 CDIMAGE 生成，值为 "CDIMAGE 2.56 (01/01/2005 TM)"。
    // 对齐官方有助于固件识别为"Windows 安装介质"（best-effort）。
    public string ApplicationId { get; set; } = "CDIMAGE 2.56 (01/01/2005 TM)";

    /// <summary>
    /// 是否输出 Joliet 补充卷描述符（SVD）。
    /// 注意：官方 Windows ISO **没有** Joliet SVD，其描述符序列是
    /// PVD(16) → BootRecord(17) → Terminator(18)。部分 BIOS 对序列中多出的
    /// SVD 敏感，可能导致判定光盘不可引导（"Operating System not found"）。
    /// 默认 true 保留长文件名/Unicode 支持；若引导失败可设为 false 做对照。
    /// </summary>
    public bool EnableJoliet { get; set; } = true;

    /// <summary>
    /// 是否在 ISO9660 终止符之后追加 UDF 卷识别序列（BEA01/NSR02/TEA01）。
    /// 官方 Windows ISO 包含它们；实测缺少时部分固件（VMware BIOS）判定介质
    /// 不可引导，报 "Operating System not found" 且不读引导目录。默认开启。
    /// </summary>
    public bool EnableUdfRecognition { get; set; } = true;

    /// <summary>是否写入了 El Torito 引导记录卷描述符（设置任一引导映像即为 true）。</summary>
    private bool HasBootDescriptor =>
        HasRawBoot || BiosBootImagePath is not null || EfiBootImagePath is not null;

    // ── 引导（El Torito）──
    /// <summary>BIOS 引导映像的 ISO 内路径，如 "boot/etfsboot.com"；null 表示不可引导。</summary>
    public string? BiosBootImagePath { get; set; }
    /// <summary>BIOS 引导映像的扇区载入数（oscdimg 对 etfsboot.com 使用 8）。</summary>
    public int BiosBootLoadSize { get; set; } = 8;
    /// <summary>UEFI 引导映像的 ISO 内路径，如 "efi/microsoft/boot/efisys_noprompt.bin"。</summary>
    public string? EfiBootImagePath { get; set; }
    /// <summary>UEFI 引导映像扇区载入数；官方 Windows ISO 实测为 1。</summary>
    public int EfiBootLoadSize { get; set; } = 1;

    // ── 原样引导目录(PDR v3.0 §7.4 / R24)──
    /// <summary>
    /// 原样复用的 El Torito 引导目录(2048 字节)。
    ///
    /// 设置后,写入器<b>不再重建引导目录</b>,而是把这份原始目录写入新 ISO,
    /// 仅把其中各引导条目的 loadRBA 改写到新 ISO 的实际位置。
    ///
    /// 为什么需要:FirPE 的引导映像没有任何同名可见文件可引用(实测其 ISO 根目录
    /// 不存在 ETFSBOOT.COM / EFISYS.BIN),而引导目录由 GRUB4/bootmgr 定制,
    /// 段头、平台、保留字节等细节都不能凭猜测重建。
    /// </summary>
    public byte[]? RawBootCatalog { get; set; }

    /// <summary>原样 BIOS 引导映像字节(no-emulation),配合 <see cref="RawBootCatalog"/> 使用。</summary>
    public byte[]? RawBiosBootImage { get; set; }

    /// <summary>原样 EFI 引导映像字节,配合 <see cref="RawBootCatalog"/> 使用。</summary>
    public byte[]? RawEfiBootImage { get; set; }

    /// <summary>原样 BIOS 引导映像在 RawBootCatalog 中的条目序号(0 起)。</summary>
    public int RawBiosEntryIndex { get; set; }

    /// <summary>原样 EFI 引导映像在 RawBootCatalog 中的条目序号;负数表示无。</summary>
    public int RawEfiEntryIndex { get; set; } = 1;

    /// <summary>是否走"原样引导目录"模式。</summary>
    private bool HasRawBoot => RawBootCatalog is not null && (RawBiosBootImage is not null || RawEfiBootImage is not null);

    private const long SystemAreaSectors = 16;   // 0..15 保留给系统区/MBR
    private const long PvdLba = 16;
    private const long BootRecLba = 17;
    private const long SvdLba = 18;
    private const long TermLba = 19;
    // 卷描述符区从 16 开始；实际占用扇区数取决于启用了哪些描述符：
    //   PVD(16) + 引导记录(17,可选) + SVD(18,可选) + 终止符 + UDF 识别序列(3,可选)
    // 数据区必须从描述符区之后开始，否则路径表/目录会覆盖描述符。
    private long FirstDataLba =>
        16
        + 1                                    // PVD
        + (HasBootDescriptor ? 1 : 0)          // Boot Record
        + (EnableJoliet ? 1 : 0)               // Joliet SVD
        + 1                                    // Terminator
        + (EnableUdfRecognition ? 3 : 0);      // BEA01/NSR02/TEA01

    private readonly Node _root = Node.NewDir("", "");
    private readonly List<Node> _files = new();

    private sealed class Node
    {
        public string JolietName = "";        // 真实名（UCS-2 编码时 ≤64 字符）
        public string IsoName = "";           // Level-1 名，大写，8.3
        public bool IsDir;
        public Node? Parent;
        public List<Node> Children = new();
        public string? SourceFile;            // 磁盘上的实体文件（避免复制）
        public long Length;

        public int PathNumber;                // 路径表编号（广度优先）
        public long IsoLba, JolietLba;        // 目录记录所在扇区
        public int IsoDirBytes, JolietDirBytes;
        public long DataLba;                  // 文件数据扇区

        public static Node NewDir(string iso, string joliet) =>
            new() { IsDir = true, IsoName = iso, JolietName = joliet };
    }

    // ───────────────────────── 公共 API ─────────────────────────

    /// <summary>加入一个目录（可只创建空目录）。</summary>
    public void AddDirectory(string isoPath)
    {
        Resolve(isoPath, createMissing: true);
    }

    /// <summary>加入一个文件：<paramref name="isoPath"/> 为镜像内路径，<paramref name="sourceFile"/> 为磁盘实体。</summary>
    public void AddFile(string isoPath, string sourceFile)
    {
        var len = new FileInfo(sourceFile).Length;
        if (len > MaxFileLength)
            throw new InvalidOperationException(
                $"文件 {isoPath} 为 {len / (double)(1024 * 1024 * 1024):F2} GiB，超过 ISO9660 单文件上限 4.00 GiB。" +
                "请减小拆分体积上限后重试（见 PDR §D5）。");

        var node = Resolve(isoPath, createMissing: true);
        node.IsDir = false;
        node.SourceFile = sourceFile;
        node.Length = len;
        _files.Add(node);
    }

    /// <summary>生成 ISO 文件。已有同名文件会被覆盖。</summary>
    public void Build(string outputIso)
    {
        if (_files.Count == 0 && _root.Children.Count == 0)
            throw new InvalidOperationException("镜像内容为空，拒绝生成。");

        AssignIsoNames();
        AssignPathNumbers();

        // 1) 目录记录字节数（只依赖名称，不依赖 LBA）
        ComputeDirSizes(isoMode: true);
        ComputeDirSizes(isoMode: false);

        // 2) 布局：引导目录 → 路径表 → 目录区 → 文件数据
        //    官方 Windows ISO 的顺序是：PVD(16) BRVD(17) Terminator(18) 引导目录(22) 路径表(23) …
        //    即引导目录紧邻卷描述符区、位于低位 LBA。早期实现把它放在所有目录记录之后
        //    （LBA 251），实测会导致部分 BIOS 报 "Operating System not found"。
        long lba = FirstDataLba;

        // 引导目录紧跟描述符区，占用第 20 号扇区（官方为 22，中间是路径表预留；位置在低位区即可）
        long bootCatalogLba = 0;
        Node? biosNode = BiosBootImagePath is null ? null : FindByIsoPath(BiosBootImagePath);
        Node? efiNode = EfiBootImagePath is null ? null : FindByIsoPath(EfiBootImagePath);
        // 两种引导模式互斥:文件树引用模式(旧)与 原样字节模式(新,R24 要求)
        bool hasRaw = HasRawBoot;
        bool hasBoot = hasRaw || biosNode is not null || efiNode is not null;
        if (hasBoot) bootCatalogLba = lba++;

        long pathLLba = lba; lba += Sectors(PathTableSize(isoMode: true));
        long pathMLba = lba; lba += Sectors(PathTableSize(isoMode: true));
        long jpathLLba = lba; lba += Sectors(PathTableSize(isoMode: false));
        long jpathMLba = lba; lba += Sectors(PathTableSize(isoMode: false));

        foreach (var d in EnumDirsBfs())
        {
            d.IsoLba = lba;
            lba += Sectors(Math.Max(d.IsoDirBytes, SectorSize));
        }
        foreach (var d in EnumDirsBfs())
        {
            d.JolietLba = lba;
            lba += Sectors(Math.Max(d.JolietDirBytes, SectorSize));
        }

        // 3) 路径表内容（此刻目录 LBA 已确定）
        var pathL = BuildPathTable(isoMode: true, bigEndian: false);
        var pathM = BuildPathTable(isoMode: true, bigEndian: true);
        var jpathL = BuildPathTable(isoMode: false, bigEndian: false);
        var jpathM = BuildPathTable(isoMode: false, bigEndian: true);

        // 4) 引导映像优先分配(紧跟引导目录,占用低位 LBA)。
        //    官方 Windows ISO 的引导映像位于 LBA 516/518 这类低位;实测若把它们排到
        //    文件数据区末尾(如 LBA 2642/14705),VMware BIOS 会在枚举阶段直接判定
        //    光盘不可引导(不发送任何 SCSI 命令,报 "Operating System not found")。
        var bootNodes = new List<Node>();
        if (biosNode is not null) bootNodes.Add(biosNode);
        if (efiNode is not null && efiNode != biosNode) bootNodes.Add(efiNode);
        var bootNodeSectors = new Dictionary<Node, long>();
        foreach (var bn in bootNodes)
        {
            // 关键:引导映像必须独占它所声明要加载的扇区数。
            //
            // El Torito 段头/初始条目里的 sectCount 告诉固件"从 loadRBA 起连续加载多少扇区"。
            // 若这里只按文件实际长度分配(boot\etfsboot.com 只有 4096 字节 = 2 扇区),
            // 而声明的 sectCount 是 8,那么第 3..8 扇区会落到下一个文件的数据上 ——
            // 固件加载到的引导代码被污染,BIOS 直接判定介质不可引导。
            long need = Math.Max(Sectors(bn.Length), bn == biosNode ? BiosBootLoadSize : EfiBootLoadSize);
            bn.DataLba = lba;
            bootNodeSectors[bn] = need;
            lba += need;
        }

        // 4b) 原样引导模式:BIOS / EFI 引导映像各占一段,按原始字节长度分配并扇区对齐。
        long rawBiosLba = 0, rawEfiLba = 0;
        long rawBiosSectors = 0, rawEfiSectors = 0;
        if (hasRaw)
        {
            if (RawBiosBootImage is not null)
            {
                rawBiosSectors = Sectors(RawBiosBootImage.Length);
                rawBiosLba = lba;
                lba += rawBiosSectors;
            }
            if (RawEfiBootImage is not null)
            {
                rawEfiSectors = Sectors(RawEfiBootImage.Length);
                rawEfiLba = lba;
                lba += rawEfiSectors;
            }
        }

        // 5) 其余文件数据区（按加入顺序，扇区对齐）
        foreach (var f in _files)
        {
            if (bootNodes.Contains(f)) continue;   // 已在上一步分配
            f.DataLba = lba;
            lba += Sectors(f.Length);
        }

        long totalSectors = lba;
        // 引导映像预留的扇区数多于文件本身时,必须把尾部补零占位,
        // 否则后续文件的写入会落进固件按 sectCount 读取的范围内(见上方说明)。
        var bootReservedBytes = bootNodeSectors.ToDictionary(kv => kv.Key, kv => kv.Value * SectorSize);

        // 引导目录:原样模式复用原始目录(仅改写 loadRBA),否则按官方参数重建。
        byte[]? bootCatalog = hasBoot
            ? (hasRaw
                ? BuildBootCatalogFromRaw(rawBiosLba, rawEfiLba)
                : BuildBootCatalog(biosNode?.DataLba ?? 0, efiNode?.DataLba ?? 0,
                                   biosNode is not null, efiNode is not null))
            : null;

        // ── 写出 ──
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputIso))!);
        using var fs = new FileStream(outputIso, FileMode.Create, FileAccess.Write, FileShare.None,
                                      1 << 20, FileOptions.SequentialScan);

        // 系统区（16 扇区）留空：DVD 启动只需 El Torito 引导记录。
        WriteZeros(fs, SystemAreaSectors * SectorSize);

        fs.Write(BuildVolumeDescriptor(1, totalSectors, pathL.Length, pathLLba, pathMLba,
                                       rootLba: _root.IsoLba, rootSize: _root.IsoDirBytes, joliet: false));
        if (hasBoot) fs.Write(BuildBootRecordDescriptor(bootCatalogLba));
        if (EnableJoliet)
        {
            fs.Write(BuildVolumeDescriptor(2, totalSectors, jpathL.Length, jpathLLba, jpathMLba,
                                           rootLba: _root.JolietLba, rootSize: _root.JolietDirBytes, joliet: true));
        }
        fs.Write(BuildTerminator());

        // UDF 卷识别序列（BEA01 / NSR02 / TEA01）。
        // 官方 Windows ISO 在 ISO9660 终止符之后紧跟这三条记录。
        // 缺少它们会导致部分固件（实测 VMware BIOS）判定介质不可引导，
        // 表现为 "Operating System not found" 且完全不读引导目录。
        if (EnableUdfRecognition)
        {
            fs.Write(BuildUdfRecognition(0, "BEA01"));
            fs.Write(BuildUdfRecognition(0, "NSR02"));
            fs.Write(BuildUdfRecognition(0, "TEA01"));
        }

        WriteAtSector(fs, pathLLba, pathL);
        WriteAtSector(fs, pathMLba, pathM);
        WriteAtSector(fs, jpathLLba, jpathL);
        WriteAtSector(fs, jpathMLba, jpathM);

        foreach (var d in EnumDirsBfs())
            WriteAtSector(fs, d.IsoLba, BuildDirRecords(d, isoMode: true));
        foreach (var d in EnumDirsBfs())
            WriteAtSector(fs, d.JolietLba, BuildDirRecords(d, isoMode: false));

        if (bootCatalog is not null)
            WriteAtSector(fs, bootCatalogLba, bootCatalog);

        // 原样引导映像:直接写入提取自源 ISO 的原始字节。
        if (hasRaw)
        {
            if (RawBiosBootImage is not null)
            {
                fs.Seek(rawBiosLba * SectorSize, SeekOrigin.Begin);
                fs.Write(RawBiosBootImage, 0, RawBiosBootImage.Length);
                long pad = rawBiosSectors * SectorSize - RawBiosBootImage.Length;
                if (pad > 0) WriteZeros(fs, pad);
            }
            if (RawEfiBootImage is not null)
            {
                fs.Seek(rawEfiLba * SectorSize, SeekOrigin.Begin);
                fs.Write(RawEfiBootImage, 0, RawEfiBootImage.Length);
                long pad = rawEfiSectors * SectorSize - RawEfiBootImage.Length;
                if (pad > 0) WriteZeros(fs, pad);
            }
        }

        foreach (var f in _files)
        {
            if (f.SourceFile is null) continue;
            fs.Seek(f.DataLba * SectorSize, SeekOrigin.Begin);
            using var src = new FileStream(f.SourceFile, FileMode.Open, FileAccess.Read, FileShare.Read,
                                           1 << 20, FileOptions.SequentialScan);
            src.CopyTo(fs, 1 << 20);

            // 引导映像:文件本身不足预留扇区数时,把剩余部分明确写成 0。
            // totalSectors 已把这些扇区算进布局,这里只是保证内容确定(不依赖文件系统空洞)。
            if (bootReservedBytes.TryGetValue(f, out long reserved) && f.Length < reserved)
            {
                long gap = reserved - f.Length;
                fs.Seek(f.DataLba * SectorSize + f.Length, SeekOrigin.Begin);
                WriteZeros(fs, gap);
            }
        }

        fs.SetLength(totalSectors * SectorSize);
        fs.Flush(flushToDisk: true);
    }

    /// <summary>路径表字节数。必须与 BuildPathTable 的输出严格一致，
    /// 否则卷描述符声明的表长与实际不符，Windows CDFS 会判为卷损坏。</summary>
    private int PathTableSize(bool isoMode)
    {
        int size = 0;
        foreach (var d in EnumDirsBfs())
        {
            // 根目录标识符是单个 0x00 字节（LEN-DI=1），与 BuildPathTable 保持一致
            int idLen = d == _root
                ? 1
                : (isoMode ? d.IsoName.Length : d.JolietName.Length * 2);
            size += 8 + idLen + (idLen % 2);
        }
        return size;
    }

    // ───────────────────────── 树构建 ─────────────────────────

    private Node Resolve(string isoPath, bool createMissing)
    {
        var parts = isoPath.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        var cur = _root;
        for (int i = 0; i < parts.Length; i++)
        {
            bool last = i == parts.Length - 1;
            var name = parts[i];
            var child = cur.Children.FirstOrDefault(c =>
                string.Equals(c.JolietName, name, StringComparison.OrdinalIgnoreCase));
            if (child is null)
            {
                if (!createMissing) throw new InvalidOperationException($"ISO 内不存在路径：{isoPath}");
                child = Node.NewDir("", name);
                child.Parent = cur;
                cur.Children.Add(child);
            }
            cur = child;
        }
        return cur;
    }

    private Node? FindByIsoPath(string isoPath)
    {
        var parts = isoPath.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        var cur = _root;
        foreach (var p in parts)
        {
            cur = cur.Children.FirstOrDefault(c =>
                string.Equals(c.JolietName, p, StringComparison.OrdinalIgnoreCase))!;
            if (cur is null) return null;
        }
        return cur;
    }

    /// <summary>为每个节点生成唯一的 Level-1（8.3 大写）标识符。</summary>
    private void AssignIsoNames()
    {
        _root.IsoName = "";
        // 逐目录保证 8.3 名唯一。早期实现用固定的 ~1..~99 去重且硬编码 99 上限，
        // 遇到官方 sources\（数百文件）或大量长名截断后同名的目录会抛异常；
        // 且 '~' 不是 Level-1 合法字符。改为无上限的 base-36 计数后缀。
        foreach (var dir in EnumDirsBfs())
        {
            var used = new HashSet<string>(StringComparer.Ordinal);
            foreach (var c in dir.Children)
                c.IsoName = UniqueLevel1Name(c.JolietName, c.IsDir, used);
        }
    }

    /// <summary>在给定目录的已用名集合内，生成唯一的 Level-1 8.3 名。</summary>
    private static string UniqueLevel1Name(string jolietName, bool isDir, HashSet<string> used)
    {
        string first = MakeLevel1Name(jolietName, isDir);
        if (used.Add(first)) return first;

        // 冲突：拆出基名与扩展名，用 "_" + base36(n) 作后缀并截断基名以容纳后缀（≤8 字符）。
        string baseName = first, ext = "";
        int dot = first.IndexOf('.');
        if (dot >= 0) { baseName = first[..dot]; ext = first[(dot + 1)..]; }

        for (int n = 1; n < 1_000_000_000; n++)
        {
            string suffix = "_" + ToBase36(n);
            int keep = Math.Max(0, 8 - suffix.Length);
            string cand = Truncate(baseName, keep) + suffix;
            if (ext.Length > 0) cand += "." + ext;
            if (used.Add(cand)) return cand;
        }
        throw new InvalidOperationException("目录内文件过多，无法生成唯一 8.3 名称。");
    }

    private static string ToBase36(int n)
    {
        if (n <= 0) return "0";
        const string digits = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ";
        var sb = new StringBuilder();
        while (n > 0) { sb.Insert(0, digits[n % 36]); n /= 36; }
        return sb.ToString();
    }

    /// <summary>
    /// 生成 ISO9660 主卷用的标识符（Level 2）。
    ///
    /// 为什么不沿用 Level 1 的 8.3：实测 FirPE 的 ISO 采用 **Level 2**，
    /// 目录内有 MEMTEST.EXE（11 字符）、SETUPLDR.BIN（12 字符）这类长名，
    /// 而 FirPE 的钩子文件名 afterDesktop.cmd 更是 16 字符。
    /// 若按 8.3 截断，afterDesktop.cmd 会变成 AFTERDES.CMD，
    /// FirPE 的 `%ProfileRoot%\Hooks\%~nx0` 查找必然落空，钩子永不执行。
    ///
    /// ECMA-119 允许 Level 2 单名最长 30 个字符 + "." + 扩展；这里取 31 作上限。
    /// </summary>
    private static string MakeLevel1Name(string name, bool isDir)
    {
        var baseName = name;
        var ext = "";
        int dot = name.LastIndexOf('.');
        // 仅当 "." 不在首位且后面还有内容时，才拆成 基名 + 扩展名
        if (dot > 0 && dot < name.Length - 1)
        {
            baseName = name[..dot];
            ext = name[(dot + 1)..];
        }

        baseName = Sanitize(baseName, 30);
        if (!isDir)
        {
            // 扩展名同样保留原样（不强制 3 位），但整体不超过 31
            ext = Sanitize(ext, 30);
        }
        else
        {
            ext = "";
        }

        var result = (ext.Length > 0) ? baseName + "." + ext : baseName;
        if (result.Length > 31) result = result[..31];
        return result.Length == 0 ? "_" : result.ToUpperInvariant();
    }

    private static string Sanitize(string s, int max)
    {
        var sb = new StringBuilder(max);
        foreach (var ch in s)
        {
            if (sb.Length >= max) break;
            // ECMA-119 d-characters：A-Z 0-9 _ ；另外保留 - 与 .
            // 实测 FirPE 的 ISO 里存在 BOOT\ZH-CN 这类带连字符的目录名，
            // 若替换成下划线（ZH_CN），bootmgr 按原路径将找不到资源。
            sb.Append(ch is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9'
                      or '_' or '-' or '.' ? ch : '_');
        }
        return sb.ToString();
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];

    /// <summary>广度优先编号（路径表要求父先于子）。</summary>
    private void AssignPathNumbers()
    {
        int n = 1;
        foreach (var d in EnumDirsBfs()) d.PathNumber = n++;
    }

    private IEnumerable<Node> EnumDirsBfs()
    {
        var q = new Queue<Node>();
        q.Enqueue(_root);
        while (q.Count > 0)
        {
            var d = q.Dequeue();
            yield return d;
            foreach (var c in d.Children.Where(c => c.IsDir).OrderBy(c => c.IsoName, StringComparer.Ordinal))
                q.Enqueue(c);
        }
    }

    // ───────────────────────── 目录记录 ─────────────────────────

    private void ComputeDirSizes(bool isoMode)
    {
        foreach (var d in EnumDirsBfs())
        {
            // 必须与 BuildDirRecords 使用完全相同的补白规则，否则预留空间会小于实际写入量，
            // 导致目录记录溢出、破坏后续区域（Joliet 目录树）—— 大目录（数百条目）必然触发。
            // 关键：目录记录不得跨扇区，若下一条记录会跨界，先补零到扇区边界，这段补白要计入总长。
            long pos = 0;
            foreach (var entry in DirEntriesInOrder(d))
            {
                int len = DirRecordBytes(entry, isoMode);
                if (pos / SectorSize != (pos + len - 1) / SectorSize)   // 记录会跨扇区
                    pos += SectorSize - (pos % SectorSize);             // 补白到下一扇区
                pos += len;
            }
            int tail = (int)(pos % SectorSize);
            if (tail != 0) pos += SectorSize - tail;                    // 末尾补齐到扇区整数倍
            if (isoMode) d.IsoDirBytes = (int)pos; else d.JolietDirBytes = (int)pos;
        }
    }

    /// <summary>目录记录的实际条目顺序：'.'、'..'，其余按 ISO9660 标识符排序。</summary>
    private static IEnumerable<DirEntry> DirEntriesInOrder(Node d)
    {
        yield return DirEntry.Self;
        yield return DirEntry.Parent;
        foreach (var c in d.Children.OrderBy(c => c.IsoName, StringComparer.Ordinal))
            yield return DirEntry.Child(c);
    }

    private readonly record struct DirEntry(Node? Node, DirEntryKind Kind)
    {
        public static DirEntry Self => new(null, DirEntryKind.Self);
        public static DirEntry Parent => new(null, DirEntryKind.Parent);
        public static DirEntry Child(Node n) => new(n, DirEntryKind.Child);
    }
    private enum DirEntryKind { Self, Parent, Child }

    private static int DirRecordBytes(DirEntry entry, bool isoMode)
    {
        int idLen = entry.Kind switch
        {
            DirEntryKind.Self or DirEntryKind.Parent => 1,
            _ => isoMode
                ? entry.Node!.IsDir ? entry.Node.IsoName.Length : entry.Node.IsoName.Length
                : entry.Node!.JolietName.Length * 2,
        };
        int len = 33 + idLen;
        if (len % 2 != 0) len++;
        return len;
    }

    private byte[] BuildDirRecords(Node d, bool isoMode)
    {
        using var ms = new MemoryStream();
        foreach (var entry in DirEntriesInOrder(d))
        {
            Node target = entry.Kind switch
            {
                DirEntryKind.Self => d,
                DirEntryKind.Parent => d.Parent ?? d,
                _ => entry.Node!,
            };
            WriteDirRecord(ms, target, entry.Kind, isoMode);
        }

        int pad = (int)(ms.Length % SectorSize);
        if (pad != 0) ms.Write(new byte[SectorSize - pad]);
        return ms.ToArray();
    }

    private void WriteDirRecord(Stream s, Node target, DirEntryKind kind, bool isoMode)
    {
        byte[] id;
        if (kind is DirEntryKind.Self or DirEntryKind.Parent)
        {
            id = new byte[1];
            id[0] = (byte)(kind == DirEntryKind.Self ? 0x00 : 0x01);
        }
        else
        {
            id = isoMode
                ? Encoding.ASCII.GetBytes(target.IsoName)
                : Encoding.BigEndianUnicode.GetBytes(target.JolietName);
        }

        int len = 33 + id.Length;
        if (len % 2 != 0) len++;

        // 目录记录不得跨扇区边界：若会跨，先补零到下一扇区
        if (s.Position / SectorSize != (s.Position + len - 1) / SectorSize)
        {
            int pad = (int)(SectorSize - (s.Position % SectorSize));
            s.Write(new byte[pad]);
        }

        long extentLba = target.IsDir
            ? (isoMode ? target.IsoLba : target.JolietLba)
            : target.DataLba;
        long dataLen = target.IsDir
            ? (isoMode ? Math.Max(target.IsoDirBytes, SectorSize) : Math.Max(target.JolietDirBytes, SectorSize))
            : target.Length;

        var buf = new byte[len];
        buf[0] = (byte)len;
        buf[1] = 0;                       // 扩展属性记录长度
        WriteBoth32(buf, 2, (uint)extentLba);
        WriteBoth32(buf, 10, (uint)dataLen);
        WriteDateTime(buf, 18, DateTime.Now);
        buf[25] = (byte)(target.IsDir ? 0x02 : 0x00);  // 文件标志：bit1=目录
        buf[26] = 0;                      // 文件单元大小
        buf[27] = 0;                      // 交错间隔
        WriteBoth16(buf, 28, 1);          // 卷序列号
        buf[32] = (byte)id.Length;
        Array.Copy(id, 0, buf, 33, id.Length);
        s.Write(buf);
    }

    // ───────────────────────── 路径表 ─────────────────────────

    private byte[] BuildPathTable(bool isoMode, bool bigEndian)
    {
        using var ms = new MemoryStream();
        foreach (var d in EnumDirsBfs())
        {
            // ECMA-119 §6.8.1.3：根目录的路径表条目 LEN-DI 必须为 1，标识符是单个 0x00 字节。
            // 写成 LEN-DI=0 会让 Windows CDFS 的路径查找失效：目录仍可顺序枚举，
            // 但按名打开文件会报 "disk structure is corrupted"（已用官方 Win10 ISO 对照确认）。
            byte[] id = d == _root
                ? new byte[] { 0x00 }
                : (isoMode
                    ? Encoding.ASCII.GetBytes(d.IsoName)
                    : Encoding.BigEndianUnicode.GetBytes(d.JolietName));

            ms.WriteByte((byte)id.Length);
            ms.WriteByte(0);   // 扩展属性记录长度
            uint lba = (uint)(isoMode ? d.IsoLba : d.JolietLba);
            int parent = (ushort)(d == _root ? 1 : d.Parent!.PathNumber);
            if (bigEndian)
            {
                ms.WriteByte((byte)(lba >> 24)); ms.WriteByte((byte)(lba >> 16));
                ms.WriteByte((byte)(lba >> 8)); ms.WriteByte((byte)lba);
                ms.WriteByte((byte)(parent >> 8)); ms.WriteByte((byte)parent);
            }
            else
            {
                ms.WriteByte((byte)lba); ms.WriteByte((byte)(lba >> 8));
                ms.WriteByte((byte)(lba >> 16)); ms.WriteByte((byte)(lba >> 24));
                ms.WriteByte((byte)parent); ms.WriteByte((byte)(parent >> 8));
            }
            ms.Write(id);
            if (id.Length % 2 != 0) ms.WriteByte(0);
        }
        return ms.ToArray();
    }

    // ───────────────────────── 卷描述符 ─────────────────────────

    private byte[] BuildVolumeDescriptor(byte type, long totalSectors, int pathTableSize,
        long pathLLba, long pathMLba, long rootLba, long rootSize, bool joliet)
    {
        var b = new byte[SectorSize];
        b[0] = type;
        Encoding.ASCII.GetBytes("CD001").CopyTo(b, 1);
        b[6] = 1;   // 版本

        WritePadded(b, 8, SystemId, 32, joliet);
        WritePadded(b, 40, VolumeId, 32, joliet);
        // 72..79 未使用
        WriteBoth32(b, 80, (uint)totalSectors);

        if (joliet)
        {
            // 88..119：转义序列。"%/E" = UCS-2 Level 3（Joliet）
            b[88] = 0x25; b[89] = 0x2F; b[90] = 0x45;
        }

        WriteBoth16(b, 120, 1);                 // 卷集大小
        WriteBoth16(b, 124, 1);                 // 卷序列号
        WriteBoth16(b, 128, SectorSize);        // 逻辑块大小
        WriteBoth32(b, 132, (uint)pathTableSize);
        Write32LE(b, 140, (uint)pathLLba);
        Write32LE(b, 144, 0);
        Write32BE(b, 148, (uint)pathMLba);
        Write32BE(b, 152, 0);

        // 根目录记录（34 字节）
        b[156] = 34;
        b[157] = 0;
        WriteBoth32(b, 158, (uint)rootLba);
        WriteBoth32(b, 166, (uint)Math.Max(rootSize, SectorSize));
        WriteDateTime(b, 174, DateTime.Now);
        b[181] = 0x02;   // 目录
        b[182] = 0; b[183] = 0;
        WriteBoth16(b, 184, 1);
        b[188] = 1;      // 标识符长度（0x00 = '.'）
        b[189] = 0x00;

        // 卷集标识符：官方用卷标填充。为空时回退到 VolumeId，避免空字段。
        WritePadded(b, 190, string.IsNullOrEmpty(VolumeSetId) ? VolumeId : VolumeSetId, 128, joliet);
        WritePadded(b, 318, PublisherId, 128, joliet);
        WritePadded(b, 446, PublisherId, 128, joliet);   // 数据准备者
        WritePadded(b, 574, ApplicationId, 128, joliet);
        // 683..812：版权/摘要/书目文件名（各 37 字节，共 111 字节）留空

        // 四个 17 字节长日期字段：创建 / 修改 / 失效 / 生效。
        // ECMA-119 §8.4.26.1 规定它们位于 813/830/847/864（每段 17 字节）。
        // 早期实现误写为 814/831/848/865，整体右移一字节，且把「文件结构版本」
        // 写到 882 而非 881 —— 后者会让严格的 ISO9660 解析器（如 Windows 的
        // etfsboot.com）判定卷非法，从而读不到 BOOTMGR、光盘无法引导。
        WriteLongDate(b, 813, DateTime.Now);            // 创建时间
        WriteLongDate(b, 830, DateTime.Now);            // 修改时间
        WriteLongDate(b, 847, DateTime.MinValue);       // 失效时间（未指定）
        WriteLongDate(b, 864, DateTime.MinValue);       // 生效时间（未指定）

        b[881] = 1;   // 文件结构版本（必须是 1，且位于 881 而不是 882）
        return b;
    }

    private byte[] BuildBootRecordDescriptor(long bootCatalogLba)
    {
        var b = new byte[SectorSize];
        b[0] = 0;   // 类型 0 = 引导记录卷描述符
        Encoding.ASCII.GetBytes("CD001").CopyTo(b, 1);
        b[6] = 1;

        // 7..38：引导系统标识符。官方 Windows ISO 用 **NUL** 填充（不是空格），
        // 实测其字节为 "EL TORITO SPECIFICATION" + 全 0。这里对齐官方写法。
        var sysid = Encoding.ASCII.GetBytes("EL TORITO SPECIFICATION");
        Array.Copy(sysid, 0, b, 7, Math.Min(sysid.Length, 32));

        // 39..70 未使用（全 0）
        Write32LE(b, 71, (uint)bootCatalogLba);

        // 512..667：卷引导桩（VolBootStrap）。
        // 官方 Windows ISO（CDIMAGE 生成）在此处写入一段 16 位 x86 代码；
        // 实测缺少它时，VMware BIOS 在枚举可引导设备阶段**一条 SCSI 命令都不发**，
        // 直接报 "Operating System not found"；补上后 BIOS 会正常读取引导目录并引导。
        Array.Copy(BootStrapCode, 0, b, 512, BootStrapCode.Length);

        return b;
    }

    /// <summary>
    /// BRVD 中偏移 512 起的卷引导桩（156 字节）。
    /// 内容取自微软官方 Windows 10/11 ISO，含 "CD-ROM not bootable on this system" 提示例程。
    /// 这是 BIOS 判定"该光盘可作为引导设备"的必要条件之一。
    /// </summary>
    private static readonly byte[] BootStrapCode =
    [
        0xFA,0x33,0xC0,0x8E,0xD0,0xBC,0x00,0x7C,0x8B,0xF4,0x8E,0xC0,
        0x8E,0xD8,0xFB,0xEB,0x51,0x43,0x44,0x2D,0x52,0x4F,0x4D,0x20,
        0x6E,0x6F,0x74,0x20,0x62,0x6F,0x6F,0x74,0x61,0x62,0x6C,0x65,
        0x20,0x6F,0x6E,0x20,0x74,0x68,0x69,0x73,0x20,0x73,0x79,0x73,
        0x74,0x65,0x6D,0x2E,0x52,0x65,0x6D,0x6F,0x76,0x65,0x20,0x43,
        0x44,0x2D,0x52,0x4F,0x4D,0x20,0x61,0x6E,0x64,0x20,0x70,0x72,
        0x65,0x73,0x73,0x20,0x45,0x4E,0x54,0x45,0x52,0x20,0x6B,0x65,
        0x79,0x20,0x74,0x6F,0x20,0x63,0x6F,0x6E,0x74,0x69,0x6E,0x75,
        0x65,0x2E,0xBD,0x11,0x7C,0xB4,0x13,0xB0,0x00,0xB9,0x23,0x00,
        0xB6,0x00,0xB2,0x00,0xB7,0x00,0xB3,0x07,0xCD,0x10,0xBD,0x34,
        0x7C,0xB4,0x13,0xB0,0x00,0xB9,0x2E,0x00,0xB6,0x01,0xB2,0x00,
        0xB7,0x00,0xB3,0x07,0xCD,0x10,0xB4,0x00,0xCD,0x16,0x3C,0x00,
        0x74,0xF8,0x80,0xFC,0x1C,0x75,0xF3,0xEA,0xF0,0xFF,0x00,0xF0,
    ];

    private byte[] BuildTerminator()
    {
        var b = new byte[SectorSize];
        b[0] = 255;
        Encoding.ASCII.GetBytes("CD001").CopyTo(b, 1);
        b[6] = 1;
        return b;
    }

    /// <summary>
    /// UDF 卷识别序列中的一条记录（BEA01 / NSR02 / TEA01）。
    ///
    /// 结构固定 2048 字节：byte0=0（结构类型）、byte1..5=标识符、byte6=版本 1，其余全 0。
    /// 官方 Windows ISO 在 ISO9660 的终止符之后紧跟这三条记录（扇区 19/20/21）。
    ///
    /// 为什么必须有：部分固件（实测 VMware BIOS）在探测光盘时扫描卷识别序列；
    /// 若终止符之后没有 UDF 标识，会判定该介质"没有可用文件系统"，
    /// 直接放弃引导并报 "Operating System not found"，**连引导目录都不读**。
    /// </summary>
    private static byte[] BuildUdfRecognition(byte structureType, string identifier)
    {
        var b = new byte[SectorSize];
        b[0] = structureType;                       // 0 = 卷结构描述符
        var id = Encoding.ASCII.GetBytes(identifier);
        Array.Copy(id, 0, b, 1, Math.Min(id.Length, 5));
        b[6] = 1;                                   // 结构版本
        return b;
    }

    // ───────────────────────── El Torito 引导目录 ─────────────────────────

    /// <summary>
    /// 基于原样提取的引导目录构建新目录:复用全部字段,仅把各引导条目的 loadRBA
    /// 改写到新 ISO 中的实际位置。
    ///
    /// 为什么不重建:引导目录里除了 loadRBA 外的字段(段头类型 0x90/0x91、平台 ID、
    /// 保留字节、段 ID 字符串)是 PE 出品方定制的结果。凭猜测重建极易漏掉细节,
    /// 而固件对不合规的引导目录反应是"完全不读盘",极难排查。
    /// </summary>
    private byte[] BuildBootCatalogFromRaw(long biosLba, long efiLba)
    {
        var cat = (byte[])RawBootCatalog!.Clone();

        // 定位条目偏移:32=初始条目;之后每 32 字节一个块,0x90/0x91 为段头(跳过)
        var entries = new List<int>();
        entries.Add(32);
        int off = 64;
        while (off + 32 <= cat.Length)
        {
            bool allZero = true;
            for (int i = 0; i < 32; i++) if (cat[off + i] != 0) { allZero = false; break; }
            if (allZero) break;

            byte b0 = cat[off];
            if (b0 == 0x90 || b0 == 0x91) { off += 32; continue; }   // 段头
            if (b0 == 0x88 || b0 == 0x00) { entries.Add(off); }
            off += 32;
        }

        // 改写 loadRBA(条目内偏移 8,32 位小端)
        if (RawBiosBootImage is not null && RawBiosEntryIndex >= 0 && RawBiosEntryIndex < entries.Count)
            Write32LE(cat, entries[RawBiosEntryIndex] + 8, (uint)biosLba);

        if (RawEfiBootImage is not null && RawEfiEntryIndex >= 0 && RawEfiEntryIndex < entries.Count)
            Write32LE(cat, entries[RawEfiEntryIndex] + 8, (uint)efiLba);

        // 复用原始目录时字段可能被改动,重算校验和(16 位小端字累加 ≡ 0x0000)
        RecomputeCatalogChecksum(cat);
        return cat;
    }

    /// <summary>重算 Validation Entry 校验和。规范要求整个 32 字节按 16 位小端字累加 ≡ 0x0000。</summary>
    private static void RecomputeCatalogChecksum(byte[] cat)
    {
        cat[28] = 0; cat[29] = 0;
        int sum = 0;
        for (int i = 0; i < 32; i += 2)
            sum = (sum + (cat[i] | (cat[i + 1] << 8))) & 0xFFFF;
        ushort chk = (ushort)((0 - sum) & 0xFFFF);
        cat[28] = (byte)(chk & 0xFF);
        cat[29] = (byte)((chk >> 8) & 0xFF);
    }

    private byte[] BuildBootCatalog(long biosLba, long efiLba, bool hasBios, bool hasEfi)
    {
        var b = new byte[SectorSize];
        int p = 0;

        // 验证条目（32 字节）。字段偏移按 El Torito 1.0 §4.3：
        //   0=0x01 头ID, 1=平台, 2..3 保留, 4..27 厂商标识, 28..29 校验和, 30..31=0x55AA
        b[p + 0] = 0x01;
        b[p + 1] = 0x00;                 // 平台：x86
        Encoding.ASCII.GetBytes("Microsoft Corporation").CopyTo(b, p + 4);
        // 校验和：El Torito 要求整个 32 字节验证条目按 **16 位小端字** 累加 ≡ 0x0000。
        //
        // 这里曾长期按"大端字"计算，得出 0x9CF8，虽然自身自洽，但 VMware BIOS
        // 会因此判定光盘不可引导（枚举阶段一条 SCSI 命令都不发，直接报
        // "Operating System not found"）。按小端计算即可得到与官方一致的通过结果；
        // 官方 checksum 字节 4C 49 按小端解读为 0x494C，全 32 字节小端累加恰为 0x0000。
        b[p + 30] = 0x55;
        b[p + 31] = 0xAA;

        int sum = 0;
        for (int i = 0; i < 32; i += 2)
            sum = (sum + (b[p + i] | (b[p + i + 1] << 8))) & 0xFFFF;   // 小端
        ushort chk = (ushort)((0 - sum) & 0xFFFF);
        b[p + 28] = (byte)(chk & 0xFF);          // 小端存放
        b[p + 29] = (byte)((chk >> 8) & 0xFF);
        p += 32;

        if (hasBios)
        {
            // 初始/默认条目。参数对齐官方 Windows ISO 实测值：
            //   media=0x00(no-emulation) loadSeg=0x0000 sysType=0 sectCount=8
            b[p + 0] = 0x88;
            b[p + 1] = 0x00;             // 无仿真
            Write16LE(b, p + 2, 0x0000); // 载入段：官方为 0x0000（不是 0x07C0）
            b[p + 4] = 0x00;             // 系统类型
            b[p + 5] = 0x00;
            Write16LE(b, p + 6, (ushort)BiosBootLoadSize);
            Write32LE(b, p + 8, (uint)biosLba);
            p += 32;
        }

        if (hasEfi)
        {
            // 段头（0x91 = 最后一段），平台 0xEF = EFI
            b[p + 0] = 0x91;
            b[p + 1] = 0xEF;
            Write16LE(b, p + 2, 1);      // 本段条目数
            // 4..31 段标识，官方为全 0
            p += 32;

            // EFI 引导条目：官方实测 sectCount=1，其余同 BIOS 条目
            b[p + 0] = 0x88;
            b[p + 1] = 0x00;             // 无仿真
            Write16LE(b, p + 2, 0x0000);
            b[p + 4] = 0x00;
            b[p + 5] = 0x00;
            Write16LE(b, p + 6, (ushort)EfiBootLoadSize);
            Write32LE(b, p + 8, (uint)efiLba);
            p += 32;
        }

        return b;
    }

    // ───────────────────────── 底层编码助手 ─────────────────────────

    private static long Sectors(long bytes) => bytes <= 0 ? 1 : (bytes + SectorSize - 1) / SectorSize;

    private static void WriteZeros(Stream s, long count)
    {
        var buf = new byte[Math.Min(count, 1 << 16)];
        long left = count;
        while (left > 0)
        {
            int n = (int)Math.Min(buf.Length, left);
            s.Write(buf, 0, n);
            left -= n;
        }
    }

    private static void WriteAtSector(Stream s, long lba, byte[] data)
    {
        s.Seek(lba * SectorSize, SeekOrigin.Begin);
        s.Write(data);
    }

    private static void Write32LE(byte[] b, int off, uint v)
    {
        b[off] = (byte)v; b[off + 1] = (byte)(v >> 8);
        b[off + 2] = (byte)(v >> 16); b[off + 3] = (byte)(v >> 24);
    }
    private static void Write32BE(byte[] b, int off, uint v)
    {
        b[off] = (byte)(v >> 24); b[off + 1] = (byte)(v >> 16);
        b[off + 2] = (byte)(v >> 8); b[off + 3] = (byte)v;
    }
    private static void WriteBoth32(byte[] b, int off, uint v) { Write32LE(b, off, v); Write32BE(b, off + 4, v); }
    private static void Write16LE(byte[] b, int off, ushort v) { b[off] = (byte)v; b[off + 1] = (byte)(v >> 8); }
    private static void Write16BE(byte[] b, int off, ushort v) { b[off] = (byte)(v >> 8); b[off + 1] = (byte)v; }
    private static void WriteBoth16(byte[] b, int off, ushort v) { Write16LE(b, off, v); Write16BE(b, off + 2, v); }

    /// <summary>ECMA-119 7 字节目录记录日期。</summary>
    private static void WriteDateTime(byte[] b, int off, DateTime t)
    {
        if (t.Year < 1900) { for (int i = 0; i < 7; i++) b[off + i] = 0; return; }
        b[off + 0] = (byte)(t.Year - 1900);
        b[off + 1] = (byte)t.Month;
        b[off + 2] = (byte)t.Day;
        b[off + 3] = (byte)t.Hour;
        b[off + 4] = (byte)t.Minute;
        b[off + 5] = (byte)t.Second;
        b[off + 6] = 0;   // GMT 偏移
    }

    /// <summary>ECMA-119 17 字节长日期：16 个数字字符 + GMT 偏移字节。</summary>
    private static void WriteLongDate(byte[] b, int off, DateTime t)
    {
        string s;
        if (t.Year < 1900) s = new string('0', 16);
        else s = $"{t.Year:D4}{t.Month:D2}{t.Day:D2}{t.Hour:D2}{t.Minute:D2}{t.Second:D2}{t.Millisecond / 10:D2}";
        Encoding.ASCII.GetBytes(s).CopyTo(b, off);
        b[off + 16] = 0;
    }

    /// <summary>
    /// 写入定长字符字段。
    /// Joliet 字段是 UCS-2 大端编码，填充必须以**两字节**为单位写 0x0020（空格）；
    /// 若按单字节写 0x20，会形成 0x2020 序列，被解读为 U+2020「†」——
    /// 实测卷标会显示成 "WIN_DISC1†††††††"。
    /// </summary>
    private static void WritePadded(byte[] b, int off, string value, int width, bool joliet)
    {
        if (joliet)
        {
            // 按字符截断，避免在字符中间劈开
            int maxChars = width / 2;
            if (value.Length > maxChars) value = value[..maxChars];
            var bytes = Encoding.BigEndianUnicode.GetBytes(value);
            Array.Copy(bytes, 0, b, off, bytes.Length);
            // 剩余空间按 UCS-2 空格（0x0020）两字节一组填充
            for (int i = bytes.Length; i + 1 < width; i += 2)
            {
                b[off + i] = 0x00;
                b[off + i + 1] = 0x20;
            }
        }
        else
        {
            var bytes = Encoding.ASCII.GetBytes(value);
            int n = Math.Min(bytes.Length, width);
            Array.Copy(bytes, 0, b, off, n);
            for (int i = n; i < width; i++) b[off + i] = 0x20;
        }
    }
}
