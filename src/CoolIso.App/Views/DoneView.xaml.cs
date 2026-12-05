using System;
using CoolIso.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CoolIso.App.Views;

public sealed partial class DoneView : UserControl
{
    public MainViewModel Vm { get; }

    public DoneView(MainViewModel vm)
    {
        Vm = vm;
        InitializeComponent();
    }

    private void OnOpenOutput(object sender, RoutedEventArgs e) => Shell.OpenFolder(Vm.OutputDir);

    private void OnAgain(object sender, RoutedEventArgs e) => Vm.ResetToIdle();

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
                    "5. 分卷收齐后，脚本会自动执行 setup /InstallFrom 开始安装。"
            }
        };

        await dialog.ShowAsync();
    }
}
