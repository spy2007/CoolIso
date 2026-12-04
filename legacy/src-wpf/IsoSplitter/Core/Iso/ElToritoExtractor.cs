using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace IsoSplitter.Core.Iso;

/// <summary>
/// 从 PE 源 ISO 中**原样提取** El Torito 引导结构(引导目录 + 引导映像)。
///
/// 为什么必须原样提取(PDR v3.0 §7.4 / R24,已实证):
///   v1.0 曾证明官方 Windows ISO 的隐藏引导映像与卷内 `boot\etfsboot.com`、
///   `efisys_noprompt.bin` **逐字节相同**,因此可以"引用可见文件"。
///   但 FirPE 的 ISO 根目录**根本不存在**这两个文件,而其 El Torito BIOS 引导映像
///   哈希仍与官方 Windows ISO 的引导映像完全一致 —— 说明引导映像只存在于
///   引导目录区所指的 LBA 上,没有任何同名可见文件可以引用。
///
///   所以 disc1 组装只能:读引导目录 → 按 LBA 读原始字节 → 逐字节写入新 ISO,
///   并**原样复用**原引导目录(必要时仅修正校验和)。
///
/// 实测的 FirPE 引导参数(V1.9.3 / V2.1.1 完全一致):
///   引导目录 LBA 19;BIOS 项 LBA 37 / 8 扇区 / platform 0x00;
///   EFI 项 LBA 39 / 1 扇区 / platform 0xEF。
/// </summary>
public static class ElToritoExtractor
{
    public const int SectorSize = 2048;
    /// <summary>El Torito 虚拟扇区(引导映像按 512 字节计扇区数)。</summary>
    public const int VirtualSector = 512;

    /// <summary>一个引导条目(初始项或段项)。</summary>
    public sealed class BootEntry
    {
        /// <summary>引导指示符:0x88 = 可引导。</summary>
        public byte Indicator;
        /// <summary>介质类型:0=no emulation,1=1.2MB 软驱,2=1.44MB 软驱,3=2.88MB 软驱,4=硬盘。</summary>
        public byte MediaType;
        public ushort LoadSegment;
        public byte SystemType;
        /// <summary>按 512 字节虚拟扇区计的要加载扇区数。</summary>
        public ushort SectorCount;
        /// <summary>引导映像在 ISO 中的逻辑块地址(2048 字节扇区)。</summary>
        public uint LoadRba;
        /// <summary>该条目所属平台:0x00=x86 BIOS,0xEF=EFI。</summary>
        public byte PlatformId;
        /// <summary>是否属于段(非默认段)。</summary>
        public bool InSection;

        /// <summary>映像字节数(按虚拟扇区换算)。</summary>
        public int ImageBytes => SectorCount * VirtualSector;

        public bool IsBootable => Indicator == 0x88;
        public string PlatformName => PlatformId switch
        {
            0x00 => "x86 (BIOS)",
            0xEF => "EFI (UEFI)",
            0x01 => "PowerPC",
            0x02 => "Mac",
            _ => $"0x{PlatformId:X2}"
        };
    }

    /// <summary>提取结果。</summary>
    public sealed class Result
    {
        /// <summary>引导目录所在的 LBA(2048 字节扇区)。</summary>
        public uint CatalogLba;
        /// <summary>引导目录原始 2048 字节。写入器可直接复用,无需重建。</summary>
        public byte[] Catalog = Array.Empty<byte>();
        /// <summary>全部引导条目(按出现顺序)。</summary>
        public List<BootEntry> Entries = new();
        /// <summary>每个条目的映像原始字节(键为 LoadRba + SectorCount 的组合序号)。</summary>
        public List<byte[]> Images = new();

        /// <summary>Validation Entry 的 16 位小端字累加(规范要求 ≡ 0x0000)。</summary>
        public int ValidationChecksum;
        public bool ValidationChecksumOk => ValidationChecksum == 0;
        public byte ValidationPlatformId;
        public byte[] ValidationKey = Array.Empty<byte>();

        public BootEntry? Bios => Entries.Find(e => e.PlatformId == 0x00 && e.IsBootable);
        public BootEntry? Efi => Entries.Find(e => e.PlatformId != 0x00 && e.IsBootable);
    }

    /// <summary>
    /// 解析并提取引导结构。<paramref name="isoPath"/> 为 PE 源 ISO。
    /// 若该 ISO 无 El Torito 引导记录,返回 null。
    /// </summary>
    public static Result? Extract(string isoPath)
    {
        using var fs = new FileStream(isoPath, FileMode.Open, FileAccess.Read, FileShare.Read,
                                      1 << 20, FileOptions.SequentialScan);
        return Extract(fs);
    }

