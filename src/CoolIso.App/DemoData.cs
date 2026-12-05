using System;
using CoolIso.App.Models;
using CoolIso.App.ViewModels;
using Microsoft.UI.Xaml;

namespace CoolIso.App;

/// <summary>
/// 界面状态演示数据。
///
/// 用途：不跑真实的 12 分钟构建，也能逐态检查布局。
/// 通过命令行 <c>--demo=idle|running|done|failed</c> 触发，仅供开发与截图验证，
/// 正常启动路径完全不经过这里。
/// </summary>
internal static class DemoData
{
    /// <summary>从命令行解析 --demo=xxx；没有则返回 null。</summary>
    public static string? ParseState(string[] args)
    {
        foreach (var a in args)
        {
            const string prefix = "--demo=";
            if (a.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                string v = a.Substring(prefix.Length).Trim().ToLowerInvariant();
                return v.Length == 0 ? "idle" : v;
            }
        }
        return null;
    }

    /// <summary>
    /// 从命令行解析 --probe=<iso路径>：用真实 ISO 走一遍完整的 SetSource 路径，
    /// 便于验证镜像识别文案（不进入构建）。
    /// </summary>
    public static string? ParseProbe(string[] args)
    {
        foreach (var a in args)
        {
            const string prefix = "--probe=";
            if (a.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                string v = a.Substring(prefix.Length).Trim().Trim('"');
                return v.Length == 0 ? null : v;
            }
        }
        return null;
    }

