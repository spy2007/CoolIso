// ISO Splitter - Windows 镜像分卷分盘工具
// Copyright (c) 2026 ISO Splitter contributors
// SPDX-License-Identifier: MIT
//using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using IsoSplitter.Core.Iso;

namespace DiscProbe;

/// <summary>
/// M2/M3 验证器:用真实 FirPE ISO 组装 disc1,并证明引导结构逐字段保真。
///
/// 用法:
///   DiscProbe build  &lt;FirPE.iso&gt; &lt;outDir&gt; [--with-swm &lt;file&gt;] [--iface &lt;dir&gt;]
///   DiscProbe verify &lt;source.iso&gt; &lt;built.iso&gt;
///   DiscProbe eltorito &lt;iso&gt;
/// </summary>
internal static class Program
{
    private const int SectorSize = 2048;

    private static int Main(string[] args)
    {
        try
        {
            if (args.Length == 0) { Usage(); return 2; }
            return args[0].ToLowerInvariant() switch
            {
                "eltorito" => CmdElTorito(args),
                "build"    => CmdBuild(args),
                "verify"   => CmdVerify(args),
                "hooks"    => CmdHooks(args),
                _          => Unknown(args[0])
            };
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"ERROR: {ex.Message}");
            if (ex.InnerException is not null) Console.Error.WriteLine($"  inner: {ex.InnerException.Message}");
            return 1;
        }
    }

    private static void Usage()
    {
        Console.WriteLine("DiscProbe <command> ...");
        Console.WriteLine("  eltorito <iso>                                    解析并打印 El Torito 结构");
        Console.WriteLine("  build <FirPE.iso> <outDir> [--with-swm f] [--iface d] [--name n]  组装 disc1");
        Console.WriteLine("  verify <source.iso> <built.iso>                   逐字段比对引导结构");
        Console.WriteLine("  hooks <ifaceDir> <outDir>                         生成 \\FirPE\\Hooks 注入脚本");
    }

    private static int Unknown(string c)
    {
        Console.Error.WriteLine($"未知命令: {c}");
        Usage();
        return 2;
    }

    // ───────────────────────── eltorito ─────────────────────────

    private static int CmdElTorito(string[] args)
    {
        if (args.Length < 2) { Usage(); return 2; }
        var r = ElToritoExtractor.Extract(args[1])
                ?? throw new InvalidOperationException("该 ISO 无 El Torito 引导记录(不可引导)");

        Console.WriteLine($"ISO            : {args[1]}");
        Console.WriteLine($"引导目录 LBA   : {r.CatalogLba}");
        Console.WriteLine($"校验和字段     : 0x{r.Catalog[28] | (r.Catalog[29] << 8):X4}");
        Console.WriteLine($"小端字累加     : 0x{r.ValidationChecksum:X4} {(r.ValidationChecksumOk ? "✅" : "❌")}");
        Console.WriteLine($"Key            : {r.ValidationKey[0]:X2}{r.ValidationKey[1]:X2}");
        Console.WriteLine($"条目数         : {r.Entries.Count}");
        Console.WriteLine();

        for (int i = 0; i < r.Entries.Count; i++)
        {
            var e = r.Entries[i];
            var img = r.Images[i];
            Console.WriteLine($"[{i}] {(e.InSection ? "Section" : "Initial")} platform=0x{e.PlatformId:X2} {e.PlatformName}");
            Console.WriteLine($"    media={e.MediaType} loadSeg=0x{e.LoadSegment:X4} sysType=0x{e.SystemType:X2}");
            Console.WriteLine($"    LBA={e.LoadRba} sectors={e.SectorCount} bytes={e.ImageBytes} bootable={e.IsBootable}");
            if (img.Length > 0)
                Console.WriteLine($"    sha256={Sha256(img)}");
        }
        return 0;
    }

    // ───────────────────────── hooks ─────────────────────────

    private static int CmdHooks(string[] args)
    {
        if (args.Length < 3) { Usage(); return 2; }
        var outDir = args[2];
        var hookDir = Path.Combine(outDir, "FirPE", "Hooks");
        Directory.CreateDirectory(hookDir);

        // ★ 必须 GBK/ANSI 编码：FirPE 的 .cmd 与 Hooks 都按 ANSI 解析中文。
        //   .NET Core 默认不带 GBK，需注册 CodePages provider。
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var gbk = Encoding.GetEncoding(936);

        // afterDesktop.cmd：进桌面后自动拉起光盘上的经典安装程序。
        //
        // 关键设计（PDR R26 / R21）：
        //   1. 不依赖 %USBDrive%（官方定义为「U盘:\FirPE」，光盘下无意义）；
        //      改用 %~dp0 反推脚本自身所在盘 —— 即 disc1 的光驱盘符。
        //   2. 盘符在 PE 下不固定，故仍做一次存在性校验，失败则回退遍历探测。
        //   3. 用 start "" 异步拉起，避免阻塞 PE 启动。
        var hook = string.Join("\r\n", new[]
        {
            "@echo off",
            "rem 由 ISO Splitter 生成：进入 FirPE 桌面后自动运行经典安装程序",
            "setlocal enabledelayedexpansion",
            "",
            "rem ---- 定位 disc1 所在盘（脚本自身的盘符） ----",
            "set \"PE_DISC=%~d0\"",
            "if not exist \"%PE_DISC%\\sources\\setup.exe\" goto :scan",
            "goto :run",
            "",
            ":scan",
            "rem 脚本盘符不可用时，遍历所有盘符探测 sources\\setup.exe",
            "for %%d in (D E F G H I J K L M N O P Q R S T U V W Y Z) do (",
            "  if exist \"%%d:\\sources\\setup.exe\" set \"PE_DISC=%%d:\" & goto :run",
            ")",
            "echo [ISO Splitter] 未找到 sources\\setup.exe >> X:\\Users\\Log.txt",
            "goto :eof",
            "",
            ":run",
            "echo [ISO Splitter] 使用 %PE_DISC% 启动安装程序 >> X:\\Users\\Log.txt",
            "start \"\" \"%PE_DISC%\\sources\\setup.exe\"",
            "goto :eof",
            ""
        });
        File.WriteAllText(Path.Combine(hookDir, "afterDesktop.cmd"), hook, gbk);

        // config.ini：写固定标识，便于排错时确认 PE 用的是我们的目录（R26 缓解②）
        var cfg = string.Join("\r\n", new[]
        {
            "; 由 ISO Splitter 生成",
            "[系统]",
            "计算机名称=ISOSPLITTER",
            "",
            "[应用程序]",
            "自动理顺盘符=0",
            ""
        });
        File.WriteAllText(Path.Combine(outDir, "FirPE", "config.ini"), cfg, gbk);

        Console.WriteLine($"已生成 {hookDir}\\afterDesktop.cmd（GBK）");
        Console.WriteLine($"已生成 {Path.Combine(outDir, "FirPE", "config.ini")}（GBK）");
        return 0;
    }

    // ───────────────────────── build ─────────────────────────

    private static int CmdBuild(string[] args)
    {
        if (args.Length < 3) { Usage(); return 2; }

        var peIso = args[1];
        var outDir = args[2];
        string? swm = null;
        string? swmDir = null;
        string? iface = null;
        string? mountDrive = null;
        bool noJoliet = false, noUdf = false;
        string name = "disc1-boot.iso";

        // 注意：循环上界必须是 args.Length（原为 Length-1，会漏掉最后一个开关，
        // 导致 "--no-joliet --no-udf" 这类放在末尾的标志被静默忽略）。
        for (int i = 3; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--with-swm": swm = args[++i]; break;
                case "--swm-dir":  swmDir = args[++i]; break;
                case "--iface":    iface = args[++i]; break;
                case "--name":     name = args[++i]; break;
                case "--mount":    mountDrive = args[++i]; break;
                case "--no-joliet": noJoliet = true; break;
                case "--no-udf":    noUdf = true; break;
            }
        }

        Directory.CreateDirectory(outDir);

        Console.WriteLine($"源 PE ISO : {peIso}");
        Console.WriteLine($"输出目录  : {outDir}");
        Console.WriteLine();

        // 1) 提取引导结构
        var el = ElToritoExtractor.Extract(peIso)
                 ?? throw new InvalidOperationException("源 PE ISO 不可引导");
        Console.WriteLine($"[1] 提取 El Torito:目录 LBA {el.CatalogLba},条目 {el.Entries.Count},校验和 0x{el.ValidationChecksum:X4}");

        var biosIdx = el.Entries.FindIndex(e => e.PlatformId == 0x00 && e.IsBootable);
        var efiIdx  = el.Entries.FindIndex(e => e.PlatformId != 0x00 && e.IsBootable);
        if (biosIdx < 0 && efiIdx < 0) throw new InvalidOperationException("源 ISO 无可用引导条目");

        byte[]? biosImg = biosIdx >= 0 ? el.Images[biosIdx] : null;
        byte[]? efiImg  = efiIdx  >= 0 ? el.Images[efiIdx]  : null;
        Console.WriteLine($"    BIOS 条目 #{biosIdx}: LBA {el.Entries[biosIdx].LoadRba}, {biosImg?.Length ?? 0} 字节");
        if (efiIdx >= 0) Console.WriteLine($"    EFI  条目 #{efiIdx}: LBA {el.Entries[efiIdx].LoadRba}, {efiImg?.Length ?? 0} 字节");

        // 2) 挂载源 ISO，把引导环境文件树搬进新 ISO
        Console.WriteLine("[2] 遍历源 ISO 文件树 ...");
        char drive;
        bool mounted;
        if (mountDrive is not null)
        {
            drive = mountDrive.TrimEnd(':').ToUpperInvariant()[0];
            mounted = false;   // 外部已挂载，不由本进程卸载
            Console.WriteLine($"    使用外部挂载盘符 {drive}:");
        }
        else
        {
            mounted = MountIso(peIso, out drive);
        }
        try
        {
            var root = $"{drive}:\\";
            var w = new Iso9660Writer
            {
                VolumeId = "WIN_DISC1",
                SystemId = "WINPE",
                PublisherId = "ISO Splitter",
                ApplicationId = "ISO Splitter (FirPE)",
                EnableJoliet = !noJoliet,
                EnableUdfRecognition = !noUdf,
                RawBootCatalog = el.Catalog,
                RawBiosBootImage = biosImg,
                RawEfiBootImage = efiImg,
                RawBiosEntryIndex = biosIdx,
                RawEfiEntryIndex = efiIdx
            };

            int files = 0;
            foreach (var f in Directory.GetFiles(root, "*", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(root, f).Replace('\\', '/');
                w.AddFile(rel, f);
                files++;
            }
            Console.WriteLine($"    已加入 {files} 个文件");

            // 3) 注入 \FirPE\ 接口目录（Hooks + config.ini）
            Console.WriteLine("[3] 注入 \\FirPE\\ 接口目录 ...");
            var tmpIface = Path.Combine(outDir, "_iface");
            Directory.CreateDirectory(tmpIface);
            CmdHooks(new[] { "hooks", "x", tmpIface });

            foreach (var f in Directory.GetFiles(Path.Combine(tmpIface, "FirPE"), "*", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(tmpIface, f).Replace('\\', '/');
                w.AddFile(rel, f);
            }

            // 若提供了完整接口目录（含 Startup/Tools 等），一并纳入
            if (iface is not null && Directory.Exists(iface))
            {
                foreach (var f in Directory.GetFiles(iface, "*", SearchOption.AllDirectories))
                {
                    var rel = Path.GetRelativePath(iface, f).Replace('\\', '/');
                    if (!rel.StartsWith("FirPE", StringComparison.OrdinalIgnoreCase)) rel = "FirPE/" + rel;
                    w.AddFile(rel, f);
                }
                Console.WriteLine($"    追加接口目录 {iface}");
            }

            // 4) 加入分卷
            if (swmDir is not null && Directory.Exists(swmDir))
            {
                var volFiles = Directory.GetFiles(swmDir, "install*.swm")
                                        .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                                        .ToArray();
                Console.WriteLine($"[4] 加入 {volFiles.Length} 个分卷 ...");
                foreach (var vf in volFiles)
                {
                    w.AddFile("sources/" + Path.GetFileName(vf), vf);
                    Console.WriteLine($"    {Path.GetFileName(vf)}  {new FileInfo(vf).Length / 1024 / 1024} MiB");
                }
            }
            else if (swm is not null)
            {
                Console.WriteLine($"[4] 加入分卷 {Path.GetFileName(swm)} ...");
                w.AddFile("sources/" + Path.GetFileName(swm), swm);
            }
            else
            {
                Console.WriteLine("[4] 未指定分卷（仅验证引导结构）");
                // 放一个占位文件，保证 sources 目录存在且镜像非空
                var ph = Path.Combine(outDir, "_placeholder.txt");
                File.WriteAllText(ph, "disc1 probe without swm\r\n");
                w.AddFile("sources/PLACEHOLDER.TXT", ph);
            }

            // 5) 写出
            var outIso = Path.Combine(outDir, name);
            Console.WriteLine($"[5] 写出 {outIso} ...");
            w.Build(outIso);
            var fi = new FileInfo(outIso);
            Console.WriteLine($"    完成: {fi.Length:N0} 字节 ({fi.Length / 1024.0 / 1024.0:F1} MiB)");
            Console.WriteLine();

            // 6) 自检
            Console.WriteLine("[6] 自检 ...");
            return VerifyInternal(peIso, outIso) ? 0 : 1;
        }
        finally
        {
            if (mounted) DismountIso(peIso);
        }
    }

    // ───────────────────────── verify ─────────────────────────

    private static int CmdVerify(string[] args)
    {
        if (args.Length < 3) { Usage(); return 2; }
        return VerifyInternal(args[1], args[2]) ? 0 : 1;
    }

    private static bool VerifyInternal(string srcIso, string builtIso)
    {
        var a = ElToritoExtractor.Extract(srcIso);
        var b = ElToritoExtractor.Extract(builtIso);
        if (a is null || b is null) { Console.WriteLine("  源或产物不可引导"); return false; }

        bool ok = true;
        void Chk(string what, bool cond, string detail = "")
        {
            Console.WriteLine($"  {(cond ? "PASS" : "FAIL")}  {what}{(detail.Length > 0 ? "  " + detail : "")}");
            if (!cond) ok = false;
        }

        Chk("产物可引导(有 El Torito)", true);
        Chk("校验和 0x0000", b.ValidationChecksumOk, $"实际 0x{b.ValidationChecksum:X4}");
        Chk("条目数一致", a.Entries.Count == b.Entries.Count, $"{a.Entries.Count} -> {b.Entries.Count}");
        Chk("Validation platform 一致", a.ValidationPlatformId == b.ValidationPlatformId,
            $"0x{a.ValidationPlatformId:X2} -> 0x{b.ValidationPlatformId:X2}");
        Chk("Key 55AA 一致",
            a.ValidationKey.SequenceEqual(b.ValidationKey),
            $"{BitConverter.ToString(a.ValidationKey)} -> {BitConverter.ToString(b.ValidationKey)}");

        for (int i = 0; i < Math.Min(a.Entries.Count, b.Entries.Count); i++)
        {
            var ea = a.Entries[i];
            var eb = b.Entries[i];
            var ia = a.Images[i];
            var ib = b.Images[i];

            Chk($"[{i}] platform 一致", ea.PlatformId == eb.PlatformId, $"0x{ea.PlatformId:X2}");
            Chk($"[{i}] media 一致", ea.MediaType == eb.MediaType, $"{ea.MediaType}");
            Chk($"[{i}] loadSeg 一致", ea.LoadSegment == eb.LoadSegment, $"0x{ea.LoadSegment:X4}");
            Chk($"[{i}] sectorCount 一致", ea.SectorCount == eb.SectorCount, $"{ea.SectorCount}");
            Chk($"[{i}] loadRBA 已重定位", eb.LoadRba > 0, $"LBA {ea.LoadRba} -> {eb.LoadRba}");

            if (ia.Length > 0 || ib.Length > 0)
            {
                bool same = ia.SequenceEqual(ib);
                Chk($"[{i}] 引导映像逐字节一致", same,
                    same ? $"{ib.Length} 字节 sha256={Sha256(ib)[..16]}…"
                         : $"源 {ia.Length} / 产物 {ib.Length}");
            }
        }

        Console.WriteLine();
        Console.WriteLine(ok ? "==> 引导结构完全保真" : "==> 存在差异");
        return ok;
    }

    // ───────────────────────── 挂载助手 ─────────────────────────

    private static bool MountIso(string iso, out char drive)
    {
        drive = '\0';
        var psi = new System.Diagnostics.ProcessStartInfo("powershell.exe")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add("-NoProfile");
        psi.ArgumentList.Add("-ExecutionPolicy");
        psi.ArgumentList.Add("Bypass");
        psi.ArgumentList.Add("-Command");
        psi.ArgumentList.Add(
            $"$m = Mount-DiskImage -ImagePath '{iso}' -PassThru; Start-Sleep -Seconds 2; " +
            $"(($m | Get-Volume).DriveLetter)");

        using var p = System.Diagnostics.Process.Start(psi)!;
        var outp = p.StandardOutput.ReadToEnd().Trim();
        p.WaitForExit();
        if (outp.Length > 0) drive = outp[0];
        if (drive == '\0') throw new InvalidOperationException($"挂载 ISO 失败: {outp}");
        Console.WriteLine($"    挂载为 {drive}:");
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
        psi.ArgumentList.Add($"Dismount-DiskImage -ImagePath '{iso}' -ErrorAction SilentlyContinue");
        using var p = System.Diagnostics.Process.Start(psi);
        p?.WaitForExit(15000);
        Console.WriteLine("    已卸载");
    }

    private static string Sha256(byte[] data)
    {
        using var sha = SHA256.Create();
        return Convert.ToHexString(sha.ComputeHash(data));
    }
}