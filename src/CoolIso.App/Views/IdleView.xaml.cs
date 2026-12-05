using System;
using System.Threading.Tasks;
using CoolIso.App.Services;
using CoolIso.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;

namespace CoolIso.App.Views;

public sealed partial class IdleView : UserControl
{
    public MainViewModel Vm { get; }

    public IdleView(MainViewModel vm)
    {
        Vm = vm;
        InitializeComponent();
        Loaded += OnLoaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        AdminBar.Visibility = Privilege.IsElevated() ? Visibility.Collapsed : Visibility.Visible;
    }

    // ───────────────────────── 选择文件 ─────────────────────────

    private async void OnBrowseIso(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker();
        picker.ViewMode = PickerViewMode.List;
        picker.SuggestedStartLocation = PickerLocationId.Downloads;
        picker.FileTypeFilter.Add(".iso");

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

        var file = await picker.PickSingleFileAsync();
        if (file is null) return;

        Vm.SetSource(file.Path);
    }

    private async void OnBrowseOutput(object sender, RoutedEventArgs e)
    {
        var picker = new FolderPicker();
        picker.SuggestedStartLocation = PickerLocationId.ComputerFolder;
        picker.FileTypeFilter.Add("*");

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

        var folder = await picker.PickSingleFolderAsync();
        if (folder is null) return;

        Vm.OutputDir = folder.Path;
    }

    // ───────────────────────── 参数 ─────────────────────────

    private void OnDiscSizeChecked(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton rb || rb.Tag is not string tag) return;

        if (tag == "custom")
        {
            Vm.DiscSizePreset = 2;
            return;
        }

        if (double.TryParse(tag, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out double gib))
        {
            Vm.DiscSizePreset = gib > 4.2 ? 1 : 0;
            Vm.DiscSizeGiB = gib;
        }
    }

    // ───────────────────────── 动作 ─────────────────────────

    private async void OnStart(object sender, RoutedEventArgs e)
    {
        if (!Vm.CanStart) return;

        if (!Privilege.IsElevated())
        {
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                Title = "需要管理员权限",
                Content = "挂载 ISO 与调用 DISM 都需要管理员权限。要现在以管理员身份重启吗？",
                PrimaryButtonText = "重启并提权",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Primary
            };

            if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            {
                if (Privilege.RelaunchElevated(Vm.SourceIso, Vm.OutputDir))
                    Application.Current.Exit();
            }
            return;
        }

        await Vm.StartAsync();
    }

    private void OnRelaunchElevated(object sender, RoutedEventArgs e)
    {
        if (Privilege.RelaunchElevated(Vm.SourceIso, Vm.OutputDir))
            Application.Current.Exit();
    }

    private async void OnShowHelp(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "装系统时怎么换盘",
            CloseButtonText = "知道了",
            Content = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                Text =
                    "1. 把 disc1–discN 刻录成 DVD。\n\n" +
                    "2. 用 disc1 启动，进入 Windows 安装程序的语言选择页。\n\n" +
                    "3. 按 Shift+F10 打开命令行，运行光盘根目录的「收集分卷.cmd」。\n\n" +
                    "4. 按提示逐张换盘，每张放好后按 R 继续扫描。\n\n" +
                    "5. 分卷收齐后，脚本会自动执行 setup /InstallFrom 开始安装。\n\n" +
                    "注意：Win10/11 的安装程序不会提示换盘，所以必须先收集再安装。"
            }
        };

        await dialog.ShowAsync();
    }
}
