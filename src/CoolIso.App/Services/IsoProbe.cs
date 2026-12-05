using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace CoolIso.App.Services;

/// <summary>选中的 ISO 的轻量探测结果。</summary>
public sealed class IsoInfo
{
    /// <summary>确认是 Windows 安装镜像（找到 sources\install.wim|esd）。</summary>
    public bool IsValid { get; init; }

    /// <summary>
    /// 预检无法判定。此时**不应阻止**用户继续——真正的校验在挂载后由脚本完成。
    /// 设计原则：预检是加速反馈，不是准入门槛。
    /// </summary>
    public bool IsUncertain { get; init; }

    public string? Error { get; init; }
    public long SizeBytes { get; init; }
    public string? VolumeLabel { get; init; }
    public bool HasWim { get; init; }
    public bool HasEsd { get; init; }

    /// <summary>实际命中 sources 的文件系统：UDF / ISO9660。</summary>
    public string FileSystem { get; init; } = string.Empty;

    public string SizeText => SizeBytes > 0
        ? (SizeBytes >= 1024L * 1024 * 1024
            ? $"{SizeBytes / 1024.0 / 1024.0 / 1024.0:F1} GB"
            : $"{SizeBytes / 1024.0 / 1024.0:F0} MB")
        : "—";

    public string ImageKind => HasWim ? "install.wim" : HasEsd ? "install.esd" : "未识别";
}

/// <summary>
/// 不做挂载的 ISO 快速探测。
///
/// **关键背景**：官方 Windows ISO 是 ISO9660 + UDF 双文件系统，但
/// ISO9660 主卷根目录里只有一个 README.TXT —— bootmgr / efi / sources
/// 全在 UDF 树里（见 docs/PDR.md）。所以只扫 ISO9660 会把所有官方镜像
/// 判成「不是 Windows 安装镜像」。
///
/// 因此这里先读 UDF，找不到再用 ISO9660 兜底；两者都读不了时返回
/// <see cref="IsoInfo.IsUncertain"/>，放行交给挂载后的实际校验。
/// </summary>
public static class IsoProbe
{
    private const int SectorSize = 2048;

    /// <summary>一次文件系统扫描的结果。</summary>
    private readonly record struct FsScan(
        bool Readable,
        bool HasSources,
        bool HasWim,
        bool HasEsd,
        bool HasSwm);

    public static IsoInfo Inspect(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return new IsoInfo { IsUncertain = true, Error = "未选择文件" };

        if (!File.Exists(path))
            return new IsoInfo { IsUncertain = true, Error = "文件不存在" };

        if (!path.EndsWith(".iso", StringComparison.OrdinalIgnoreCase))
            return new IsoInfo { IsUncertain = true, Error = "不是 .iso 文件" };

        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            long size = fs.Length;

            if (size < 17L * SectorSize)
                return new IsoInfo { IsUncertain = true, Error = "文件过小，不是有效的 ISO", SizeBytes = size };

            // 1) 主卷描述符：确认这是 ISO 镜像，并取卷标
            var pvd = ReadSector(fs, 16);
            if (pvd is null || pvd[0] != 1 || Encoding.ASCII.GetString(pvd, 1, 5) != "CD001")
                return new IsoInfo { IsUncertain = true, Error = "缺少 ISO9660 主卷描述符", SizeBytes = size };

            string label = Encoding.ASCII.GetString(pvd, 40, 32).TrimEnd(' ', '\0');

            // 2) 先 UDF：官方 Windows ISO 的内容全在 UDF 树里
            var udf = TryUdf(fs);
            if (udf.Readable) return Judge(udf, "UDF", size, label);

            // 3) 再 ISO9660：非混合镜像走这里
            var iso = TryIso9660(fs, pvd);
            if (iso.Readable) return Judge(iso, "ISO9660", size, label);

            // 4) 两种都读不出 → 不确定，放行交给挂载后的实际校验
            return new IsoInfo
            {
                IsUncertain = true,
                SizeBytes = size,
                VolumeLabel = label,
                Error = "预检未能读取文件系统，将在挂载后校验"
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return new IsoInfo { IsUncertain = true, Error = ex.Message };
        }
    }

