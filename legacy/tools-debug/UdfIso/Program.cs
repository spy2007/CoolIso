using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace UdfIso;

/// <summary>
/// 用 Windows 内置 IMAPI2FS 生成 UDF 可引导 ISO，并正确把 IStream 落盘。
///
/// 为什么必须 UDF：
///   官方 Windows ISO 是 ISO9660 + UDF 双文件系统。实测其 ISO9660 主卷里
///   **没有 EFI 目录**（EFI 只存在于 UDF 树），而 UEFI 固件（OVMF / VMware EFI /
///   Hyper-V Gen2）优先从 UDF 读 \EFI\BOOT\BOOTX64.EFI。若产物只有 ISO9660，
///   固件报 "failed to load ... Not Found"，无法 UEFI 引导。
///
/// 关键实现点：
///   - IMAPI2FS 对象必须用 Type.InvokeMember 的 late-bound 方式访问，
///     直接 dynamic / 强类型接口在部分环境会抛 C0AAB138（IMAPI_E_NOFORMAT）。
///   - 生成结果的 ImageStream 是 COM IStream，用 ComTypes.IStream 强转后 Read 即可。
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        if (args.Length < 3)
        {
            Console.Error.WriteLine("用法: UdfIso <源目录> <输出ISO> <BIOS引导映像> [UDF版本hex] [卷标]");
            return 2;
        }

        var srcDir = Path.GetFullPath(args[0]);
        var outIso = Path.GetFullPath(args[1]);
        var biosImg = Path.GetFullPath(args[2]);
        int udfRev = args.Length > 3 ? Convert.ToInt32(args[3], 16) : 0x201;
        string volName = args.Length > 4 ? args[4] : "WIN_DISC";

        if (!Directory.Exists(srcDir)) { Console.Error.WriteLine($"源目录不存在: {srcDir}"); return 1; }
        if (!File.Exists(biosImg)) { Console.Error.WriteLine($"BIOS 引导映像不存在: {biosImg}"); return 1; }

        Console.WriteLine("=== IMAPI2 生成 UDF 可引导 ISO ===");
        Console.WriteLine($"  源目录 : {srcDir}");
        Console.WriteLine($"  输出   : {outIso}");
        Console.WriteLine($"  BIOS   : {biosImg}");
        Console.WriteLine($"  UDF    : 0x{udfRev:X}");

        object? fsi = null, bootOpts = null, biosStream = null, result = null, imgStream = null;
        try
        {
            // ── 创建 IMAPI2FS 对象（late-bound，避免 C0AAB138）──
            var fsType = Type.GetTypeFromProgID("IMAPI2FS.MsftFileSystemImage", throwOnError: false)
                         ?? throw new InvalidOperationException("系统未安装 IMAPI2FS 组件");
            fsi = Activator.CreateInstance(fsType)
                  ?? throw new InvalidOperationException("创建 IMAPI2FS 失败");

            // FileSystemsToCreate: 1=ISO9660, 2=Joliet, 4=UDF
            Set(fsi, "FileSystemsToCreate", 4);         // 纯 UDF（UEFI 最友好）
            Set(fsi, "UdfRevision", udfRev);
            Set(fsi, "VolumeName", volName);
            Console.WriteLine("  IMAPI2FS 已创建，模式=UDF");

            // ── 加入目录树 ──
            var root = Get(fsi, "Root");
            Call(root, "AddTree", srcDir, false);
            Console.WriteLine("  目录树已加入");

            // ── El Torito 引导映像 ──
            var boType = Type.GetTypeFromProgID("IMAPI2FS.BootOptions")!;
            bootOpts = Activator.CreateInstance(boType)!;

            var adType = Type.GetTypeFromProgID("ADODB.Stream")!;
            biosStream = Activator.CreateInstance(adType)!;
            Set(biosStream, "Type", 1);                  // adTypeBinary
            Call(biosStream, "Open");
            Call(biosStream, "LoadFromFile", biosImg);
            Call(bootOpts, "AssignBootImage", biosStream);
            Set(fsi, "BootImageOptions", bootOpts);
            Console.WriteLine("  BIOS 引导映像已设置");

            // ── 生成镜像 ──
            Console.WriteLine("  生成镜像中...");
            result = Call(fsi, "CreateResultImage");
            imgStream = Get(result, "ImageStream");
            var blocks = Convert.ToInt64(Get(result, "TotalBlocks") ?? 0);
            Console.WriteLine($"  镜像大小: {blocks * 2048 / 1024.0 / 1024.0:N1} MiB ({blocks} 块)");

            // ── IStream -> 文件 ──
            WriteStream(imgStream, outIso);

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
            foreach (var o in new[] { imgStream, result, biosStream, bootOpts, fsi })
                if (o is not null) { try { Marshal.ReleaseComObject(o); } catch { } }
        }
    }

    // ── late-bound 辅助 ──

    private static object? Get(object target, string prop) =>
        target.GetType().InvokeMember(prop,
            BindingFlags.GetProperty, null, target, null);

    private static void Set(object target, string prop, object value) =>
        target.GetType().InvokeMember(prop,
            BindingFlags.SetProperty, null, target, new[] { value });

    private static object? Call(object target, string method, params object[] argv) =>
        target.GetType().InvokeMember(method,
            BindingFlags.InvokeMethod, null, target, argv);

    // ── IStream 落盘 ──

    private static void WriteStream(object comStream, string path)
    {
        var istream = comStream as IStream
                      ?? throw new InvalidOperationException("ImageStream 不是 IStream");

        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write,
                                      FileShare.None, 1 << 20);
        var buffer = new byte[1 << 20];
        var readPtr = Marshal.AllocHGlobal(4);
        try
        {
            long total = 0;
            long nextReport = 64L << 20;
            while (true)
            {
                Marshal.WriteInt32(readPtr, 0);
                istream.Read(buffer, buffer.Length, readPtr);
                int n = Marshal.ReadInt32(readPtr);
                if (n <= 0) break;
                fs.Write(buffer, 0, n);
                total += n;
                if (total >= nextReport)
                {
                    Console.WriteLine($"    ... {total / 1024.0 / 1024.0:N1} MiB");
                    nextReport += 64L << 20;
                }
            }
            fs.Flush();
            Console.WriteLine($"  已写入: {total:N0} 字节");
        }
        finally
        {
            Marshal.FreeHGlobal(readPtr);
        }
    }
}