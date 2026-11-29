using System;
using System.IO;
using IsoSplitter.Core.Iso;

// 生成"最小测试光盘"：根目录含 FirPE 目录 + Hooks\afterDesktop.cmd
// 目的：验证 FindWinPEProfilePath.exe 能否在【光盘(CDFS)】上找到根级 FirPE 目录。
// 不写引导记录（本实验只验证文件系统层的目录可见性）。
class Program
{
    static int Main(string[] args)
    {
        var outIso   = args.Length > 0 ? args[0] : "probe.iso";
        var firpeSrc = args.Length > 1 ? args[1] : null!;
        var workDir  = Path.GetDirectoryName(Path.GetFullPath(outIso))!;
        Directory.CreateDirectory(workDir);

        var w = new Iso9660Writer
        {
            VolumeId = "FIRPE_PROBE",
            PublisherId = "IsoSplitterProbe",
            ApplicationId = "PROBE"
        };

        var readme = Path.Combine(workDir, "_readme.txt");
        File.WriteAllText(readme, "profile path probe\r\n");
        w.AddFile("README.TXT", readme);

        // 关键：根级 \FirPE\ 目录，内含 Hooks\afterDesktop.cmd
        w.AddDirectory("FirPE");
        w.AddDirectory("FirPE/Hooks");

        var hookSrc = Path.Combine(workDir, "_afterDesktop.cmd");
        File.WriteAllText(hookSrc, "@echo off\r\necho PROBE-HOOK-RAN > C:\\probe-hook.txt\r\n");
        w.AddFile("FirPE/Hooks/afterDesktop.cmd", hookSrc);

        if (!string.IsNullOrEmpty(firpeSrc) && Directory.Exists(firpeSrc))
        {
            foreach (var f in Directory.GetFiles(firpeSrc, "*", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(firpeSrc, f).Replace('\\', '/');
                w.AddFile("FirPE/" + rel, f);
            }
        }

        w.Build(outIso);
        var fi = new FileInfo(outIso);
        Console.WriteLine($"OK {outIso} {fi.Length} bytes");
        return 0;
    }
}