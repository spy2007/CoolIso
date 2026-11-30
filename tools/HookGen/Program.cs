using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace HookGen;

/// <summary>
/// 生成 disc1 的 \FirPE\ 接口目录（Hooks + config.ini）。
///
/// 这套脚本已在 VMware(BIOS) 上端到端验证通过并进入 Windows OOBE；
/// 同时按 UEFI 规范实现了 GPT + ESP 分支（用于 Hyper-V Gen2 等纯 UEFI 环境）。
///
/// ★ 关键设计约束（全部为实测踩坑所得，改动前务必先读）
///
/// 1) 钩子由 FirPE 的 pecmd.ini 以 `EXEC -hide` 调用，默认运行在**隐藏窗口**。
///    必须把自己重新拉起一次到可见窗口，否则用户看到"什么都没发生"。
///    且不能写 `cmd /k ""%~f0""`：cmd 会剥引号后误判为输出重定向，
///    弹出"是否替换文件"的交互框而卡死。改为 copy 到本地短路径再 start。
///
/// 2) 脚本被复制到 X:\windows 后执行，`%~d0` 得到的是 **X:（RAM 盘）**，
///    不是 disc1 光驱。因此定位 disc1 必须**遍历所有盘符**找 sources\install.swm。
///
/// 3) `for %%d (...) do set "DISC=..."` 之后必须用 `!DISC!`（延迟展开），
///    用 `%DISC%` 会拿到循环前的旧值（空）。
///
/// 4) PE 里没有 C: 盘，`md C:\xxx` 会失败。中间文件一律放 X:\ 或 %TEMP%。
///
/// 5) 多分卷必须**全部就位**后再 DISM。只给 install.swm 会让 DISM 报
///    1812「映像文件不包含资源区域」，装出来的系统缺注册表（0xc000000f）。
///
/// 6) **固件类型决定分区方案，不能混用**：
///      BIOS/legacy → MBR + 活动主分区 + bcdboot /f BIOS + bootsect /mbr
///      UEFI        → GPT + ESP(FAT32)  + bcdboot /f UEFI（无需 bootsect/active）
///    用 MBR 分区在纯 UEFI 固件（如 Hyper-V Gen2）下**根本无法启动**。
///    固件类型从注册表 PEFirmwareType 读取：1 = BIOS，2 = UEFI。
///
/// 7) 磁盘控制器驱动：Win10/11 映像不含 LsiLogic 驱动，VMware 下会
///    INACCESSIBLE_BOOT_DEVICE(0x7B)。Hyper-V 用 SCSI(storvsc)，Win10 内置，正常。
///
/// 8) 脚本必须 GBK/ANSI 编码、无 BOM。
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        // 只需要输出目录一个参数；--index / --single 可选。
        if (args.Length < 1)
        {
            Console.Error.WriteLine("用法: HookGen <输出目录> [--index N] [--single]");
            Console.Error.WriteLine("  生成 <输出目录>\\FirPE\\Hooks\\afterDesktop.cmd 与 config.ini");
            Console.Error.WriteLine("  --index N   要应用的 WIM 映像索引（默认 1）");
            Console.Error.WriteLine("  --single    单盘模式：分卷已在同目录，不做换盘收集");
            return 2;
        }

        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var gbk = Encoding.GetEncoding(936);

        var outDir = Path.GetFullPath(args[0]);
        int index = 1;
        bool single = false;
        for (int i = 1; i < args.Length; i++)
        {
            if (args[i] == "--index" && i + 1 < args.Length) index = int.Parse(args[++i]);
            else if (args[i] == "--single") single = true;
        }

        var firpe = Path.Combine(outDir, "FirPE");
        var hooks = Path.Combine(firpe, "Hooks");
        Directory.CreateDirectory(hooks);

        var hookPath = Path.Combine(hooks, "afterDesktop.cmd");
        File.WriteAllText(hookPath, BuildHook(index, single), gbk);
        Report(hookPath);

        var cfgPath = Path.Combine(firpe, "config.ini");
        File.WriteAllText(cfgPath, BuildConfig(), gbk);
        Report(cfgPath);

        return 0;
    }

    private static void Report(string path)
    {
        var bytes = File.ReadAllBytes(path);
        bool bom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
        Console.WriteLine($"已生成 {path}  ({bytes.Length} 字节, {(bom ? "含 BOM ✗" : "无 BOM ✓")})");
    }

    private static string BuildHook(int imageIndex, bool single)
    {
        var sb = new StringBuilder();

        sb.AppendLine("@echo off");
        sb.AppendLine("rem ============================================================");
        sb.AppendLine("rem  由 ISO Splitter 生成 —— 分卷装盘引导脚本");
        sb.AppendLine("rem  流程：定位 disc1 → 识别固件 → 分区 → 收齐分卷 → DISM → 写引导");
        sb.AppendLine("rem  支持 BIOS(MBR) 与 UEFI(GPT+ESP) 双方案");
        sb.AppendLine("rem ============================================================");
        sb.AppendLine("setlocal enabledelayedexpansion");
        sb.AppendLine("");
        sb.AppendLine("rem ---- 0) 从隐藏窗口迁移到可见窗口 ----");
        sb.AppendLine("rem  钩子由 pecmd.ini 以 EXEC -hide 调用，不迁移到可见窗口用户看不到任何提示。");
        sb.AppendLine("rem  不能写 cmd /k \"\"%~f0\"\"：cmd 剥引号后误判为输出重定向而弹交互框。");
        sb.AppendLine("if defined ISOSPLIT_VISIBLE goto :visible");
        sb.AppendLine("set \"ISOSPLIT_VISIBLE=1\"");
        sb.AppendLine("copy /y \"%~f0\" \"%SystemRoot%\\_isosplit.cmd\" >nul 2>&1");
        sb.AppendLine("if exist \"%SystemRoot%\\_isosplit.cmd\" start \"ISO Splitter - 安装\" \"%SystemRoot%\\_isosplit.cmd\"");
        sb.AppendLine("goto :eof");
        sb.AppendLine("");
        sb.AppendLine(":visible");
        sb.AppendLine("title ISO Splitter - 正在安装");
        sb.AppendLine("set \"LOG=X:\\Users\\Auto.log\"");
        sb.AppendLine("echo ==== ISO Splitter 安装开始 ==== > \"%LOG%\"");
        sb.AppendLine("");
        sb.AppendLine("rem ---- 1) 定位 disc1 ----");
        sb.AppendLine("rem  脚本已复制到 X:，%~d0 指向 RAM 盘而非光驱，必须遍历盘符。");
        sb.AppendLine("set \"DISC=\"");
        sb.AppendLine("for %%d in (D E F G H I J K L M N O P Q R S T U V W Y Z) do if not defined DISC if exist \"%%d:\\sources\\install.swm\" set \"DISC=%%d:\"");
        sb.AppendLine("echo [1] disc1 = !DISC! >> \"%LOG%\"");
        sb.AppendLine("if not defined DISC goto :no_disc");
        sb.AppendLine("");
        sb.AppendLine("rem ---- 2) 识别固件类型：PEFirmwareType 1=BIOS 2=UEFI ----");
        sb.AppendLine("set \"FW=BIOS\"");
        sb.AppendLine("for /f \"tokens=3\" %%a in ('reg query \"HKLM\\SYSTEM\\CurrentControlSet\\Control\" /v PEFirmwareType 2^>nul') do set \"FWTYPE=%%a\"");
        sb.AppendLine("if defined FWTYPE if \"!FWTYPE!\"==\"0x2\" set \"FW=UEFI\"");
        sb.AppendLine("echo [2] 固件 = !FW! >> \"%LOG%\"");
        sb.AppendLine("");
        sb.AppendLine("rem ---- 3) 分区（按固件类型分派，两者不可混用）----");
        sb.AppendLine("rem      BIOS → MBR + 500MB 活动主分区 S: + 剩余主分区 W:");
        sb.AppendLine("rem      UEFI → GPT + 300MB ESP(FAT32) S: + 16MB MSR + 主分区 W:");
        sb.AppendLine("echo [3] 分区中 >> \"%LOG%\"");
        sb.AppendLine("echo select disk 0 > \"%TEMP%\\dp.txt\"");
        sb.AppendLine("echo clean >> \"%TEMP%\\dp.txt\"");
        sb.AppendLine("if \"!FW!\"==\"UEFI\" goto :dp_uefi");
        sb.AppendLine("echo create partition primary size=500 >> \"%TEMP%\\dp.txt\"");
        sb.AppendLine("echo active >> \"%TEMP%\\dp.txt\"");
        sb.AppendLine("echo format quick fs=ntfs label=System >> \"%TEMP%\\dp.txt\"");
        sb.AppendLine("echo assign letter=S >> \"%TEMP%\\dp.txt\"");
        sb.AppendLine("echo create partition primary >> \"%TEMP%\\dp.txt\"");
        sb.AppendLine("echo format quick fs=ntfs label=Windows >> \"%TEMP%\\dp.txt\"");
        sb.AppendLine("echo assign letter=W >> \"%TEMP%\\dp.txt\"");
        sb.AppendLine("echo exit >> \"%TEMP%\\dp.txt\"");
        sb.AppendLine("goto :dp_run");
        sb.AppendLine(":dp_uefi");
        sb.AppendLine("echo convert gpt >> \"%TEMP%\\dp.txt\"");
        sb.AppendLine("echo create partition efi size=300 >> \"%TEMP%\\dp.txt\"");
        sb.AppendLine("echo format quick fs=fat32 label=System >> \"%TEMP%\\dp.txt\"");
        sb.AppendLine("echo assign letter=S >> \"%TEMP%\\dp.txt\"");
        sb.AppendLine("echo create partition msr size=16 >> \"%TEMP%\\dp.txt\"");
        sb.AppendLine("echo create partition primary >> \"%TEMP%\\dp.txt\"");
        sb.AppendLine("echo format quick fs=ntfs label=Windows >> \"%TEMP%\\dp.txt\"");
        sb.AppendLine("echo assign letter=W >> \"%TEMP%\\dp.txt\"");
        sb.AppendLine("echo exit >> \"%TEMP%\\dp.txt\"");
        sb.AppendLine(":dp_run");
        sb.AppendLine("\"%SystemRoot%\\System32\\diskpart.exe\" /s \"%TEMP%\\dp.txt\" >> \"%LOG%\" 2>&1");
        sb.AppendLine("echo [3b] diskpart err=!errorlevel! >> \"%LOG%\"");
        sb.AppendLine("if not exist \"W:\\\" goto :part_fail");
        sb.AppendLine("if not exist \"S:\\\" goto :part_fail");
        sb.AppendLine("echo [3c] 分区完成 >> \"%LOG%\"");
        sb.AppendLine("");

        if (single)
        {
            sb.AppendLine("rem ---- 4) 单盘模式：分卷已全部在同目录，无需换盘 ----");
            sb.AppendLine("set \"WORK=!DISC!\\sources\"");
            sb.AppendLine("echo [4] 单盘模式，工作目录 = !WORK! >> \"%LOG%\"");
        }
        else
        {
            sb.AppendLine("rem ---- 4) 逐盘换盘，把分卷收到 W:\\_swm ----");
            sb.AppendLine("rem  分卷必须同目录 DISM 才能识别同一组 SWM；收到 W: 而非 X:（内存盘放不下）。");
            sb.AppendLine("set \"WORK=W:\\_swm\"");
            sb.AppendLine("if not exist \"!WORK!\" md \"!WORK!\"");
            sb.AppendLine("copy /y \"!DISC!\\sources\\install.swm\" \"!WORK!\\install.swm\" >nul 2>&1");
            sb.AppendLine("if not exist \"!WORK!\\install.swm\" goto :copy_fail");
            sb.AppendLine("echo [4a] install.swm 已收入（来自 !DISC!）>> \"%LOG%\"");
            sb.AppendLine("");
            sb.AppendLine("set /a n=2");
            sb.AppendLine(":more");
            sb.AppendLine("set \"NEXT=\"");
            sb.AppendLine("for %%d in (D E F G H I J K L M N O P Q R S T U V W Y Z) do if not defined NEXT if exist \"%%d:\\sources\\install!n!.swm\" set \"NEXT=%%d:\"");
            sb.AppendLine("if not defined NEXT goto :collected");
            sb.AppendLine("copy /y \"!NEXT!\\sources\\install!n!.swm\" \"!WORK!\\install!n!.swm\" >nul 2>&1");
            sb.AppendLine("echo [4b] install!n!.swm 已收入（来自 !NEXT!）>> \"%LOG%\"");
            sb.AppendLine("set /a n+=1");
            sb.AppendLine("goto :more");
            sb.AppendLine(":collected");
            sb.AppendLine("echo [4c] 共收齐 !n! 张盘的分卷 >> \"%LOG%\"");
        }

        sb.AppendLine("");
        sb.AppendLine("rem ---- 5) DISM 应用全部 SWM 分卷 ----");
        sb.AppendLine("rem  必须收齐所有分卷。缺任一分卷会报 1812，装出的系统缺注册表(0xc000000f)。");
        sb.AppendLine("echo [5] DISM 应用中（可能 10-30 分钟）... >> \"%LOG%\"");
        sb.AppendLine("pushd \"!WORK!\"");
        sb.AppendLine($"\"%SystemRoot%\\System32\\Dism.exe\" /Apply-Image /ImageFile:install.swm /SWMFile:install*.swm /ApplyDir:W:\\ /Index:{imageIndex} >> \"%LOG%\" 2>&1");
        sb.AppendLine("set \"DISMERR=!errorlevel!\"");
        sb.AppendLine("popd");
        sb.AppendLine("echo [5b] DISM err=!DISMERR! >> \"%LOG%\"");
        sb.AppendLine("if not \"!DISMERR!\"==\"0\" goto :dism_fail");
        sb.AppendLine("");
        sb.AppendLine("rem ---- 6) 写引导（按固件分派）----");
        sb.AppendLine("rem  BIOS: bcdboot /f BIOS 写 BCD+bootmgr 到活动主分区，再 bootsect 写 MBR。");
        sb.AppendLine("rem        漏 bootsect → Operating System not found。");
        sb.AppendLine("rem  UEFI: bcdboot /f UEFI 写 bootmgfw.efi 到 ESP，无需 bootsect/active。");
        sb.AppendLine("echo [6] 写引导 >> \"%LOG%\"");
        sb.AppendLine("if \"!FW!\"==\"UEFI\" goto :boot_uefi");
        sb.AppendLine("\"%SystemRoot%\\System32\\bcdboot.exe\" W:\\Windows /s S: /f BIOS /l zh-cn >> \"%LOG%\" 2>&1");
        sb.AppendLine("echo [6a] bcdboot BIOS err=!errorlevel! >> \"%LOG%\"");
        sb.AppendLine("\"%SystemRoot%\\System32\\bootsect.exe\" /nt60 S: /mbr /force >> \"%LOG%\" 2>&1");
        sb.AppendLine("echo [6b] bootsect err=!errorlevel! >> \"%LOG%\"");
        sb.AppendLine("echo select disk 0 > \"%TEMP%\\act.txt\"");
        sb.AppendLine("echo select partition 1 >> \"%TEMP%\\act.txt\"");
        sb.AppendLine("echo active >> \"%TEMP%\\act.txt\"");
        sb.AppendLine("echo exit >> \"%TEMP%\\act.txt\"");
        sb.AppendLine("\"%SystemRoot%\\System32\\diskpart.exe\" /s \"%TEMP%\\act.txt\" >> \"%LOG%\" 2>&1");
        sb.AppendLine("echo [6c] active err=!errorlevel! >> \"%LOG%\"");
        sb.AppendLine("goto :verify");
        sb.AppendLine(":boot_uefi");
        sb.AppendLine("\"%SystemRoot%\\System32\\bcdboot.exe\" W:\\Windows /s S: /f UEFI /l zh-cn >> \"%LOG%\" 2>&1");
        sb.AppendLine("echo [6d] bcdboot UEFI err=!errorlevel! >> \"%LOG%\"");
        sb.AppendLine("");
        sb.AppendLine(":verify");
        sb.AppendLine("rem ---- 7) 清理临时分卷与自检 ----");

        if (!single)
        {
            sb.AppendLine("rd /s /q \"W:\\_swm\" >nul 2>&1");
            sb.AppendLine("echo [7a] 已清理 W:\\_swm >> \"%LOG%\"");
        }

        sb.AppendLine("echo [7] 自检: >> \"%LOG%\"");
        sb.AppendLine("if exist \"W:\\Windows\\System32\\ntoskrnl.exe\" (echo   ntoskrnl OK >> \"%LOG%\") else (echo   ntoskrnl MISSING >> \"%LOG%\")");
        sb.AppendLine("if exist \"W:\\Windows\\System32\\config\\SYSTEM\" (echo   registry SYSTEM OK >> \"%LOG%\") else (echo   registry SYSTEM MISSING >> \"%LOG%\")");
        sb.AppendLine("if exist \"W:\\Windows\\System32\\winload.exe\" (echo   winload BIOS OK >> \"%LOG%\") else (echo   winload.exe 无 >> \"%LOG%\")");
        sb.AppendLine("if exist \"W:\\Windows\\System32\\winload.efi\" (echo   winload UEFI OK >> \"%LOG%\") else (echo   winload.efi 无 >> \"%LOG%\")");
        sb.AppendLine("if \"!FW!\"==\"UEFI\" (");
        sb.AppendLine("  if exist \"S:\\EFI\\Microsoft\\Boot\\bootmgfw.efi\" (echo   bootmgfw.efi OK >> \"%LOG%\") else (echo   bootmgfw.efi MISSING >> \"%LOG%\")");
        sb.AppendLine(") else (");
        sb.AppendLine("  if exist \"S:\\bootmgr\" (echo   bootmgr OK >> \"%LOG%\") else (echo   bootmgr MISSING >> \"%LOG%\")");
        sb.AppendLine("  if exist \"S:\\Boot\\BCD\" (echo   BCD OK >> \"%LOG%\") else (echo   BCD MISSING >> \"%LOG%\")");
        sb.AppendLine(")");
        sb.AppendLine("");
        sb.AppendLine("echo ==== 安装完成 ==== >> \"%LOG%\"");
        sb.AppendLine("cls");
        sb.AppendLine("type \"%LOG%\"");
        sb.AppendLine("echo.");
        sb.AppendLine("echo ============================================================");
        sb.AppendLine("echo   安装完成，即将重启进入系统。");
        sb.AppendLine("echo   请取出光盘，避免再次从光盘启动。");
        sb.AppendLine("echo   日志：%LOG%");
        sb.AppendLine("echo ============================================================");
        sb.AppendLine("pause");
        sb.AppendLine("wpeutil reboot");
        sb.AppendLine("goto :eof");
        sb.AppendLine("");
        sb.AppendLine(":no_disc");
        sb.AppendLine("echo [ERR] 未找到 sources\\install.swm >> \"%LOG%\"");
        sb.AppendLine("echo.");
        sb.AppendLine("echo   !! 未找到 disc1（sources\\install.swm）!!");
        sb.AppendLine("echo   请确认光盘已放入。日志：%LOG%");
        sb.AppendLine("pause");
        sb.AppendLine("goto :eof");
        sb.AppendLine("");
        sb.AppendLine(":part_fail");
        sb.AppendLine("echo [ERR] 分区失败 >> \"%LOG%\"");
        sb.AppendLine("echo.");
        sb.AppendLine("echo   !! 分区失败，详见 %LOG% !!");
        sb.AppendLine("pause");
        sb.AppendLine("goto :eof");
        sb.AppendLine("");
        sb.AppendLine(":copy_fail");
        sb.AppendLine("echo [ERR] 复制分卷失败 >> \"%LOG%\"");
        sb.AppendLine("echo.");
        sb.AppendLine("echo   !! 复制分卷到 W:\\_swm 失败，请检查磁盘空间 !!");
        sb.AppendLine("pause");
        sb.AppendLine("goto :eof");
        sb.AppendLine("");
        sb.AppendLine(":dism_fail");
        sb.AppendLine("echo [ERR] DISM 应用失败 >> %LOG%");
        sb.AppendLine("echo.");
        sb.AppendLine("echo   !! 镜像应用失败（错误码 !DISMERR!）!!");
        sb.AppendLine("echo   常见原因：分卷未收齐、光盘读取错误、目标盘空间不足。");
        sb.AppendLine("echo   详见 %LOG%");
        sb.AppendLine("pause");
        sb.AppendLine("goto :eof");

        return sb.ToString();
    }

    private static string BuildConfig()
    {
        var sb = new StringBuilder();
        sb.AppendLine("; 由 ISO Splitter 生成");
        sb.AppendLine("; 不要开启 [自动重装系统]：本工具的安装流程由 Hooks 接管。");
        sb.AppendLine("[系统]");
        sb.AppendLine("计算机名称=ISOSPLITTER");
        sb.AppendLine("默认音量=80");
        sb.AppendLine("");
        sb.AppendLine("[应用程序]");
        sb.AppendLine("自动理顺盘符=0");
        sb.AppendLine("桌面显示硬件信息=0");
        sb.AppendLine("");
        sb.AppendLine("[自动重装系统]");
        sb.AppendLine("开关=0");
        sb.AppendLine("");
        return sb.ToString();
    }
}