    /// <summary>根据扫描结果给出结论：找到了 / 明确不是 / 说不清。</summary>
    private static IsoInfo Judge(FsScan scan, string fsName, long size, string label)
    {
        if (scan.HasWim || scan.HasEsd)
        {
            return new IsoInfo
            {
                IsValid = true,
                SizeBytes = size,
                VolumeLabel = label,
                HasWim = scan.HasWim,
                HasEsd = scan.HasEsd,
                FileSystem = fsName
            };
        }

        // 读懂了，但里面没有 install.wim/esd —— 这是明确的否定
        if (scan.HasSwm)
        {
            return new IsoInfo
            {
                IsUncertain = false,
                SizeBytes = size,
                VolumeLabel = label,
                FileSystem = fsName,
                Error = "这是已拆分的产物（sources 里是 install*.swm），请选择原始 Windows 镜像"
            };
        }

        if (scan.HasSources)
        {
            return new IsoInfo
            {
                IsUncertain = false,
                SizeBytes = size,
                VolumeLabel = label,
                FileSystem = fsName,
                Error = "sources 目录里没有 install.wim 或 install.esd"
            };
        }

        return new IsoInfo
        {
            IsUncertain = false,
            SizeBytes = size,
            VolumeLabel = label,
            FileSystem = fsName,
            Error = "不是 Windows 安装镜像（缺少 sources 目录）"
        };
    }

    // ═══════════════════════════════════════════════════════════
    //  ISO9660
    // ═══════════════════════════════════════════════════════════

    private static FsScan TryIso9660(FileStream fs, byte[] pvd)
    {
        try
        {
            long rootLba = BitConverter.ToUInt32(pvd, 156 + 2);
            int rootLen = BitConverter.ToInt32(pvd, 156 + 10);
            if (rootLba <= 0 || rootLen <= 0 || rootLen > 64 * SectorSize)
                return new FsScan(false, false, false, false, false);

            var root = ReadSectors(fs, rootLba, (rootLen + SectorSize - 1) / SectorSize);
            if (root is null) return new FsScan(false, false, false, false, false);

            foreach (var (name, isDir, lba, len) in ParseIso9660Dir(root, rootLen))
            {
                if (!isDir || !name.Equals("SOURCES", StringComparison.OrdinalIgnoreCase)) continue;

                if (len <= 0 || len > 256 * SectorSize)
                    return new FsScan(true, true, false, false, false);

                var sub = ReadSectors(fs, lba, (len + SectorSize - 1) / SectorSize);
                if (sub is null) return new FsScan(true, true, false, false, false);

                bool wim = false, esd = false, swm = false;
                foreach (var (sname, sIsDir, _, _) in ParseIso9660Dir(sub, len))
                {
                    if (sIsDir) continue;
                    if (sname.Equals("INSTALL.WIM", StringComparison.OrdinalIgnoreCase)) wim = true;
                    if (sname.Equals("INSTALL.ESD", StringComparison.OrdinalIgnoreCase)) esd = true;
                    if (sname.EndsWith(".SWM", StringComparison.OrdinalIgnoreCase)) swm = true;
                }

                return new FsScan(true, true, wim, esd, swm);
            }

            // 能读根目录但没有 sources
            return new FsScan(true, false, false, false, false);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or IndexOutOfRangeException)
        {
            return new FsScan(false, false, false, false, false);
        }
    }

    private static List<(string Name, bool IsDir, long Lba, int Len)> ParseIso9660Dir(byte[] data, int length)
    {
        var list = new List<(string, bool, long, int)>();
        int pos = 0;
        int guard = 0;

        while (pos < length && pos < data.Length && guard++ < 4096)
        {
            int recLen = data[pos];
            if (recLen == 0)
            {
                int next = ((pos / SectorSize) + 1) * SectorSize;
                if (next <= pos) break;
                pos = next;
                continue;
            }

            int nameLen = data[pos + 32];
            string raw = Encoding.ASCII.GetString(data, pos + 33, nameLen);

            // ISO9660 名称形如 "SOURCES;1" / "INSTALL.WIM;1"
            int semi = raw.IndexOf(';');
            if (semi >= 0) raw = raw.Substring(0, semi);
            string name = raw.TrimEnd('.');

            bool isDir = (data[pos + 25] & 2) != 0;
            long lba = BitConverter.ToUInt32(data, pos + 2);
            int len = BitConverter.ToInt32(data, pos + 10);

            // 跳过 "." 与 ".."（名称是 0x00 / 0x01 单字节）
            if (nameLen != 1)
                list.Add((name, isDir, lba, len));

            pos += recLen;
        }

        return list;
    }

    // ═══════════════════════════════════════════════════════════
    //  UDF (ECMA-167)
    // ═══════════════════════════════════════════════════════════

