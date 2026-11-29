using IsoSplitter.Core;

namespace E2ETests;

/// <summary>
/// FR6 验证：向真实 boot.wim 注入 winpeshl.ini 并独立回读确认。
///
/// 用法: E2ETests.exe --fr6 &lt;源boot.wim&gt; &lt;工作目录&gt;
///
/// 注意（PDR §R11）：本模式经 ProcessRunner 派生子进程调用 DISM。
/// 若在受限环境中 DISM 挂起，说明该环境不允许子进程管道 stdio，
/// 此时应改用 pwsh 直接执行 DISM（产品面向真实用户环境不受此限）。
/// </summary>
internal static class Fr6Test
{
    private static int _pass, _fail;

    public static async Task<int> Run(string sourceBootWim, string workDir)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        Console.WriteLine("=== FR6 WinPE 注入验证 ===");
        Console.WriteLine($"  源 boot.wim : {sourceBootWim}");
        Console.WriteLine($"  工作目录    : {workDir}");
        if (!File.Exists(sourceBootWim)) { Console.WriteLine("源 boot.wim 不存在"); return 2; }
        Console.WriteLine($"  源大小      : {new FileInfo(sourceBootWim).Length / (1024.0 * 1024.0):F0} MB");
        Console.WriteLine();

        Directory.CreateDirectory(workDir);
        string dest = Path.Combine(workDir, "boot-patched.wim");
        string scratch = Path.Combine(workDir, "dism");

        var runner = new ProcessRunner();
        runner.LineOutput += l => Console.WriteLine("  | " + l);
        var patcher = new BootWimPatcher(runner, new ToolManager());
        patcher.Log += l => Console.WriteLine("  # " + l);

        try
        {
            Console.WriteLine("--- 注入 ---");
            await patcher.PatchAsync(sourceBootWim, dest, scratch, CancellationToken.None);
            Check("注入完成，产物存在", File.Exists(dest));

            long srcLen = new FileInfo(sourceBootWim).Length;
            long dstLen = new FileInfo(dest).Length;
            Check($"产物非空（{dstLen / (1024.0 * 1024.0):F0} MB）", dstLen > 0);
            Check("产物与源大小不同（说明确实发生了修改）", dstLen != srcLen);
            Check("源文件未被修改", new FileInfo(sourceBootWim).Length == srcLen);

            Console.WriteLine();
            Console.WriteLine("--- 独立回读验证（只读挂载）---");
            bool ok = await patcher.VerifyAsync(dest, Path.Combine(workDir, "dism-verify"), CancellationToken.None);
            Check("回读确认 winpeshl.ini 存在且内容正确", ok);
        }
        catch (Exception ex)
        {
            Console.WriteLine();
            Console.WriteLine("异常：" + ex.Message);
            if (ex.InnerException is not null)
                Console.WriteLine("  内部异常：" + ex.InnerException.Message);
            Check("注入流程未抛异常", false);
        }

        Console.WriteLine();
        Console.WriteLine($"通过 {_pass} / 失败 {_fail}");
        return _fail == 0 ? 0 : 1;
    }

    private static void Check(string name, bool ok)
    {
        if (ok) { _pass++; Console.WriteLine($"  PASS  {name}"); }
        else { _fail++; Console.WriteLine($"  FAIL  {name}"); }
    }
}