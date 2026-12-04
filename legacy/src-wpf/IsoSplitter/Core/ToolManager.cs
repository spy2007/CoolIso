using System.IO;

namespace IsoSplitter.Core;

/// <summary>
/// 外部工具定位。解析顺序（高→低）：随程序分发 tools\ 目录 → PATH。
///
/// 系统自带的 DISM 与 PowerShell 直接给出固定路径，无需查找；
/// 可启动 ISO 由自研 <see cref="Iso.Iso9660Writer"/> 生成，因此**不需要** oscdimg /
/// xorriso / mkisofs 等第三方工具（PDR §D7 零额外安装、§R3 已消解）。
/// 唯一可能缺失的外部工具是解密官方 install.esd 所需的 wimlib（PDR §R2）。
/// </summary>
public sealed class ToolManager
{
    private static readonly string[] CandidateDirs =
    [
        // 随应用分发（自包含单文件发布时与 exe 同级 tools\ 目录）
        Path.Combine(AppContext.BaseDirectory, "tools"),
        Path.Combine(AppContext.BaseDirectory, "tools", "win-x64"),
    ];

    /// <summary>系统自带 DISM（C:\Windows\System32\Dism.exe）。</summary>
    public string Dism =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "Dism.exe");

    /// <summary>系统自带 Windows PowerShell（用于 Mount-DiskImage）。</summary>
    public string PowerShell =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
                     "WindowsPowerShell", "v1.0", "powershell.exe");

    /// <summary>
    /// WIM/ESD 处理增强：解密微软官方加密 install.esd 所必需（DISM 无法直接导出加密 ESD）。
    /// 缺失时源镜像为 install.wim 的流程不受影响；为 install.esd 时会给出明确指引。
    /// </summary>
    public string? Wimlib => Find("wimlib-imagex.exe") ?? Find("imagex.exe");

    public bool HasWimlib => Wimlib is not null;

    /// <summary>源镜像为加密 ESD 但缺少 wimlib 时返回缺失说明；否则返回 null。</summary>
    public string? GetMissingEsdTool(bool sourceIsEsd) =>
        sourceIsEsd && !HasWimlib
            ? "源镜像为官方加密 install.esd，解密导出需要 wimlib-imagex。" +
              "请把 wimlib-imagex.exe 放到程序目录下的 tools\\ 文件夹（见《PDR.md》R2）。"
            : null;

    private static string? Find(string exeName)
    {
        foreach (var dir in CandidateDirs)
        {
            var full = Path.Combine(dir, exeName);
            if (File.Exists(full)) return full;
        }

        var fromPath = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in fromPath.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var full = Path.Combine(dir.Trim(), exeName);
                if (File.Exists(full)) return full;
            }
            catch { /* PATH 里的非法片段直接跳过 */ }
        }
        return null;
    }
}
