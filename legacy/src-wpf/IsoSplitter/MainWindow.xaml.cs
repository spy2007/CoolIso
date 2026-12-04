using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using Microsoft.Win32;
using IsoSplitter.Core;

namespace IsoSplitter;

public partial class MainWindow : Window
{
    private enum State { Idle, Running, Done, Error }
    private State _state = State.Idle;

    private IsoProbeResult? _probe;
    private CancellationTokenSource? _cts;

    // 阶段行绑定用
    private sealed record StageRow(string Icon, string Name);
    private readonly List<StageRow> _stageRows = new();
    private readonly string[] _stageNames = SplitService.Stages;

    public MainWindow()
    {
        InitializeComponent();
        StageList.ItemsSource = _stageRows;
        if (!IsAdmin()) AdminBar.Visibility = Visibility.Visible;
        ResetToIdle();
    }

    // ─────────────── 权限 ───────────────
    private static bool IsAdmin()
    {
        using var id = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
    }

    private void OnRestartAsAdmin(object sender, RoutedEventArgs e)
    {
        try
        {
            var exe = Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule?.FileName;
            if (exe is null) return;
            Process.Start(new ProcessStartInfo
            {
                FileName = exe,
                UseShellExecute = true,
                Verb = "runas",
            });
            Application.Current.Shutdown();
        }
        catch (Win32Exception) { /* 用户取消 UAC，忽略 */ }
    }

