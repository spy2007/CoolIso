using System;
using System.ComponentModel;
using System.Threading.Tasks;
using CoolIso.App.Models;
using CoolIso.App.ViewModels;
using CoolIso.App.Views;
using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.UI;

namespace CoolIso.App;

public sealed partial class MainWindow : Window
{
    private readonly MainViewModel _vm = new();

    private IdleView? _idle;
    private RunningView? _running;
    private DoneView? _done;
    private FailedView? _failed;

    public MainWindow()
    {
        InitializeComponent();

        Title = "CoolIso";
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleBar);

        TryApplyMica();
        ConfigureWindow();

        // 把 UI 线程调度器交给 ViewModel：后台事件必须封送回来才能改绑定状态
        _vm.AttachUi(DispatcherQueue);

        _vm.PropertyChanged += OnVmChanged;
        ShowPhase(_vm.Phase);
    }

    /// <summary>供 --demo 使用：应用演示数据后再切一次视图。</summary>
    internal void ApplyDemo(string state)
    {
        DemoData.Apply(_vm, state);
        ShowPhase(_vm.Phase);
    }

    /// <summary>供 --probe 使用：用真实 ISO 走一遍镜像识别。</summary>
    internal void ApplyProbe(string isoPath)
    {
        _vm.SetSource(isoPath);
        ShowPhase(_vm.Phase);
    }

    /// <summary>供 --output 使用：恢复用户选定的输出目录（提权重启后）。</summary>
    internal void ApplyOutput(string outputDir)
    {
        _vm.OutputDir = outputDir;
    }

    /// <summary>供 --autostart 使用：模拟用户点「开始拆分」，包含提权判断。</summary>
    internal async Task AutoStartAsync()
    {
        try
        {
            Diagnostics.Trace($"AutoStart: CanStart={_vm.CanStart} phase={_vm.Phase} " +
                              $"elevated={Services.Privilege.IsElevated()} " +
                              $"isoValid={_vm.IsoValid} uncertain={_vm.IsoUncertain} " +
                              $"output='{_vm.OutputDir}'");

            if (!_vm.CanStart)
            {
                Diagnostics.Trace("AutoStart: 跳过（CanStart=false）");
                return;
            }

            // 与 IdleView.OnStart 保持一致：非管理员时走提权重启
            if (!Services.Privilege.IsElevated())
            {
                Diagnostics.Trace("AutoStart: 非管理员，尝试提权重启");
                if (Services.Privilege.RelaunchElevated(_vm.SourceIso, _vm.OutputDir))
                    Application.Current.Exit();
                else
                    Diagnostics.Trace("AutoStart: 用户拒绝了提权");
                return;
            }

            await _vm.StartAsync();
            Diagnostics.Trace($"AutoStart: 结束 phase={_vm.Phase}");
        }
        catch (Exception ex)
        {
            Diagnostics.Trace("AutoStart 异常: " + ex);
            throw;
        }
    }

    private void ConfigureWindow()
    {
        var appWindow = AppWindow;
        if (appWindow is null) return;

        appWindow.Resize(new SizeInt32(1180, 720));

        // 标题栏按钮交给系统绘制（保留 Snap Layouts 与无障碍），
        // 只把配色改成与设计稿一致：透明底、悬停淡灰、关闭悬停红。
        ApplyTitleBarColors();

        // 跟随系统深浅色切换
        RootGrid.ActualThemeChanged += (_, _) =>
        {
            ApplyTitleBarColors();
            _vm.RefreshThemeColors();
        };

        // 限制最小尺寸，避免窄窗口下双栏布局挤压
        if (appWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = 900;
            presenter.PreferredMinimumHeight = 560;
        }
    }

    private void ApplyTitleBarColors()
    {
        if (AppWindow?.TitleBar is not { } tb) return;

        bool dark = RootGrid.ActualTheme == ElementTheme.Dark;

        Color fg = dark ? Colors.White : Colors.Black;
        Color fgInactive = Color.FromArgb(255, 128, 128, 128);
        Color hoverBg = dark
            ? Color.FromArgb(255, 58, 58, 58)
            : Color.FromArgb(255, 234, 234, 234);
        Color pressedBg = dark
            ? Color.FromArgb(255, 80, 80, 80)
            : Color.FromArgb(255, 214, 214, 214);

        // AppWindowTitleBar 只提供通用按钮配色；关闭按钮的红色悬停由系统保证。
        tb.ButtonBackgroundColor = Colors.Transparent;
        tb.ButtonInactiveBackgroundColor = Colors.Transparent;
        tb.ButtonForegroundColor = fg;
        tb.ButtonInactiveForegroundColor = fgInactive;
        tb.ButtonHoverBackgroundColor = hoverBg;
        tb.ButtonHoverForegroundColor = fg;
        tb.ButtonPressedBackgroundColor = pressedBg;
        tb.ButtonPressedForegroundColor = fg;
    }

    private void TryApplyMica()
    {
        try
        {
            if (MicaController.IsSupported())
            {
                SystemBackdrop = new MicaBackdrop { Kind = MicaKind.BaseAlt };
            }
            else if (DesktopAcrylicController.IsSupported())
            {
                SystemBackdrop = new DesktopAcrylicBackdrop();
            }
        }
        catch (Exception)
        {
            // 旧系统或不支持合成时保持纯色背景
        }
    }

    // ───────────────────────── 视图切换 ─────────────────────────

    private void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.Phase))
            ShowPhase(_vm.Phase);
    }

    private void ShowPhase(AppPhase phase)
    {
        ViewHost.Content = phase switch
        {
            AppPhase.Running => _running ??= new RunningView(_vm),
            AppPhase.Completed => _done ??= new DoneView(_vm),
            AppPhase.Failed => _failed ??= new FailedView(_vm),
            _ => _idle ??= new IdleView(_vm)
        };

        TitleText.Text = phase switch
        {
            AppPhase.Running => "CoolIso · 正在拆分",
            AppPhase.Completed => "CoolIso · 拆分完成",
            AppPhase.Failed => "CoolIso · 拆分失败",
            _ => "CoolIso"
        };
    }
}
