using System;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;

namespace CoolIso.App;

public partial class App : Application
{
    private Window? _window;

    /// <summary>当前主窗口。文件选择器需要 HWND，故保留静态引用。</summary>
    public static MainWindow MainWindow { get; private set; } = null!;

    public App()
    {
        // 必须在 InitializeComponent 之前设定，才能影响主题字典解析
        var forced = DemoData.ParseTheme(Environment.GetCommandLineArgs());
        if (forced is ApplicationTheme t)
            RequestedTheme = t;

        // 兜底：UI 线程上任何未捕获异常都会直接终止进程（表现为「闪退」，
        // 用户看不到任何提示）。这里先记录再抑制，至少留下可查的日志。
        UnhandledException += OnUnhandledException;

        // 后台线程上的未观察异常同样会杀进程
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            CrashLog.Write("AppDomain 未处理异常", e.ExceptionObject as Exception);

        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            CrashLog.Write("未观察的 Task 异常", e.Exception);
            e.SetObserved();
        };

        InitializeComponent();
    }

    private void OnUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        CrashLog.Write("UI 线程未处理异常", e.Exception);

        // 标记为已处理，避免进程被直接杀掉。
        // 界面可能处于不一致状态，但用户能继续操作或正常退出，且日志已落盘。
        e.Handled = true;
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var window = new MainWindow();
        MainWindow = window;
        _window = window;
        window.Activate();

        // 开发/截图用：--demo=running|done|failed 直接进入对应状态
        string? demo = DemoData.ParseState(Environment.GetCommandLineArgs());
        if (demo is not null)
            window.ApplyDemo(demo);

        // 开发/验证用：--probe=<iso> 用真实镜像走一遍识别
        string? probe = DemoData.ParseProbe(Environment.GetCommandLineArgs());
        if (probe is not null)
            window.ApplyProbe(probe);

        // 提权后恢复用户此前选定的输出目录
        string? output = DemoData.ParseOutput(Environment.GetCommandLineArgs());
        if (output is not null)
            window.ApplyOutput(output);

        // 回归/提权后自动续跑：--autostart 立刻开始构建
        if (DemoData.ParseAutoStart(Environment.GetCommandLineArgs()))
        {
            _ = window.AutoStartAsync().ContinueWith(
                t =>
                {
                    if (t.IsFaulted)
                        CrashLog.Write("--autostart 失败", t.Exception?.GetBaseException());
                },
                TaskScheduler.Default);
        }
    }
}