    // ─────────────── 选择镜像 ───────────────
    private void OnBrowseIso(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "Windows 镜像 (*.iso)|*.iso|所有文件 (*.*)|*.*", Title = "选择 Windows 官方镜像" };
        if (dlg.ShowDialog() == true) SetIso(dlg.FileName);
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = _state == State.Idle && e.Data.GetDataPresent(DataFormats.FileDrop)
            ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnIsoDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files)
            SetIso(files[0]);
    }

    private void SetIso(string path)
    {
        TxtIso.Text = path;
        LblIsoInfo.Foreground = (System.Windows.Media.Brush)FindResource("Brush.Secondary");
        LblIsoInfo.Text = "正在读取镜像…";
        UpdateStartEnabled();

        _ = Task.Run(async () =>
        {
            try
            {
                var svc = new SplitService();
                var res = await svc.ProbeAsync(path, CancellationToken.None);
                await Dispatcher.InvokeAsync(() =>
                {
                    _probe = res;
                    if (!res.IsValid)
                    {
                        LblIsoInfo.Foreground = (System.Windows.Media.Brush)FindResource("Brush.Danger");
                        LblIsoInfo.Text = res.ErrorMessage ?? "镜像无效";
                    }
                    else
                    {
                        var eds = res.Editions.Count;
                        LblIsoInfo.Text = $"检测到：{(res.IsEsd ? "install.esd" : "install.wim")} · " +
                            $"{(eds == 0 ? "读取版本中(需管理员)" : eds + " 个版本")} · " +
                            $"{res.WimSizeBytes / (double)SplitService.GiB:F1} GB";
                        if (res.Editions.Count > 0)
                        {
                            CmbEdition.Items.Clear();
                            foreach (var (idx, name) in res.Editions)
                                CmbEdition.Items.Add($"索引 {idx}：{name}");
                            CmbEdition.SelectedIndex = 0;
                            CmbEdition.IsEnabled = res.Editions.Count > 1;
                        }
                    }
                    UpdateStartEnabled();
                });
            }
            catch (Exception ex)
            {
                await Dispatcher.InvokeAsync(() =>
                {
                    _probe = null;
                    LblIsoInfo.Foreground = (System.Windows.Media.Brush)FindResource("Brush.Danger");
                    LblIsoInfo.Text = "读取失败：" + ex.Message;
                    UpdateStartEnabled();
                });
            }
        });
    }

    // ─────────────── 选择输出目录 ───────────────
    private void OnBrowseOut(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "选择输出镜像位置" };
        if (dlg.ShowDialog() == true)
        {
            TxtOut.Text = dlg.FolderName;
            UpdateFreeSpace();
            UpdateStartEnabled();
        }
    }

    private void UpdateFreeSpace()
    {
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(TxtOut.Text) ?? "");
            LblFree.Text = $"磁盘可用空间：{drive.AvailableFreeSpace / (double)SplitService.GiB:F1} GB";
            LblFree.Foreground = (System.Windows.Media.Brush)FindResource("Brush.Secondary");
        }
        catch { LblFree.Text = "磁盘可用空间：—"; }
    }

    // ─────────────── 体积预设 ───────────────
    /// <summary>
    /// 用户可设定的单张盘上限。x 是「盘容量」上限，单层 DVD-R 实际可用约 4.38 GiB。
    /// 注意这与 ISO9660「单文件」4.00 GiB 上限是两件事：后者由 DiscLayoutPlanner
    /// 内部自动约束分卷大小，不需要（也不应该）拿来限制 x。
    /// </summary>
    private const double MaxAllowedGiB = 4.38;
    private const long GiB = 1024L * 1024 * 1024;

    private void OnSizePreset(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        NumMax.IsEnabled = false;
        LblSizeHint.Visibility = Visibility.Collapsed;
        NumMax.Text = RdoDvd.IsChecked == true ? "4.38" : "4.30";
    }

    private void OnSizeCustom(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        NumMax.IsEnabled = true;
        NumMax.Focus();
        NumMax.SelectAll();
    }

    /// <summary>读取并钳制体积上限，返回字节数。超过单层 DVD 容量时钳制并提示。</summary>
    private long MaxDiscBytes()
    {
        var txt = NumMax.Text.Trim().Replace("。", ".");
        double g = double.TryParse(txt, out var v) && v > 0 ? v : MaxAllowedGiB;
        if (g > MaxAllowedGiB)
        {
            g = MaxAllowedGiB;
            NumMax.Text = MaxAllowedGiB.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
            LblSizeHint.Text = $"单张镜像不能超过 {MaxAllowedGiB} GiB（单层 DVD-R 容量），已自动调整。";
            LblSizeHint.Visibility = Visibility.Visible;
        }
        return (long)Math.Floor(g * GiB);
    }

    // ─────────────── 开始 / 取消 ───────────────
    private void UpdateStartEnabled() =>
        BtnStart.IsEnabled = _state is State.Idle or State.Error &&
                             _probe is { IsValid: true } && TxtOut.Text.Length > 0;

    private async void OnStart(object sender, RoutedEventArgs e)
    {
        if (_state == State.Running) { _cts?.Cancel(); return; }

        _cts = new CancellationTokenSource();
        SetState(State.Running);
        BuildStageRows();
        TxtLog.Clear();
        ProgressArea.Visibility = Visibility.Visible;
        ResultArea.Visibility = Visibility.Collapsed;
        LblStatus.Text = "拆分中…";

        var job = new SplitJob();
        job.Log += line => Dispatcher.Invoke(() => AppendLog(line));
        job.StageProgress += (stage, pct) => Dispatcher.Invoke(() => UpdateStage(stage, pct));

        int editionIndex = 1;
        if (CmbEdition.IsEnabled && CmbEdition.SelectedIndex >= 0)
            editionIndex = (CmbEdition.SelectedIndex + 1); // MVP: 索引从 1

        try
        {
            var report = await job.RunAsync(
                new SplitJob.Options(TxtIso.Text, TxtOut.Text, MaxDiscBytes(), editionIndex),
                _cts.Token);

            ShowSuccess(report);
            SetState(State.Done);
        }
        catch (OperationCanceledException)
        {
            LblStatus.Text = "已取消";
            SetState(State.Idle);
        }
        catch (Exception ex)
        {
            AppendLog("! 错误: " + ex.Message);
            LblStatus.Text = "失败";
            ShowError(ex.Message);
            SetState(State.Error);
        }
    }

    private void BuildStageRows()
    {
        _stageRows.Clear();
        foreach (var n in _stageNames)
            _stageRows.Add(new StageRow("○", n));
    }

    private void UpdateStage(int stage, int pct)
    {
        if (stage >= 0 && stage < _stageRows.Count)
            _stageRows[stage] = new StageRow(pct >= 100 ? "✔" : "▶", _stageNames[stage]);
        StageList.Items.Refresh();
        Pbar.Value = Math.Clamp(pct, 0, 100);
        LblPct.Text = $"{pct}%";
    }

    private void AppendLog(string line)
    {
        TxtLog.AppendText(line + Environment.NewLine);
        TxtLog.ScrollToEnd();
    }

    private void ShowSuccess(SplitJob.Report r)
    {
        LblResult.Text = r.SingleDisc
            ? $"✅ 该镜像可容纳于单张盘，已重建为 {r.IsoFiles.Count} 张可启动镜像"
            : $"✅ 拆分完成，共生成 {r.IsoFiles.Count} 张可启动镜像";

        const double MiB = 1024 * 1024;
        var lines = new List<string>();
        for (int i = 0; i < r.IsoFiles.Count; i++)
        {
            string name = r.IsoFiles[i];
            var full = Path.Combine(TxtOut.Text, name);
            string size = File.Exists(full)
                ? $"{new FileInfo(full).Length / MiB:F0} MiB" : "—";
            string role = i == 0 ? (r.SingleDisc ? "可引导" : "第一张：含引导，用它开机") : $"第 {i + 1} 张：数据盘";
            lines.Add($"▸ {name}   {size}   ← {role}");
        }
        ResultList.ItemsSource = lines;
        ResultArea.Visibility = Visibility.Visible;

        if (r.ValidationErrors.Count > 0)
            foreach (var err in r.ValidationErrors) AppendLog("⚠ " + err);
    }

    private void ShowError(string msg)
    {
        LblResult.Text = "❌ 拆分失败";
        ResultList.ItemsSource = new[] { msg };
        ResultArea.Visibility = Visibility.Visible;
    }

    private void SetState(State s)
    {
        _state = s;
        var editable = s is State.Idle or State.Error;
        TxtIso.IsEnabled = editable; TxtOut.IsEnabled = editable;
        RdoDvd.IsEnabled = RdoSafe.IsEnabled = RdoCustom.IsEnabled = editable;
        NumMax.IsEnabled = editable && RdoCustom.IsChecked == true;

        switch (s)
        {
            case State.Running: BtnStart.Content = "取消"; break;
            case State.Done:    BtnStart.Content = "再次拆分"; break;
            case State.Error:   BtnStart.Content = "重试"; break;
            default:            BtnStart.Content = "开始拆分 ▶"; break;
        }
        UpdateStartEnabled();
        if (s == State.Done || s == State.Error) AdminBar.Visibility = Visibility.Collapsed;
    }

    private void ResetToIdle() => SetState(State.Idle);

    // ─────────────── 结果操作 / 帮助 ───────────────
    private void OnOpenOut(object sender, RoutedEventArgs e)
    {
        if (Directory.Exists(TxtOut.Text))
            Process.Start(new ProcessStartInfo("explorer.exe", TxtOut.Text) { UseShellExecute = true });
    }

    private void OnHelpInstall(object sender, RoutedEventArgs e) => ShowHelp();
    private void OnHelpInstall(object sender, MouseButtonEventArgs e) => ShowHelp();

    private void OnAbout(object sender, MouseButtonEventArgs e)
    {
        MessageBox.Show(this,
            "Windows 镜像拆分工具\n\n把装不进单张 DVD 的 Win10/11 官方镜像，拆成多张各自小于设定体积的可启动镜像。\n\n需要管理员权限：挂载镜像与 DISM 操作。",
            "关于", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void ShowHelp()
    {
        MessageBox.Show(this,
            "如何用这些盘装系统：\n\n" +
            "1. 把每张拆分结果刻录到一张 DVD（或做成可启动介质）。\n" +
            "2. 用第 1 张盘开机，进入 WinPE。\n" +
            "3. 安装过程按提示逐张插入后续盘，直到同一个系统安装完成。\n\n" +
            "说明：本工具默认沿用经典安装程序的换盘提示；若目标机器上该提示不出现，" +
            "将使用『逐盘读入分卷后再一次性安装』的等效流程，效果相同。",
            "安装与换盘说明", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_state == State.Running)
        {
            var r = MessageBox.Show(this, "正在拆分，确定取消并退出吗？\n已生成的文件可能需要手动清理。",
                "确认退出", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (r != MessageBoxResult.Yes) { e.Cancel = true; return; }
            _cts?.Cancel();
        }
        base.OnClosing(e);
    }
}
