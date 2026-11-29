using System.Security.Cryptography;
using System.Text;
using IsoSplitter.Core.Iso;

namespace E2ETests;

/// <summary>测试用 ISO 字节解析辅助（独立于产品代码，直接按 ECMA-119 解析 Joliet 树）。</summary>
internal static class IsoProbe
{
    private const int S = Iso9660Writer.SectorSize;

    private record struct Entry(string RelPath, long Lba, long Length, bool IsDir);

    /// <summary>列出全部文件（Joliet 名，正斜杠相对路径）。</summary>
    public static List<string> ListFiles(byte[] b)
    {
        var (rootLba, rootLen) = JolietRoot(b);
        return EnumEntries(b, rootLba, rootLen, "").Where(e => !e.IsDir).Select(e => e.RelPath).ToList();
    }

    /// <summary>读取指定路径文件内容的 SHA256（大写十六进制）。</summary>
    public static string HashOfFile(byte[] b, string isoPath)
    {
        var target = isoPath.Replace('\\', '/').TrimStart('/');
        var (rootLba, rootLen) = JolietRoot(b);
        foreach (var e in EnumEntries(b, rootLba, rootLen, ""))
            if (!e.IsDir && string.Equals(e.RelPath, target, StringComparison.OrdinalIgnoreCase))
            {
                var slice = new byte[e.Length];
                Array.Copy(b, e.Lba * S, slice, 0, e.Length);
                return Convert.ToHexString(SHA256.HashData(slice));
            }
        throw new FileNotFoundException($"ISO 内不存在：{isoPath}");
    }

    /// <summary>取指定路径文件的 extent LBA（起始扇区号）；不存在返回 -1。</summary>
    public static long ExtentLbaOf(byte[] b, string isoPath)
    {
        var target = isoPath.Replace('\\', '/').TrimStart('/');
        var (rootLba, rootLen) = JolietRoot(b);
        foreach (var e in EnumEntries(b, rootLba, rootLen, ""))
            if (!e.IsDir && string.Equals(e.RelPath, target, StringComparison.OrdinalIgnoreCase))
                return e.Lba;
        return -1;
    }

    /// <summary>El Torito 引导目录 LBA；无引导记录返回 -1。</summary>
    public static long BootCatalogLba(byte[] b)
    {
        for (int i = 16; i < 40; i++)
        {
            int o = i * S;
            if (o + 6 > b.Length) break;
            if (Ascii(b, o + 1, 5) != "CD001") break;
            if (b[o] == 0) return BitConverter.ToUInt32(b, o + 71);
            if (b[o] == 255) break;
        }
        return -1;
    }

    /// <summary>
    /// 递归枚举目录树。
    ///
    /// 必须按 <paramref name="dirLen"/>（目录记录里的真实长度）跨多个扇区扫描：
    /// 大目录（官方 ISO 的 sources\ 有 900+ 条目，跨约 21 个扇区）只读一个扇区
    /// 会漏掉绝大部分条目 —— 这正是本辅助类曾经的缺陷。
    /// </summary>
    private static IEnumerable<Entry> EnumEntries(byte[] b, long dirLba, long dirLen, string prefix)
    {
        if (dirLba <= 0) yield break;
        long o = dirLba * S;
        if (o >= b.Length) yield break;
        if (dirLen <= 0) dirLen = S;
        long end = Math.Min(o + dirLen, b.Length);
        long p = o;
        while (p < end)
        {
            int len = b[p];
            if (len < 2)
            {
                // 记录长度为 0 = 扇区内填充，跳到下一扇区边界继续
                long next = (p / S + 1) * S;
                if (next <= p || next >= end) yield break;
                p = next;
                continue;
            }
            if (p + len > b.Length) yield break;
            int idLen = b[p + 32];
            if (idLen > 1 && p + 33 + idLen <= b.Length)
            {
                string name = Encoding.BigEndianUnicode.GetString(b, (int)p + 33, idLen);
                long extLba = BitConverter.ToUInt32(b, (int)p + 2);
                long extLen = BitConverter.ToUInt32(b, (int)p + 10);
                bool isDir = (b[p + 25] & 0x02) != 0;
                string rel = prefix + name;
                if (isDir)
                {
                    foreach (var c in EnumEntries(b, extLba, extLen, rel + "/")) yield return c;
                }
                else
                {
                    yield return new Entry(rel, extLba, extLen, false);
                }
            }
            p += len;
        }
    }

    /// <summary>找 Joliet SVD（type=2 且转义序列 %/E），返回其根目录 LBA 与长度。</summary>
    private static (long Lba, long Len) JolietRoot(byte[] b)
    {
        for (int i = 16; i < 40; i++)
        {
            int o = i * S;
            if (o + 6 > b.Length) break;
            if (Ascii(b, o + 1, 5) != "CD001") break;
            if (b[o] == 2 && b[o + 88] == 0x25 && b[o + 89] == 0x2F && b[o + 90] == 0x45)
                return (BitConverter.ToUInt32(b, o + 158), BitConverter.ToUInt32(b, o + 166));
            if (b[o] == 255) break;
        }
        return (-1, 0);
    }

    private static string Ascii(byte[] b, int o, int n) => Encoding.ASCII.GetString(b, o, n);
}
