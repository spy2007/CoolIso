using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace DiscBuilder2;

/// <summary>
/// 按用户指定的 6 步流程，把官方 Windows ISO 拆成多张可引导盘。
///
///   1. 解压官方 ISO 到临时文件夹 A（本工具直接挂载读取，等价于解压）
///   2. DISM /Split-Image 把 A\sources\install.wim 拆成 install.swm, install2.swm ...
///   3. 每个新 ISO 都用**源镜像原样的 El Torito 引导目录与引导映像**
///   4. 把 A 内除 sources\install.wim 外的所有文件复制进每一个新 ISO
///   5. install.swm → disc1\sources\、install2.swm → disc2\sources\ ...
///   6. 全部输出到用户指定目录
///
/// 设计要点：
///   - 引导记录**原样复用**，不重建。官方 ISO 的 El Torito 引导目录由微软定制，
///     字段细节不能凭猜测重建；原样复制可保证与官方盘完全同构，UEFI/BIOS 都能引导。
///   - 每张盘都包含完整的安装环境（setup.exe、boot.wim、字体等），
///     这样换盘时无论插入哪一张，setup 都能找到它需要的资源。
///   - 分卷文件名遵循 DISM 规则：第 1 卷是 install.swm（无 1），第 2 卷起是 install2.swm。
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        try
        {
            return args.Length > 0 && args[0] == "split" ? CmdSplit(args) : Usage();
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"ERROR: {ex.Message}");
            if (ex.InnerException is not null) Console.Error.WriteLine($"  inner: {ex.InnerException.Message}");
            return 1;
        }
    }

    private static int Usage()
    {
        Console.WriteLine("DiscBuilder2 - 官方引导环境分卷分盘");
        Console.WriteLine();
        Console.WriteLine("  DiscBuilder2 split <官方ISO> <输出目录> [选项]");
        Console.WriteLine();
        Console.WriteLine("选项:");
        Console.WriteLine("  --outdir <dir>      输出目录（也可作为第 3 个位置参数）");
        Console.WriteLine("  --filesize <MiB>    每个 swm 的目标大小，默认按盘容量自动算");
        Console.WriteLine("  --disc-size <GiB>   单盘容量上限，默认 4.38 (DVD-R)");
        Console.WriteLine("  --index <N>         只导出指定 WIM 索引，默认全部导出");
        Console.WriteLine("  --work <dir>        工作目录（存放导出的 wim 与 swm），默认 <输出目录>\\_work");
        Console.WriteLine("  --keep-work         完成后保留工作目录");
        Console.WriteLine("  --dry-run           只做计划与体积核算，不实际生成");
        return 2;
    }

    // ───────────────────────── split ─────────────────────────

    private static int CmdSplit(string[] args)
    {
        if (args.Length < 3) { Console.Error.WriteLine("缺少参数"); return Usage(); }

        var srcIso = Path.GetFullPath(args[1]);
        string? outDir = null;
        long fileSizeMiB = 0;
        double discSizeGiB = 4.38;
        int index = 0;
        string? workDir = null;
        bool keepWork = false;
        bool dryRun = false;
        char? mountDrive = null;

        // 第 3 个位置参数若不以 -- 开头，视作输出目录
        int start = 2;
        if (!args[2].StartsWith("--")) { outDir = Path.GetFullPath(args[2]); start = 3; }

        for (int i = start; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--outdir":    outDir = Path.GetFullPath(args[++i]); break;
                case "--filesize":  fileSizeMiB = long.Parse(args[++i]); break;
                case "--disc-size": discSizeGiB = double.Parse(args[++i]); break;
                case "--index":     index = int.Parse(args[++i]); break;
                case "--work":      workDir = Path.GetFullPath(args[++i]); break;
                case "--keep-work": keepWork = true; break;
                case "--dry-run":   dryRun = true; break;
                case "--mount":
                    var mv = args[++i].TrimEnd(':');
                    mountDrive = char.ToUpperInvariant(mv[0]);
                    break;
            }
        }

        if (outDir is null) { Console.Error.WriteLine("必须指定输出目录"); return Usage(); }
        if (!File.Exists(srcIso)) { Console.Error.WriteLine($"源 ISO 不存在: {srcIso}"); return 1; }

        // DISM 的 /LogPath 对路径长度敏感：路径过深会报 Error 5「无法创建日志文件」。
        // 因此工作目录默认取盘符根下的短路径，而不是输出目录的子目录。
        // 必须在会话工作区内（沙箱限制），放在输出目录下的短名子目录。

        workDir ??= Path.Combine(outDir, "w");
        Directory.CreateDirectory(workDir);

        Console.WriteLine("=== 官方引导环境分卷分盘 ===");
        Console.WriteLine($"  源 ISO   : {srcIso}");
        Console.WriteLine($"  输出目录 : {outDir}");
        Console.WriteLine($"  工作目录 : {workDir}");
        Console.WriteLine($"  单盘上限 : {discSizeGiB} GiB");
        Console.WriteLine();

        // ── 步骤 1+2：挂载源 ISO，导出并拆分 install.wim ──
        Console.WriteLine("[1-2] 处理源镜像的 install.wim");

        // 挂载必须由调用方（pwsh）完成：本进程派生 PowerShell 调 Mount-DiskImage
        // 会被沙箱拒绝（R11/R14），因此支持 --mount 传入已挂载的盘符。
        bool mounted;
        char drive;
        if (mountDrive.HasValue)
        {
            drive = mountDrive.Value;
            mounted = false;
            Console.WriteLine($"  使用外部挂载盘符 {drive}:"); 
        }
        else
        {
            mounted = MountIso(srcIso, out drive);
        }
        try
        {
            var root = $"{drive}:\\";
            var wimPath = FindInstallImage(root);
            if (wimPath is null)
            {
                Console.Error.WriteLine("  源 ISO 内未找到 sources\\install.wim 或 install.esd");
                return 1;
            }
            Console.WriteLine($"  找到: {wimPath}");
            var wimInfo = new FileInfo(wimPath);

            // 若源是 esd，DISM 不能直接拆分，需先导出为 wim
            string exportedWim;
            if (wimPath.EndsWith(".esd", StringComparison.OrdinalIgnoreCase))
            {
                Console.WriteLine("  源为 install.esd，先导出为 wim ...");
                exportedWim = Path.Combine(workDir, "install.wim");
                RunDism($"/Export-Image /SourceImageFile:\"{wimPath}\" /SourceIndex:{(index > 0 ? index : 1)} " +
                        $"/DestinationImageFile:\"{exportedWim}\" /Compress:max " +
                        $"/ScratchDir:\"{Path.Combine(workDir, "dism")}\"");
            }
            else
            {
                exportedWim = wimPath;
            }

            // 估算除 install.wim 之外的引导环境体积
            long envBytes = 0;
            foreach (var f in Directory.GetFiles(root, "*", SearchOption.AllDirectories))
            {
                if (string.Equals(Path.GetFullPath(f), Path.GetFullPath(wimPath), StringComparison.OrdinalIgnoreCase))
                    continue;
                envBytes += new FileInfo(f).Length;
            }
            Console.WriteLine($"  引导环境（除 install.wim）: {envBytes / 1024.0 / 1024.0:N1} MiB");

            // 计算分卷大小
            if (fileSizeMiB <= 0)
            {
                long discBytes = (long)(discSizeGiB * 1024 * 1024 * 1024);
                long overhead = 8L * 1024 * 1024;              // 目录/路径表等结构开销
                long budget = discBytes - envBytes - overhead;
                fileSizeMiB = budget / (1024 * 1024);
                // 硬约束：ISO9660 单文件 4 GiB
                fileSizeMiB = Math.Min(fileSizeMiB, 4095);
                Console.WriteLine($"  自动分卷大小: {fileSizeMiB} MiB（盘 {discSizeGiB} GiB − 环境 {envBytes / 1024 / 1024} MiB − 开销 8 MiB）");
            }

            var swmDir = Path.Combine(workDir, "swm");
            Directory.CreateDirectory(swmDir);
            Console.WriteLine($"  拆分中（每卷 {fileSizeMiB} MiB）...");
            RunDism($"/Split-Image /ImageFile:\"{exportedWim}\" /SWMFile:\"{Path.Combine(swmDir, "install.swm")}\" " +
                    $"/FileSize:{fileSizeMiB} " +
                    $"/ScratchDir:\"{Path.Combine(workDir, "dism")}\"");

            var swms = Directory.GetFiles(swmDir, "install*.swm")
                                .OrderBy(f => VolNum(f)).ToArray();
            Console.WriteLine($"  产出 {swms.Length} 个分卷:");
            foreach (var s in swms)
                Console.WriteLine($"    {Path.GetFileName(s),-16} {new FileInfo(s).Length / 1024.0 / 1024.0,8:N1} MiB");
            Console.WriteLine();

            // 体积核算
            Console.WriteLine("[核算] 每张盘的体积");
            long discLimit = (long)(discSizeGiB * 1024 * 1024 * 1024);
            bool overflow = false;
            for (int i = 0; i < swms.Length; i++)
            {
                long total = envBytes + new FileInfo(swms[i]).Length;
                var ok = total <= discLimit ? "OK " : "超限";
                if (total > discLimit) overflow = true;
                Console.WriteLine($"  disc{i + 1}: 环境 {envBytes / 1024.0 / 1024.0,7:N1} + 卷 {new FileInfo(swms[i]).Length / 1024.0 / 1024.0,7:N1} " +
                                  $"= {total / 1024.0 / 1024.0,7:N1} MiB  [{ok}]");
            }
            Console.WriteLine();

            if (overflow)
            {
                Console.Error.WriteLine("有盘超过单盘容量上限，请增大 --disc-size 或减小 --filesize");
                return 1;
            }
            if (dryRun) { Console.WriteLine("--dry-run：到此为止"); return 0; }

            // ── 步骤 3+4+5+6：为每个分卷生成一张盘 ──
            Console.WriteLine("[3-6] 生成可引导 ISO");
            var el = IsoSplitter.Core.Iso.ElToritoExtractor.Extract(srcIso)
                     ?? throw new InvalidOperationException("源 ISO 无 El Torito 引导记录，无法制作可引导盘");

            var biosIdx = el.Entries.FindIndex(e => e.PlatformId == 0x00 && e.IsBootable);
            var efiIdx = el.Entries.FindIndex(e => e.PlatformId != 0x00 && e.IsBootable);
            Console.WriteLine($"  引导记录: 目录 LBA {el.CatalogLba}，BIOS 条目 #{biosIdx}，EFI 条目 #{efiIdx}");

            byte[]? biosImg = biosIdx >= 0 ? el.Images[biosIdx] : null;
            byte[]? efiImg = efiIdx >= 0 ? el.Images[efiIdx] : null;

            for (int i = 0; i < swms.Length; i++)
            {
                int discNo = i + 1;
                var name = $"disc{discNo}.iso";
                var outIso = Path.Combine(outDir, name);
                Console.WriteLine();
                Console.WriteLine($"  --- disc{discNo} / {swms.Length}: {name} ---");

                var w = new IsoSplitter.Core.Iso.Iso9660Writer
                {
                    VolumeId = $"WIN_DISC{discNo}",
                    SystemId = "WINPE",
                    PublisherId = "ISO Splitter",
                    ApplicationId = "ISO Splitter",
                    EnableJoliet = false,
                    EnableUdfRecognition = false,
                    RawBootCatalog = el.Catalog,
                    RawBiosBootImage = biosImg,
                    RawEfiBootImage = efiImg,
                    RawBiosEntryIndex = biosIdx,
                    RawEfiEntryIndex = efiIdx
                };

                int files = 0;
                foreach (var f in Directory.GetFiles(root, "*", SearchOption.AllDirectories))
                {
                    if (string.Equals(Path.GetFullPath(f), Path.GetFullPath(wimPath), StringComparison.OrdinalIgnoreCase))
                        continue;
                    var rel = Path.GetRelativePath(root, f).Replace('\\', '/');
                    // 只放本盘的分卷
                    if (rel.StartsWith("sources/install", StringComparison.OrdinalIgnoreCase)
                        && (rel.EndsWith(".swm") || rel.EndsWith(".wim") || rel.EndsWith(".esd")))
                        continue;
                    w.AddFile(rel, f);
                    files++;
                }

                var volName = Path.GetFileName(swms[i]);
                w.AddFile("sources/" + volName, swms[i]);
                files++;

                Console.WriteLine($"    文件 {files} 个，写出中 ...");
                w.Build(outIso);
                var sz = new FileInfo(outIso).Length;
                Console.WriteLine($"    完成: {sz / 1024.0 / 1024.0:N1} MiB");
            }
        }
        finally
        {
            if (mounted) DismountIso(srcIso);
        }

        if (!keepWork)
        {
            try { Directory.Delete(workDir, recursive: true); Console.WriteLine($"\n已清理工作目录"); }
            catch { Console.WriteLine($"\n工作目录未能清理，可手动删除: {workDir}"); }
        }

        Console.WriteLine($"\n全部完成，输出目录: {outDir}");
        return 0;
    }

    // ───────────────────────── 辅助 ─────────────────────────

    private static int VolNum(string path)
    {
        var n = Path.GetFileNameWithoutExtension(path);
        if (n.Equals("install", StringComparison.OrdinalIgnoreCase)) return 1;
        var digits = new string(n.SkipWhile(c => !char.IsDigit(c)).TakeWhile(char.IsDigit).ToArray());
        return int.TryParse(digits, out var v) ? v : 999;
    }

    private static string? FindInstallImage(string root)
    {
        foreach (var name in new[] { "install.wim", "install.esd" })
        {
            var p = Path.Combine(root, "sources", name);
            if (File.Exists(p)) return p;
        }
        return null;
    }

    private static void RunDism(string arguments)
    {
        // DISM 不会自动创建 ScratchDir 与 LogPath 的父目录，缺失时返回 exit 267。
        EnsureDismDirs(arguments);

        var dism = Path.Combine(Environment.SystemDirectory, "Dism.exe");
        var psi = new System.Diagnostics.ProcessStartInfo(dism, arguments)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8
        };
        using var proc = System.Diagnostics.Process.Start(psi)!;
        var outp = proc.StandardOutput.ReadToEnd();
        var err = proc.StandardError.ReadToEnd();
        proc.WaitForExit();

        // 只打印关键行，避免刷屏
        foreach (var line in outp.Split('\n'))
        {
            var t = line.Trim();
            if (t.Length == 0) continue;
            if (t.Contains("Error") || t.Contains("错误") || t.Contains("completed") ||
                t.Contains("成功") || t.Contains("%"))
                Console.WriteLine("    " + t);
        }

        if (proc.ExitCode != 0)
        {
            Console.Error.WriteLine("  --- DISM 输出 ---");
            Console.Error.WriteLine(outp.Trim());
            if (err.Trim().Length > 0)
            {
                Console.Error.WriteLine("  --- DISM 错误流 ---");
                Console.Error.WriteLine(err.Trim());
            }
            throw new InvalidOperationException($"DISM 失败 (exit {proc.ExitCode})");
        }
    }

    /// <summary>预先创建 /ScratchDir 与 /LogPath 指向的目录。</summary>
    private static void EnsureDismDirs(string arguments)
    {
        var re = new System.Text.RegularExpressions.Regex("/(?:ScratchDir|LogPath):" + "\"([^\"]+)\"");
        foreach (System.Text.RegularExpressions.Match m in re.Matches(arguments))
        {
            var target = m.Groups[1].Value;
            var dir = target.EndsWith(".log", StringComparison.OrdinalIgnoreCase)
                      ? Path.GetDirectoryName(target)
                      : target;
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        }
    }

    private static bool MountIso(string iso, out char drive)
    {
        drive = '\0';
        var script = $"$m = Mount-DiskImage -ImagePath '{iso.Replace("'", "''")}' -PassThru; " +
                     "Start-Sleep -Seconds 3; (($m | Get-Volume).DriveLetter)";
        var psi = new System.Diagnostics.ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add("-NoProfile");
        psi.ArgumentList.Add("-ExecutionPolicy");
        psi.ArgumentList.Add("Bypass");
        psi.ArgumentList.Add("-Command");
        psi.ArgumentList.Add(script);
        using var p = System.Diagnostics.Process.Start(psi)!;
        var outp = p.StandardOutput.ReadToEnd().Trim();
        p.WaitForExit();
        if (outp.Length > 0 && char.IsLetter(outp[0])) drive = outp[0];
        if (drive == '\0') throw new InvalidOperationException($"挂载 ISO 失败: {outp}");
        Console.WriteLine($"  已挂载为 {drive}:");
        return true;
    }

    private static void DismountIso(string iso)
    {
        var psi = new System.Diagnostics.ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add("-NoProfile");
        psi.ArgumentList.Add("-ExecutionPolicy");
        psi.ArgumentList.Add("Bypass");
        psi.ArgumentList.Add("-Command");
        psi.ArgumentList.Add($"Dismount-DiskImage -ImagePath '{iso.Replace("'", "''")}' -ErrorAction SilentlyContinue");
        using var p = System.Diagnostics.Process.Start(psi);
        p?.WaitForExit(20000);
    }
}