    private static FsScan TryUdf(FileStream fs)
    {
        try
        {
            var udf = UdfVolume.Open(fs);
            if (udf is null) return new FsScan(false, false, false, false, false);

            var root = udf.ReadDirectory(udf.RootDirectoryBlock);
            if (root is null) return new FsScan(false, false, false, false, false);

            foreach (var e in root)
            {
                if (!e.IsDirectory || !e.Name.Equals("sources", StringComparison.OrdinalIgnoreCase))
                    continue;

                var sub = udf.ReadDirectory(e.Block);
                if (sub is null) return new FsScan(true, true, false, false, false);

                bool wim = false, esd = false, swm = false;
                foreach (var s in sub)
                {
                    if (s.IsDirectory) continue;
                    if (s.Name.Equals("install.wim", StringComparison.OrdinalIgnoreCase)) wim = true;
                    if (s.Name.Equals("install.esd", StringComparison.OrdinalIgnoreCase)) esd = true;
                    if (s.Name.EndsWith(".swm", StringComparison.OrdinalIgnoreCase)) swm = true;
                }

                return new FsScan(true, true, wim, esd, swm);
            }

            return new FsScan(true, false, false, false, false);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or IndexOutOfRangeException)
        {
            return new FsScan(false, false, false, false, false);
        }
    }

    private readonly record struct UdfEntry(string Name, bool IsDirectory, long Block);

    /// <summary>最小可用的 UDF 读取器：只做「找根目录 → 列目录」。</summary>
    private sealed class UdfVolume
    {
        private const int SectorSize = 2048;

        private FileStream _fs = null!;
        private long _partitionStart;
        private bool _longAd;

        public long RootDirectoryBlock { get; private set; }

        public static UdfVolume? Open(FileStream fs)
        {
            var v = new UdfVolume { _fs = fs };
            return v.Initialize() ? v : null;
        }

        private bool Initialize()
        {
            // 锚点卷描述符在 sector 256（备份在 512 与末尾）
            long[] anchors = { 256, 512, (_fs.Length / SectorSize) - 256 };

            foreach (long anchor in anchors)
            {
                if (anchor <= 0 || anchor * SectorSize >= _fs.Length) continue;

                var avdp = ReadSector(_fs, anchor);
                if (avdp is null || BitConverter.ToUInt16(avdp, 0) != 2) continue;

                uint vdsLen = BitConverter.ToUInt32(avdp, 16);
                uint vdsLba = BitConverter.ToUInt32(avdp, 20);
                if (vdsLba == 0 || vdsLen == 0) continue;

                if (InitializeFromVds(vdsLba, vdsLen)) return true;
            }

            return false;
        }

        private bool InitializeFromVds(uint vdsLba, uint vdsLen)
        {
            int sectors = (int)Math.Min((vdsLen + SectorSize - 1) / SectorSize, 64);
            long fsdBlock = -1;

            for (int i = 0; i < sectors; i++)
            {
                var s = ReadSector(_fs, vdsLba + i);
                if (s is null) return false;

                switch (BitConverter.ToUInt16(s, 0))
                {
                    case 5: // Partition Descriptor
                        _partitionStart = BitConverter.ToUInt32(s, 188);
                        break;

                    case 6: // Logical Volume Descriptor
                        fsdBlock = BitConverter.ToUInt32(s, 252);
                        // 分区映射类型：1 = Type1（short_ad），2 = Type2（long_ad）
                        uint mapLen = BitConverter.ToUInt32(s, 264);
                        if (mapLen > 0 && 440 + 1 < s.Length)
                            _longAd = s[440] == 2;
                        break;

                    case 8: // Terminating Descriptor
                        i = sectors;
                        break;
                }
            }

            if (fsdBlock < 0 || _partitionStart <= 0) return false;

            // File Set Descriptor
            var fsd = ReadSector(_fs, _partitionStart + fsdBlock);
            if (fsd is null || BitConverter.ToUInt16(fsd, 0) != 256) return false;

            // Root Directory ICB 是 long_ad，位于偏移 400
            uint rootBlock = BitConverter.ToUInt32(fsd, 404);
            if (rootBlock == 0) return false;

            RootDirectoryBlock = rootBlock;
            return true;
        }

