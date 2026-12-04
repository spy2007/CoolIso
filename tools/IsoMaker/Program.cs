using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace IsoMaker;

/// <summary>
/// 用 Windows 自带的 IMAPI2 (IMAPI2FS) 生成 UDF 可引导 ISO。
///
/// 为什么必须用 UDF：
///   微软官方 Windows ISO 是 **ISO9660 + UDF 双文件系统**。
///   实测其 ISO9660 主卷里**没有 EFI 目录**（EFI 只在 UDF 里），
///   而 UEFI 固件（OVMF / VMware EFI / Hyper-V Gen2）优先从 UDF 读
///   \EFI\BOOT\BOOTX64.EFI。若产物只有 ISO9660，固件会报
///   "failed to load ... Not Found"，无法 UEFI 引导。
///   自研写入器只实现了 ISO9660+Joliet，所以必须借助 IMAPI2 补 UDF。
///
/// IMAPI2FS 是 Windows 内置组件，无需安装 ADK/第三方工具，符合"零额外安装"。
/// 用法（由 PowerShell 或上层调用）：
///   IsoMaker <源目录> <输出ISO> <BIOS引导映像> [EFI引导映像]
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        if (args.Length < 3)
        {
            Console.Error.WriteLine("用法: IsoMaker <源目录> <输出ISO> <BIOS引导映像.bin> [EFI引导映像.bin]");
            return 2;
        }

        var srcDir = Path.GetFullPath(args[0]);
        var outIso = Path.GetFullPath(args[1]);
        var biosImg = Path.GetFullPath(args[2]);
        string? efiImg = args.Length > 3 ? Path.GetFullPath(args[3]) : null;

        if (!Directory.Exists(srcDir)) { Console.Error.WriteLine($"源目录不存在: {srcDir}"); return 1; }
        if (!File.Exists(biosImg)) { Console.Error.WriteLine($"BIOS 引导映像不存在: {biosImg}"); return 1; }
        if (efiImg is not null && !File.Exists(efiImg)) { Console.Error.WriteLine($"EFI 引导映像不存在: {efiImg}"); return 1; }

        Console.WriteLine("=== IMAPI2 生成 UDF 可引导 ISO ===");
        Console.WriteLine($"  源目录 : {srcDir}");
        Console.WriteLine($"  输出   : {outIso}");
        Console.WriteLine($"  BIOS   : {biosImg}");
        Console.WriteLine($"  EFI    : {efiImg ?? "(无)"}");

        object? fsi = null;
        object? bootOpts = null;
        try
        {
            var fsType = Type.GetTypeFromProgID("IMAPI2FS.MsftFileSystemImage")
                         ?? throw new InvalidOperationException("IMAPI2FS 不可用（系统缺少 IMAPI2 组件）");
            fsi = Activator.CreateInstance(fsType)!;

            // FileSystemsToCreate: 1=ISO9660, 2=Joliet, 4=UDF
            // 官方 ISO 是 ISO9660+UDF，这里用 1|4 更贴近；但部分固件对纯 UDF 更友好。
            // 先试 ISO9660+UDF（5），失败再退纯 UDF（4）。
            dynamic d = fsi;
            d.FileSystemsToCreate = 5;

            // UDF 版本：0x102=1.02, 0x150=1.50, 0x201=2.01, 0x250=2.50
            // Windows 安装介质常用 1.02 / 2.01；取 2.01 兼容性最好
            d.UdfRevision = 0x201;
            d.FreeMediaBlocks = 0;   // 0 = 不限制
            d.VolumeName = "WIN_DISC";

            // 加入目录树
            d.Root.AddTree(srcDir, false);
            Console.WriteLine("  已加入源目录树");

            // 设置 El Torito 引导
            var bootType = Type.GetTypeFromProgID("IMAPI2FS.BootOptions")
                           ?? throw new InvalidOperationException("BootOptions 不可用");
            bootOpts = Activator.CreateInstance(bootType)!;
            dynamic bo = bootOpts;

            // BIOS 引导映像（no-emulation）
            bo.AssignBootImage(OpenComStream(biosImg));
            Console.WriteLine("  已设置 BIOS 引导映像");

            // EFI 引导映像（IMAPI2 支持多引导项，但 API 只暴露一个主引导映像；
            // UEFI 实际靠 UDF 里的 \EFI\BOOT\BOOTX64.EFI 文件，无需单独指定）
            if (efiImg is not null)
                Console.WriteLine("  EFI 靠 UDF 文件 \\EFI\\BOOT\\BOOTX64.EFI，无需单独设置引导项");

            d.BootImageOptions = bootOpts;
            Console.WriteLine("  开始生成镜像...");

            object result = d.CreateResultImage();
            dynamic r = result;
            object imageStream = r.ImageStream;

            // 把 IStream 写到文件
            SaveComStreamToFile(imageStream, outIso);

            Marshal.ReleaseComObject(imageStream);
            Marshal.ReleaseComObject(result);

            var fi = new FileInfo(outIso);
            Console.WriteLine($"  完成: {fi.Length:N0} 字节 ({fi.Length / 1024.0 / 1024.0:N1} MiB)");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"ERROR: {ex.Message}");
            if (ex.InnerException is not null) Console.Error.WriteLine($"  inner: {ex.InnerException.Message}");
            return 1;
        }
        finally
        {
            if (bootOpts is not null) Marshal.ReleaseComObject(bootOpts);
            if (fsi is not null) Marshal.ReleaseComObject(fsi);
        }
    }

    /// <summary>把磁盘文件包成 COM IStream。</summary>
    private static object OpenComStream(string path)
    {
        // 用 ADODB.Stream 读文件，再取其 IStream
        var adType = Type.GetTypeFromProgID("ADODB.Stream")
                     ?? throw new InvalidOperationException("ADODB.Stream 不可用");
        object ad = Activator.CreateInstance(adType)!;
        dynamic s = ad;
        s.Type = 1;              // adTypeBinary
        s.Open();
        s.LoadFromFile(path);
        return s;
    }

    /// <summary>把 COM IStream 完整写入文件。</summary>
    private static void SaveComStreamToFile(object stream, string path)
    {
        if (stream is not IStream ist)
            throw new InvalidOperationException("返回对象不是 IStream");

        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20);
        var buffer = new byte[1 << 20];
        var read = new IntPtr(0);
        var bufHandle = GCHandle.Alloc(buffer, GCHandleType.Pinned);
        try
        {
            var p = bufHandle.AddrOfPinnedObject();
            while (true)
            {
                ist.Read(buffer, buffer.Length, read);
                int n = read.ToInt32();
                if (n <= 0) break;
                var chunk = new byte[n];
                Array.Copy(buffer, chunk, n);
                fs.Write(chunk, 0, n);
            }
        }
        finally
        {
            bufHandle.Free();
            fs.Flush();
        }
    }
}