    public static Result? Extract(Stream stream)
    {
        if (stream.Length < 17 * SectorSize)
            throw new InvalidDataException($"文件过小,不可能是 ISO:{stream.Length} 字节");

        // ── 1) 在卷描述符集合中找 Boot Record(type=0)──
        byte[] sec = new byte[SectorSize];
        uint bootRecLba = 0;
        bool foundBootRec = false;

        for (uint lba = 16; lba < 16 + 32; lba++)
        {
            ReadSector(stream, lba, sec);
            byte type = sec[0];
            if (Encoding.ASCII.GetString(sec, 1, 5) != "CD001")
                throw new InvalidDataException($"LBA {lba} 不是有效的卷描述符(缺少 CD001),该文件可能不是 ISO9660 镜像");

            if (type == 255) break;            // 终止符
            if (type == 0) { bootRecLba = lba; foundBootRec = true; break; }
        }

        if (!foundBootRec) return null;        // 无 El Torito,不可引导

        ReadSector(stream, bootRecLba, sec);
        string sysId = Encoding.ASCII.GetString(sec, 7, 23).TrimEnd('\0', ' ');
        if (!sysId.Contains("EL TORITO", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Boot Record 标识不是 EL TORITO(实际 '{sysId}')");

        uint catalogLba = ReadUInt32Le(sec, 0x47);

        var result = new Result { CatalogLba = catalogLba };
        result.Catalog = new byte[SectorSize];
        ReadSector(stream, catalogLba, result.Catalog);

        var cat = result.Catalog;

        // ── 2) Validation Entry 校验 ──
        int sum = 0;
        for (int i = 0; i < 32; i += 2)
            sum += cat[i] | (cat[i + 1] << 8);
        result.ValidationChecksum = sum & 0xFFFF;
        result.ValidationPlatformId = cat[1];
        result.ValidationKey = new[] { cat[30], cat[31] };

        // ── 3) 遍历条目 ──
        // 第 32..63 字节 = 初始/默认条目,平台取自 Validation Entry
        var initial = ParseEntry(cat, 32, cat[1], inSection: false);
        result.Entries.Add(initial);

        int off = 64;
        byte currentPlatform = cat[1];
        int sectionRemaining = 0;

        while (off + 32 <= cat.Length)
        {
            // 全零 = 目录结束
            bool allZero = true;
            for (int i = 0; i < 32; i++) if (cat[off + i] != 0) { allZero = false; break; }
            if (allZero) break;

            byte b0 = cat[off];
            if (b0 == 0x90 || b0 == 0x91)          // 段头
            {
                currentPlatform = cat[off + 1];
                sectionRemaining = cat[off + 2] | (cat[off + 3] << 8);
                off += 32;
                continue;
            }

            // 引导条目(0x88 可引导 / 0x00 不可引导)
            if (b0 == 0x88 || b0 == 0x00)
            {
                var e = ParseEntry(cat, off, currentPlatform, inSection: true);
                result.Entries.Add(e);
                if (sectionRemaining > 0) sectionRemaining--;
                off += 32;
                continue;
            }

            off += 32;   // 未知块,跳过
        }

        // ── 4) 按 LBA 原样读取每个引导映像 ──
        foreach (var e in result.Entries)
        {
            int bytes = e.ImageBytes;
            if (e.LoadRba == 0 || bytes <= 0) { result.Images.Add(Array.Empty<byte>()); continue; }
            result.Images.Add(ReadRange(stream, (long)e.LoadRba * SectorSize, bytes));
        }

        return result;
    }

    private static BootEntry ParseEntry(byte[] b, int off, byte platformId, bool inSection) => new()
    {
        Indicator = b[off + 0],
        MediaType = b[off + 1],
        LoadSegment = (ushort)(b[off + 2] | (b[off + 3] << 8)),
        SystemType = b[off + 4],
        SectorCount = (ushort)(b[off + 6] | (b[off + 7] << 8)),
        LoadRba = ReadUInt32Le(b, off + 8),
        PlatformId = platformId,
        InSection = inSection
    };

    private static void ReadSector(Stream s, long lba, byte[] buffer)
    {
        long pos = lba * SectorSize;
        if (pos + SectorSize > s.Length)
            throw new InvalidDataException($"读取越界:LBA {lba} 超出文件长度 {s.Length}");
        s.Seek(pos, SeekOrigin.Begin);
        ReadExact(s, buffer, 0, SectorSize);
    }

    private static byte[] ReadRange(Stream s, long offset, int count)
    {
        if (offset + count > s.Length)
            throw new InvalidDataException($"读取引导映像越界:偏移 {offset} + {count} 超出文件长度 {s.Length}");
        var buf = new byte[count];
        s.Seek(offset, SeekOrigin.Begin);
        ReadExact(s, buf, 0, count);
        return buf;
    }

    private static void ReadExact(Stream s, byte[] buf, int off, int count)
    {
        int read = 0;
        while (read < count)
        {
            int n = s.Read(buf, off + read, count - read);
            if (n <= 0) throw new EndOfStreamException("文件读取提前结束");
            read += n;
        }
    }

    private static ushort ReadUInt16Le(byte[] b, int off) => (ushort)(b[off] | (b[off + 1] << 8));

    private static uint ReadUInt32Le(byte[] b, int off) =>
        (uint)(b[off] | (b[off + 1] << 8) | (b[off + 2] << 16) | (b[off + 3] << 24));

    /// <summary>
    /// 按 El Torito 规范重算 Validation Entry 的校验和(16 位小端字累加 ≡ 0x0000)。
    /// 复用原引导目录时若改动了 platform 等字段,需调用本方法修正。
    /// </summary>
    public static void RecomputeValidationChecksum(byte[] catalog)
    {
        if (catalog.Length < 32) throw new ArgumentException("引导目录至少 32 字节");

        catalog[28] = 0;
        catalog[29] = 0;

        int sum = 0;
        for (int i = 0; i < 32; i += 2)
            sum = (sum + (catalog[i] | (catalog[i + 1] << 8))) & 0xFFFF;

        ushort chk = (ushort)((0 - sum) & 0xFFFF);
        catalog[28] = (byte)(chk & 0xFF);
        catalog[29] = (byte)(chk >> 8);
    }
}