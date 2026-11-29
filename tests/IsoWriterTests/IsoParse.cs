using System.Security.Cryptography;
using System.Text;
using IsoSplitter.Core.Iso;

namespace IsoWriterTests;

/// <summary>
/// 测试用的 ISO 解析辅助：直接按 ECMA-119 从字节解析 Joliet 目录树。
/// 与产品代码解耦，用于独立验证写入结果。
/// </summary>
internal static class IsoParse
{
    private const int S = Iso9660Writer.SectorSize;

    /// <summary>列出 ISO 内全部文件（Joliet 名，正斜杠相对路径）。</summary>
    public static List<string> ListAllFiles(byte[] b)
    {
        var result = new List<string>();
        long root = JolietRootLba(b);
        if (root <= 0) return result;
        Walk(b, root, "", result);
        return result;
    }

    /// <summary>读取指定 ISO 内路径的文件内容 SHA256（大写十六进制）。</summary>
    public static string HashOf(byte[] b, string isoPath)
    {
        long root = JolietRootLba(b);
        if (root <= 0) throw new InvalidOperationException("无 Joliet SVD");
        var target = isoPath.Replace('\\', '/').TrimStart('/');
        foreach (var f in EnumFiles(b, root, ""))
            if (string.Equals(f.RelPath, target, StringComparison.OrdinalIgnoreCase))
            {
                var slice = new byte[f.Length];
                Array.Copy(b, f.Lba * S, slice, 0, f.Length);
                return Convert.ToHexString(SHA256.HashData(slice));
            }
        throw new FileNotFoundException($"ISO 内不存在：{isoPath}");
    }

    /// <summary>读取指定文件的全部字节。</summary>
    public static byte[] ReadFile(byte[] b, string isoPath)
    {
        long root = JolietRootLba(b);
        var target = isoPath.Replace('\\', '/').TrimStart('/');
        foreach (var f in EnumFiles(b, root, ""))
            if (string.Equals(f.RelPath, target, StringComparison.OrdinalIgnoreCase))
            {
                var slice = new byte[f.Length];
                Array.Copy(b, f.Lba * S, slice, 0, f.Length);
                return slice;
            }
        throw new FileNotFoundException($"ISO 内不存在：{isoPath}");
    }

    private record struct FileEntry(string RelPath, long Lba, long Length);

    /// <summary>枚举全部文件（含子目录递归）。</summary>
    private static IEnumerable<FileEntry> EnumFiles(byte[] b, long dirLba, string prefix)
    {
        long o = dirLba * S;
        long p = o;
        while (p < o + S)
        {
            int len = b[p];
            if (len < 2) break;
            int idLen = b[p + 32];
            if (idLen > 1)   // 跳过 '.'(0x00) 与 '..'(0x01)
            {
                string name = Encoding.BigEndianUnicode.GetString(b, (int)p + 33, idLen);
                long extLba = BitConverter.ToUInt32(b, (int)p + 2);
                long extLen = BitConverter.ToUInt32(b, (int)p + 10);
                bool isDir = (b[p + 25] & 0x02) != 0;
                string rel = prefix + name;
                if (isDir)
                {
                    foreach (var child in EnumFiles(b, extLba, rel + "/"))
                        yield return child;
                }
                else yield return new FileEntry(rel, extLba, extLen);
            }
            p += len;
        }
    }

    private static void Walk(byte[] b, long dirLba, string prefix, List<string> sink)
    {
        foreach (var f in EnumFiles(b, dirLba, prefix))
            sink.Add(f.RelPath);
    }

    /// <summary>找 Joliet SVD（type=2 且转义序列 %/E）并返回其根目录 LBA；找不到返回 -1。</summary>
    public static long JolietRootLba(byte[] b)
    {
        for (int i = 16; i < 32; i++)
        {
            int o = i * S;
            if (o + 6 > b.Length) break;
            if (Encoding.ASCII.GetString(b, o + 1, 5) != "CD001") break;
            if (b[o] == 2 && b[o + 88] == 0x25 && b[o + 89] == 0x2F && b[o + 90] == 0x45)
                return BitConverter.ToUInt32(b, o + 158);
            if (b[o] == 255) break;
        }
        return -1;
    }

    /// <summary>返回卷描述符序列的类型列表（用于断言引导记录存在）。</summary>
    public static List<byte> VolumeDescriptorTypes(byte[] b)
    {
        var types = new List<byte>();
        for (int i = 16; i < 40; i++)
        {
            int o = i * S;
            if (o + 6 > b.Length) break;
            if (Encoding.ASCII.GetString(b, o + 1, 5) != "CD001") break;
            types.Add(b[o]);
            if (b[o] == 255) break;
        }
        return types;
    }

    /// <summary>取 El Torito 引导目录所在 LBA；无引导记录返回 -1。</summary>
    public static long BootCatalogLba(byte[] b)
    {
        for (int i = 16; i < 32; i++)
        {
            int o = i * S;
            if (o + 6 > b.Length) break;
            if (Encoding.ASCII.GetString(b, o + 1, 5) != "CD001") break;
            if (b[o] == 0) return BitConverter.ToUInt32(b, o + 71);
        }
        return -1;
    }
}