        public List<UdfEntry>? ReadDirectory(long block)
        {
            var fe = ReadSector(_fs, _partitionStart + block);
            if (fe is null) return null;

            ushort tag = BitConverter.ToUInt16(fe, 0);
            // 261 = File Entry，266 = Extended File Entry
            int extAttrOff, adLenOff;
            if (tag == 261) { extAttrOff = 168; adLenOff = 172; }
            else if (tag == 266) { extAttrOff = 208; adLenOff = 212; }
            else return null;

            // FileType 位于 ICB Tag（偏移 16）+ 11 = 27；4 = 目录
            if (fe[27] != 4) return null;

            long infoLen = (long)BitConverter.ToUInt64(fe, 56);
            if (infoLen <= 0 || infoLen > 4L * 1024 * 1024) return null;

            uint extAttrLen = BitConverter.ToUInt32(fe, extAttrOff);
            int adStart = (tag == 261 ? 176 : 216) + (int)extAttrLen;

            int adSize = _longAd ? 16 : 8;
            int adCount = (int)(BitConverter.ToUInt32(fe, adLenOff) / adSize);

            // 收集所有 extent
            var data = new MemoryStream();
            for (int i = 0; i < adCount && data.Length < infoLen; i++)
            {
                int off = adStart + i * adSize;
                if (off + 8 > fe.Length) break;

                uint raw = BitConverter.ToUInt32(fe, off);
                uint type = (raw >> 30) & 3;
                int extentLen = (int)(raw & 0x3FFFFFFF);
                uint pos = BitConverter.ToUInt32(fe, off + 4);

                // type 0 = 已记录，1 = 未记录（全零）
                if (type == 1)
                {
                    data.Write(new byte[Math.Min(extentLen, (int)(infoLen - data.Length))]);
                    continue;
                }
                if (type != 0) break;

                int take = (int)Math.Min(extentLen, infoLen - data.Length);
                var chunk = ReadSectors(_fs, _partitionStart + pos, (take + SectorSize - 1) / SectorSize);
                if (chunk is null) break;
                data.Write(chunk, 0, take);
            }

            return ParseFileIdentifiers(data.ToArray(), (int)infoLen);
        }

        private static List<UdfEntry> ParseFileIdentifiers(byte[] dir, int length)
        {
            var list = new List<UdfEntry>();
            int pos = 0;
            int guard = 0;

            while (pos < length && pos + 38 <= dir.Length && guard++ < 4096)
            {
                if (BitConverter.ToUInt16(dir, pos) != 257) // File Identifier Descriptor
                {
                    int next = ((pos / SectorSize) + 1) * SectorSize;
                    if (next <= pos) break;
                    pos = next;
                    continue;
                }

                byte fileChar = dir[pos + 18];
                int nameLenBytes = dir[pos + 19];
                int implUseLen = BitConverter.ToUInt16(dir, pos + 36);
                int nameOff = pos + 38 + implUseLen;

                // 记录长度 = 38 + L_IU + L_FI，按 4 字节对齐（不是 L_FI）
                int recLen = ((pos + 38 + implUseLen + nameLenBytes + 3) >> 2) << 2;
                int advance = recLen - pos;
                if (advance <= 0) break;

                bool isParent = (fileChar & 0x08) != 0;
                bool isDir = (fileChar & 0x02) != 0;

                if (!isParent && nameLenBytes > 1 && nameOff + nameLenBytes <= dir.Length)
                {
                    byte cid = dir[nameOff];
                    int len = nameLenBytes - 1;

                    string name;
                    if (cid == 8)
                        name = Encoding.UTF8.GetString(dir, nameOff + 1, len);
                    else if (cid == 16)
                        name = Encoding.BigEndianUnicode.GetString(dir, nameOff + 1, len);
                    else
                        name = Encoding.ASCII.GetString(dir, nameOff + 1, len);

                    // ICB 是 long_ad：长度 @+20，块号 @+24
                    long icbBlock = BitConverter.ToUInt32(dir, pos + 24);
                    list.Add(new UdfEntry(name, isDir, icbBlock));
                }

                pos += advance;
            }

            return list;
        }
    }

    // ═══════════════════════════════════════════════════════════
    //  扇区读取
    // ═══════════════════════════════════════════════════════════

    private static byte[]? ReadSector(FileStream fs, long lba)
    {
        if (lba < 0) return null;
        long offset = lba * SectorSize;
        if (offset + SectorSize > fs.Length) return null;

        var buf = new byte[SectorSize];
        fs.Seek(offset, SeekOrigin.Begin);

        int read = 0;
        while (read < SectorSize)
        {
            int n = fs.Read(buf, read, SectorSize - read);
            if (n <= 0) return null;
            read += n;
        }

        return buf;
    }

    private static byte[]? ReadSectors(FileStream fs, long lba, int count)
    {
        if (count <= 0 || lba < 0) return null;

        long offset = lba * SectorSize;
        long total = (long)count * SectorSize;
        if (offset + total > fs.Length) return null;

        var buf = new byte[total];
        fs.Seek(offset, SeekOrigin.Begin);

        int read = 0;
        while (read < buf.Length)
        {
            int n = fs.Read(buf, read, buf.Length - read);
            if (n <= 0) break;
            read += n;
        }

        return read == buf.Length ? buf : null;
    }
}