    /// <summary>
    /// 从命令行解析 --autostart：启动后立刻对 --probe 指定的镜像开始构建。
    /// 仅用于自动化回归（模拟用户点「开始拆分」）。
    /// </summary>
    public static bool ParseAutoStart(string[] args)
    {
        foreach (var a in args)
        {
            if (a.Equals("--autostart", StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    /// <summary>
    /// 从命令行解析 --output=：指定输出目录（配合 --probe 在提权后恢复用户的选择）。
    /// </summary>
    public static string? ParseOutput(string[] args)
    {
        foreach (var a in args)
        {
            const string prefix = "--output=";
            if (a.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                string v = a.Substring(prefix.Length).Trim().Trim('"');
                return v.Length == 0 ? null : v;
            }
        }
        return null;
    }

    /// <summary>
    /// 从命令行解析 --theme=light|dark，用于强制主题做浅/深色验证。
    /// 返回 null 表示跟随系统。
    /// </summary>
    public static ApplicationTheme? ParseTheme(string[] args)
    {
        foreach (var a in args)
        {
            const string prefix = "--theme=";
            if (!a.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;

            return a.Substring(prefix.Length).Trim().ToLowerInvariant() switch
            {
                "dark" => ApplicationTheme.Dark,
                "light" => ApplicationTheme.Light,
                _ => null
            };
        }
        return null;
    }

    public static void Apply(MainViewModel vm, string state)
    {
        switch (state)
        {
            case "running": FillRunning(vm); break;
            case "done": FillDone(vm); break;
            case "failed": FillFailed(vm); break;
            default: FillIdle(vm); break;
        }
    }

    // ───────────────────────── 待机 ─────────────────────────

    private static void FillIdle(MainViewModel vm)
    {
        vm.DemoSetSource(@"D:\ISO\Win11_23H2_x64.iso", 5_577_361_920, true, "install.wim",
            "CCCOMA_X64FRE_ZH-CN_DV9");
        vm.OutputDir = @"D:\CoolIso-输出";
        vm.DiscSizeGiB = 4.38;
    }

    // ───────────────────────── 运行 ─────────────────────────

    private static void FillRunning(MainViewModel vm)
    {
        FillIdle(vm);
        vm.DemoPhase(AppPhase.Running, 62, "生成 disc2.iso", "已用 7:12", "剩余约 4:40");

        vm.DemoStage("mount", StageStatus.Done, "挂载为 E:");
        vm.DemoStage("split", StageStatus.Done, "产出 3 个分卷");
        vm.DemoStage("verify", StageStatus.Done, "全部在单盘上限内");
        vm.DemoStage("build", StageStatus.Running, "正在写 disc2.iso");

        vm.DemoDisc(1, "disc1.iso", "install.swm", "完成", 100, 4_617_699_328);
        vm.DemoDisc(2, "disc2.iso", "install2.swm", "写入中", 62, 0);
        vm.DemoDisc(3, "disc3.iso", "install3.swm", "等待", 0, 0);

        vm.DemoLog(new[]
        {
            "[00:42] 挂载 D:\\ISO\\Win11_23H2_x64.iso → E:",
            "[00:44] 卷标 CCCOMA_X64FRE_ZH-CN_DV9 · UDF 1.02",
            "[01:03] 检测 sources\\install.wim · 4.92 GiB · 1 个版本",
            "[01:05] 引导环境（除 install.wim）· 612 MiB",
            "[01:06] 自动分卷：4372 MiB / 卷（盘 4.38 GiB − 环境 − 开销）",
            "[06:18] wimlib 拆分完成：install.swm / install2.swm / install3.swm",
            "[06:19] 生成 disc1.iso …",
            "[06:41] 复制引导环境 1 874 个文件",
            "[07:05] disc1.iso 完成 · 4.30 GiB · EFI 校验和 0x0000",
            "[07:06] 校验 UDF 识别序列 NSR02 … 通过",
            "[07:12] 生成 disc2.iso … 62%",
            "[07:12] 写入 install2.swm（3.9 GiB）",
            "[07:13] IMAPI2 追加 EFI 段头 · LBA 1 986 240",
            "[07:13] 重算 El Torito 校验和 …"
        });
    }

    // ───────────────────────── 完成 ─────────────────────────

    private static void FillDone(MainViewModel vm)
    {
        FillIdle(vm);
        vm.DemoPhase(AppPhase.Completed, 100, "完成", "已用 12:04", "");

        vm.DemoStage("mount", StageStatus.Done, "挂载为 E:");
        vm.DemoStage("split", StageStatus.Done, "产出 3 个分卷");
        vm.DemoStage("verify", StageStatus.Done, "全部在单盘上限内");
        vm.DemoStage("build", StageStatus.Done, "生成 3 张盘");
        vm.DemoStage("finish", StageStatus.Done, "全部完成");

        vm.DemoDisc(1, "disc1.iso", "含引导 + install.swm", "完成", 100, 4_617_699_328);
        vm.DemoDisc(2, "disc2.iso", "含引导 + install2.swm", "完成", 100, 4_187_978_547);
        vm.DemoDisc(3, "disc3.iso", "含引导 + install3.swm", "完成", 100, 1_288_490_189);

        vm.DemoComplete(@"D:\CoolIso-输出", "共生成 3 张可启动镜像，总计 9.40 GiB", "已清理中间文件");
    }

    // ───────────────────────── 失败 ─────────────────────────

    private static void FillFailed(MainViewModel vm)
    {
        FillIdle(vm);
        vm.DemoPhase(AppPhase.Failed, 41, "拆分 install.wim", "已用 3:22", "");

        vm.DemoStage("mount", StageStatus.Done, "挂载为 E:");
        vm.DemoStage("split", StageStatus.Failed, "磁盘空间不足");
        vm.DemoStage("verify", StageStatus.Pending, "");
        vm.DemoStage("build", StageStatus.Pending, "");

        vm.DemoFail(
            "输出磁盘剩余空间不足：需要 5.1 GiB，可用 1.8 GiB（DISM 返回 0x80070070）",
            "0x80070070",
            "第 3 步「拆分 install.wim」中断",
            @"D:\CoolIso-输出",
            "已保留 _work 中间文件");

        vm.DemoLog(new[]
        {
            "[00:41] 挂载 D:\\ISO\\Win11_23H2_x64.iso → E:",
            "[00:43] 卷标 CCCOMA_X64FRE_ZH-CN_DV9 · UDF 1.02",
            "[01:02] 检测 sources\\install.wim · 4.92 GiB · 1 个版本",
            "[01:04] 引导环境（除 install.wim）· 612 MiB",
            "[01:05] 自动分卷：4372 MiB / 卷",
            "[01:06] dism /Split-Image /ImageFile:E:\\sources\\install.wim …",
            "[03:18] 进度 45% · 已写 install.swm 1970 MiB",
            "[03:19] 进度 52% · 已写 install.swm 2277 MiB",
            "[03:21] 错误 0x80070070：磁盘空间不足。",
            "[03:21] 目标卷 D: 可用 1.8 GiB，本卷预计需 5.1 GiB",
            "[03:21] 已保留 _work\\install.swm.partial 供续跑",
            "[03:22] 卸载 E: 完成",
            "[03:22] 退出码 1"
        });
    }
}
