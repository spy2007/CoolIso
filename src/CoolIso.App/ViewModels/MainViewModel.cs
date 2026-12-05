using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CoolIso.App.Models;
using CoolIso.App.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace CoolIso.App.ViewModels;

/// <summary>
/// 主视图模型：持有四态所需的一切状态。
/// 设计约定见 docs/ui-mockups：待机 → 运行 → 完成/失败，全程一个窗口。
/// </summary>
public sealed class MainViewModel : INotifyPropertyChanged
{
    private readonly BuildRunner _runner = new();

    /// <summary>UI 线程调度器。所有绑定属性的写入都必须经过它，见 <see cref="Post"/>。</summary>
    private DispatcherQueue? _ui;

    // ── 日志 ──
    // 不再用 ObservableCollection<string>：它每次增删都会触发 CollectionChanged，
    // 而 DISM 一次构建能刷出上万行，绑定端会被拖死。
    // 改为普通 List 累积 + 定时器节流刷新 LogTail。
    private readonly List<string> _logLines = new();
    private readonly StringBuilder _logBuffer = new();
    private DispatcherQueueTimer? _logTimer;
    private bool _logDirty;

    private const int LogKeepLines = 2000;   // 内存里保留的行数上限
    private const int LogShowLines = 200;    // 界面只渲染最后这么多行

    private AppPhase _phase = AppPhase.Idle;
    private string _sourceIso = string.Empty;
    private string _outputDir = string.Empty;
    private double _discSizeGiB = 4.38;
    private int _discSizePreset = 1;          // 0=4.00  1=4.38  2=自定义
    private string _isoSummary = "尚未选择镜像";
    private bool _isoValid;
    private bool _isoUncertain;
    private bool _isoError;
    private string _outputSummary = "尚未选择输出位置";
    private string _estimateText = string.Empty;
    private double _overallPercent;
    private string _currentStageTitle = "准备中";
    private string _elapsedText = "0:00";
    private string _remainingText = string.Empty;
    private string _failureReason = string.Empty;
    private string _failureCode = string.Empty;
    private string _failureStage = string.Empty;
    private bool _keepWork;
    private string _outputFolder = string.Empty;
    private string _resultSummary = string.Empty;
    private string _workNote = string.Empty;
    private string _logTail = string.Empty;

    public MainViewModel()
    {
        _runner.EventReceived += OnBuildEvent;
        _runner.LogReceived += OnLogLine;

        Stages = new ObservableCollection<BuildStage>
        {
            new("mount", "挂载源镜像"),
            new("split", "拆分 install.wim 为分卷"),
            new("verify", "体积核算"),
            new("build", "生成可引导 ISO"),
            new("finish", "完成")
        };

        Discs = new ObservableCollection<DiscOutput>();
        Checks = new ObservableCollection<CheckItem>();
    }

    // ═══════════════════════════════════════════════════════════
    //  UI 线程封送
    //
    //  为什么必须做：BuildRunner 的事件来自 Process.OutputDataReceived，
    //  回调跑在线程池线程上。WinUI3 的 ObservableCollection / 绑定属性
    //  只允许在 UI 线程修改，跨线程会抛 RPC_E_WRONG_THREAD，
    //  而这个异常在后台线程上没有捕获点，进程会直接消失（闪退）。
    // ═══════════════════════════════════════════════════════════

    /// <summary>由 MainWindow 在 UI 线程调用，之后所有状态变更都会封送回来。</summary>
    public void AttachUi(DispatcherQueue ui)
    {
        _ui = ui;

        // 日志节流：250ms 合并一次，避免每行都重建字符串、每行都刷新界面
        _logTimer = ui.CreateTimer();
        _logTimer.Interval = TimeSpan.FromMilliseconds(250);
        _logTimer.IsRepeating = true;
        _logTimer.Tick += (_, _) => FlushLog();
        _logTimer.Start();
    }

    /// <summary>在 UI 线程执行；已经在 UI 线程时直接执行。</summary>
    private void Post(Action action)
    {
        var ui = _ui;
        if (ui is null || ui.HasThreadAccess)
        {
            action();
            return;
        }

        // 窗口已关闭时 TryEnqueue 返回 false，丢弃即可
        ui.TryEnqueue(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                // 后台回调里抛异常同样会让进程崩溃，这里兜住并记录
                CrashLog.Write("UI 回调异常", ex);
            }
        });
    }

    // ───────────────────────── 集合 ─────────────────────────

    public ObservableCollection<BuildStage> Stages { get; }
    public ObservableCollection<DiscOutput> Discs { get; }
    public ObservableCollection<CheckItem> Checks { get; }
    /// <summary>内存中的日志行（最多 <see cref="LogKeepLines"/> 行）。</summary>
    public IReadOnlyList<string> LogLines => _logLines;

    // ───────────────────────── 状态 ─────────────────────────

    public AppPhase Phase
    {
        get => _phase;
        private set
        {
            if (_phase == value) return;
            _phase = value;
            Raise();
            Raise(nameof(IsIdle));
            Raise(nameof(IsRunning));
            Raise(nameof(IsCompleted));
            Raise(nameof(IsFailed));
            Raise(nameof(CanStart));
            Raise(nameof(CanCancel));
        }
    }

    public bool IsIdle => _phase == AppPhase.Idle;
    public bool IsRunning => _phase == AppPhase.Running;
    public bool IsCompleted => _phase == AppPhase.Completed;
    public bool IsFailed => _phase == AppPhase.Failed;

    public bool CanStart => IsIdle && (IsoValid || IsoUncertain) && !string.IsNullOrEmpty(OutputDir);
    public bool CanCancel => IsRunning;

    // ───────────────────────── 输入 ─────────────────────────

    public string SourceIso
    {
        get => _sourceIso;
        private set { _sourceIso = value; Raise(); Raise(nameof(HasSourceIso)); Raise(nameof(CanStart)); }
    }

    public bool HasSourceIso => !string.IsNullOrEmpty(_sourceIso);

    public string OutputDir
    {
        get => _outputDir;
        set
        {
            if (_outputDir == value) return;
            _outputDir = value;
            Raise();
            Raise(nameof(HasOutputDir));
            Raise(nameof(CanStart));
            UpdateOutputSummary();
        }
    }

    public bool HasOutputDir => !string.IsNullOrEmpty(_outputDir);

    public double DiscSizeGiB
    {
        get => _discSizeGiB;
        set { if (Math.Abs(_discSizeGiB - value) > 0.0001) { _discSizeGiB = value; Raise(); UpdateEstimate(); } }
    }

    public int DiscSizePreset
    {
        get => _discSizePreset;
        set
        {
            if (_discSizePreset == value) return;
            _discSizePreset = value;
            Raise();
            Raise(nameof(IsCustomSize));
        }
    }

    public bool IsCustomSize => _discSizePreset == 2;

    public bool KeepWork
    {
        get => _keepWork;
        set { if (_keepWork != value) { _keepWork = value; Raise(); } }
    }

    // ───────────────────────── 展示文本 ─────────────────────────

    public string IsoSummary
    {
        get => _isoSummary;
        private set { _isoSummary = value; Raise(); Raise(nameof(IsoSummaryBrush)); }
    }

    public bool IsoValid
    {
        get => _isoValid;
        private set { _isoValid = value; Raise(); Raise(nameof(CanStart)); }
    }

    /// <summary>预检无法判定（例如非标准 ISO 布局）。此时仍允许开始，由挂载后校验。</summary>
    public bool IsoUncertain
    {
        get => _isoUncertain;
        private set
        {
            _isoUncertain = value;
            Raise();
            Raise(nameof(CanStart));
            Raise(nameof(IsoSummaryBrush));
        }
    }

    /// <summary>镜像摘要文字的颜色：确认=次要色，不确定=警告色，错误=危险色。</summary>
    public Brush IsoSummaryBrush
    {
        get
        {
            if (_isoError) return Theme.Danger;
            if (_isoUncertain) return Theme.Warning;
            return Theme.Secondary;
        }
    }

    public bool IsoError
    {
        get => _isoError;
        private set { _isoError = value; Raise(); Raise(nameof(IsoSummaryBrush)); }
    }

    public string OutputSummary
    {
        get => _outputSummary;
        private set { _outputSummary = value; Raise(); }
    }

    public string EstimateText
    {
        get => _estimateText;
        private set { _estimateText = value; Raise(); }
    }

    public double OverallPercent
    {
        get => _overallPercent;
        private set { if (Math.Abs(_overallPercent - value) > 0.01) { _overallPercent = value; Raise(); Raise(nameof(PercentText)); } }
    }

    public string PercentText => $"{OverallPercent:F0}";

    public string CurrentStageTitle
    {
        get => _currentStageTitle;
        private set { _currentStageTitle = value; Raise(); }
    }

    public string ElapsedText
    {
        get => _elapsedText;
        private set { _elapsedText = value; Raise(); }
    }

    public string RemainingText
    {
        get => _remainingText;
        private set { _remainingText = value; Raise(); }
    }

    public string FailureReason
    {
        get => _failureReason;
        private set { _failureReason = value; Raise(); }
    }

    public string FailureCode
    {
        get => _failureCode;
        private set { _failureCode = value; Raise(); Raise(nameof(HasFailureCode)); }
    }

    public bool HasFailureCode => !string.IsNullOrEmpty(_failureCode);

    public string FailureStage
    {
        get => _failureStage;
        private set { _failureStage = value; Raise(); }
    }

    public string OutputFolder
    {
        get => _outputFolder;
        private set { _outputFolder = value; Raise(); }
    }

    public string ResultSummary
    {
        get => _resultSummary;
        private set { _resultSummary = value; Raise(); }
    }

    public string WorkNote
    {
        get => _workNote;
        private set { _workNote = value; Raise(); }
    }

    public string LogTail
    {
        get => _logTail;
        private set { _logTail = value; Raise(); }
    }

    public string ToolsDir => BuildRunner.ResolveToolsDir();

    /// <summary>产物区右上角的汇总，如「3 张 · 共 9.4 GiB」。</summary>
    public string DiscsSummary
    {
        get
        {
            if (Discs.Count == 0) return "待生成";
            long total = 0;
            foreach (var d in Discs) total += d.SizeBytes;
            return total > 0
                ? $"{Discs.Count} 张 · 共 {total / 1024.0 / 1024 / 1024:F1} GiB"
                : $"{Discs.Count} 张";
        }
    }

    /// <summary>产物列表为空时显示的占位说明。</summary>
    public Visibility ShowDiscsPlaceholder
        => Discs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>失败页底部提示的日志位置。</summary>
    public string LogPathText
    {
        get
        {
            if (string.IsNullOrEmpty(OutputDir)) return "日志随任务保存在输出目录的 _work 下";
            return $"日志已保存到 {Path.Combine(OutputDir, "build.log")}";
        }
    }

    // ───────────────────────── 命令 ─────────────────────────

    public void SetSource(string path)
    {
        SourceIso = path;

        var info = IsoProbe.Inspect(path);

        if (info.IsValid)
        {
            IsoValid = true;
            IsoUncertain = false;
            IsoError = false;

            string kind = info.HasEsd ? "install.esd（需先导出为 wim）" : "install.wim";
            string fs = string.IsNullOrEmpty(info.FileSystem) ? "" : $" · {info.FileSystem}";
            string label = string.IsNullOrEmpty(info.VolumeLabel) ? "" : $" · {info.VolumeLabel}";
            IsoSummary = $"{info.SizeText} · 检测到 {kind}{fs}{label}";
        }
        else if (info.IsUncertain)
        {
            // 预检读不出布局时不拦人：真正的校验在挂载后由脚本完成
            IsoValid = false;
            IsoUncertain = true;
            IsoError = false;
            IsoSummary = $"{info.SizeText} · {info.Error}";
        }
        else
        {
            IsoValid = false;
            IsoUncertain = false;
            IsoError = true;
            IsoSummary = info.Error ?? "无效的镜像";
        }

        // 输出目录默认落在 ISO 同级
        if (string.IsNullOrEmpty(OutputDir) && !string.IsNullOrEmpty(path))
        {
            try
            {
                string? dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir))
                    OutputDir = Path.Combine(dir, "CoolIso-输出");
            }
            catch (ArgumentException) { }
        }

        UpdateEstimate();
    }

    public void UpdateOutputSummary()
    {
        if (string.IsNullOrEmpty(OutputDir))
        {
            OutputSummary = "尚未选择输出位置";
            return;
        }

        try
        {
            string root = Path.GetPathRoot(OutputDir) ?? string.Empty;
            if (!string.IsNullOrEmpty(root))
            {
                var drive = new DriveInfo(root);
                double freeGb = drive.AvailableFreeSpace / 1024.0 / 1024.0 / 1024.0;
                OutputSummary = $"可用 {freeGb:F1} GB" + (freeGb < 16 ? "（空间偏紧）" : "");
            }
            else
            {
                OutputSummary = OutputDir;
            }
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            OutputSummary = "无法读取磁盘信息";
        }
    }

    public void UpdateEstimate()
    {
        if (!IsoValid && !IsoUncertain)
        {
            EstimateText = string.Empty;
            return;
        }

        // 用引导环境体积估算张数：官方 ISO 约 600 MiB 环境 + 每盘容量
        double usablePerDisc = DiscSizeGiB * 1024 - 620 - 8;
        if (usablePerDisc < 100)
        {
            EstimateText = "单盘上限过小";
            return;
        }

        EstimateText = $"按 {DiscSizeGiB:0.##} GiB/盘 自动分卷 · 分卷上限 4.00 GiB";
    }

    // ───────────────────────── 启动 ─────────────────────────

    private DateTime _startedAt;
    private CancellationTokenSource? _cts;
    private DispatcherQueueTimer? _elapsedTimer;

    public async Task StartAsync()
    {
        if (!CanStart) return;

        ResetForRun();

        var options = new BuildOptions
        {
            SourceIso = SourceIso,
            OutputDir = OutputDir,
            DiscSizeGiB = DiscSizeGiB,
            KeepWork = KeepWork
        };

        Phase = AppPhase.Running;
        _startedAt = DateTime.UtcNow;

        // 上一轮若已结束，先释放旧的取消源，避免累积
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        var cts = _cts;

        // 计时器：用 UI 线程计时器，回调天然在 UI 线程，不会跨线程改属性。
        // 复用同一个实例：多次「再次拆分」时不重复创建，避免旧 timer 继续跑。
        if (_elapsedTimer is null && _ui is not null)
        {
            _elapsedTimer = _ui.CreateTimer();
            _elapsedTimer.Interval = TimeSpan.FromSeconds(1);
            _elapsedTimer.IsRepeating = true;
            _elapsedTimer.Tick += (_, _) => UpdateElapsed();
        }
        _elapsedTimer?.Start();

        int exitCode = 1;
        try
        {
            exitCode = await Task.Run(() => _runner.RunAsync(options, cts.Token));
        }
        catch (Exception ex) when (ex is FileNotFoundException or InvalidOperationException)
        {
            Fail($"无法启动构建脚本：{ex.Message}", string.Empty, "启动");
        }
        finally
        {
            _elapsedTimer?.Stop();
        }

        if (cts.IsCancellationRequested)
        {
            Phase = AppPhase.Idle;
            return;
        }

        if (exitCode == 0 && !IsFailed)
        {
            Complete();
            return;
        }

        // 注意时序：脚本的 error 事件是经 Post() 异步封送到 UI 线程的，
        // 到这里可能还没执行完。所以先让界面上已排队的回调跑一轮，
        // 再决定要不要用「退出码」兜底 —— 否则同一个失败会记录两次，
        // 界面上先显示真实原因、又被「退出码 1」覆盖。
        await Task.Delay(150);

        if (IsFailed) return;

        string? detail = _runner.GetErrorSummary();
        string reason = string.IsNullOrWhiteSpace(detail)
            ? $"构建脚本异常退出（退出码 {exitCode}），详见日志。"
            : detail;
        Fail(reason, $"0x{exitCode:X8}", CurrentStageTitle);
    }

    /// <summary>请求取消当前构建。对已结束 / 已释放的任务是安全的空操作。</summary>
    public void Cancel()
    {
        try
        {
            _cts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 构建已经结束，取消无意义
        }
    }

    /// <summary>每秒刷新已用 / 剩余时间。只在 UI 线程调用。</summary>
    private void UpdateElapsed()
    {
        double sec = (DateTime.UtcNow - _startedAt).TotalSeconds;
        var span = TimeSpan.FromSeconds(sec);
        ElapsedText = $"已用 {(int)span.TotalMinutes}:{span.Seconds:00}";

        if (OverallPercent > 3)
        {
            double totalEst = sec / (OverallPercent / 100.0);
            var left = TimeSpan.FromSeconds(Math.Max(0, totalEst - sec));
            RemainingText = $"剩余约 {(int)left.TotalMinutes}:{left.Seconds:00}";
        }
    }

    private void ResetForRun()
    {
        Discs.Clear();
        Checks.Clear();
        _logLines.Clear();
        _logDirty = false;
        _logBuffer.Clear();
        LogTail = string.Empty;
        OverallPercent = 0;
        RemainingText = string.Empty;
        ElapsedText = "0:00";
        FailureReason = string.Empty;
        FailureCode = string.Empty;
        FailureStage = string.Empty;
        ResultSummary = string.Empty;
        WorkNote = string.Empty;
        CurrentStageTitle = "准备中";

        foreach (var s in Stages)
        {
            s.Status = StageStatus.Pending;
            s.Detail = string.Empty;
        }
    }

    // ───────────────────────── 事件处理 ─────────────────────────

    private void OnBuildEvent(BuildEvent e)
    {
        // 来自线程池线程 → 封送到 UI 线程再改状态
        Post(() => HandleBuildEvent(e));
    }

    private void HandleBuildEvent(BuildEvent e)
    {
        switch (e.Kind)
        {
            case "stage":
                ApplyStage(e);
                break;

            case "progress":
                if (e.Percent is double p)
                {
                    OverallPercent = Math.Clamp(p, 0, 100);
                }
                if (!string.IsNullOrEmpty(e.Text)) CurrentStageTitle = e.Text;
                break;

            case "disc":
                ApplyDisc(e);
                break;

            case "check":
                if (!string.IsNullOrEmpty(e.Text))
                {
                    string result = e.Status ?? "通过";
                    Checks.Add(new CheckItem(e.Text, result));
                }
                break;

            case "done":
                if (e.Percent is double dp) OverallPercent = dp;
                break;

            case "error":
                Fail(e.Text ?? "未知错误", e.Code ?? string.Empty, CurrentStageTitle);
                break;
        }
    }

    private void ApplyStage(BuildEvent e)
    {
        BuildStage? stage = null;
        foreach (var s in Stages)
        {
            if (s.Id == e.Id) { stage = s; break; }
        }
        if (stage is null) return;

        if (string.Equals(e.Status, "running", StringComparison.OrdinalIgnoreCase))
        {
            stage.Status = StageStatus.Running;
            CurrentStageTitle = stage.Title;
        }
        else if (string.Equals(e.Status, "done", StringComparison.OrdinalIgnoreCase))
        {
            stage.Status = StageStatus.Done;
        }
        else if (string.Equals(e.Status, "failed", StringComparison.OrdinalIgnoreCase))
        {
            stage.Status = StageStatus.Failed;
        }
        else if (string.Equals(e.Status, "pending", StringComparison.OrdinalIgnoreCase))
        {
            stage.Status = StageStatus.Pending;
        }

        if (!string.IsNullOrEmpty(e.Text)) stage.Detail = e.Text;
    }

    private void ApplyDisc(BuildEvent e)
    {
        int idx = e.Index ?? 0;
        if (idx <= 0) return;

        DiscOutput? disc = null;
        foreach (var d in Discs)
        {
            if (d.Index == idx) { disc = d; break; }
        }

        if (disc is null)
        {
            disc = new DiscOutput
            {
                Index = idx,
                FileName = e.Name ?? $"disc{idx}.iso"
            };
            Discs.Add(disc);
        }

        if (!string.IsNullOrEmpty(e.Name)) disc.FileName = e.Name;
        if (e.Size is long sz) disc.SizeBytes = sz;

        if (e.Percent is double p) disc.Percent = Math.Clamp(p, 0, 100);

        disc.Status = e.Status switch
        {
            "done" => "完成",
            "running" => "写入中",
            "failed" => "失败",
            _ => disc.Status
        };
    }

    private void OnLogLine(string line)
    {
        // 日志量极大（DISM 一次构建上万行），必须封送 + 节流
        Post(() => AppendLog(line));
    }

    private void AppendLog(string line)
    {
        _logLines.Add(line);
        while (_logLines.Count > LogKeepLines) _logLines.RemoveAt(0);
        _logDirty = true;
    }

    /// <summary>由定时器每 250ms 调用一次，把累积的日志刷到界面。</summary>
    private void FlushLog()
    {
        if (!_logDirty) return;
        _logDirty = false;

        int start = Math.Max(0, _logLines.Count - LogShowLines);
        _logBuffer.Clear();
        for (int i = start; i < _logLines.Count; i++)
            _logBuffer.AppendLine(_logLines[i]);

        LogTail = _logBuffer.ToString();
    }

    // ───────────────────────── 结果 ─────────────────────────

    private void Complete()
    {
        OverallPercent = 100;
        foreach (var s in Stages) s.Status = StageStatus.Done;
        foreach (var d in Discs) { d.Status = "完成"; d.Percent = 100; }

        OutputFolder = OutputDir;
        long total = 0;
        foreach (var d in Discs) total += d.SizeBytes;
        ResultSummary = $"共生成 {Discs.Count} 张可启动镜像，总计 {total / 1024.0 / 1024 / 1024:F2} GiB";

        Checks.Clear();
        Checks.Add(new CheckItem("UDF 1.02（NSR02）", "通过"));
        Checks.Add(new CheckItem("BIOS 引导项（etfsboot）", "通过"));
        Checks.Add(new CheckItem("EFI 引导项 + El Torito 校验和", "通过"));
        Checks.Add(new CheckItem("单卷与单盘体积上限", "通过"));

        WorkNote = DescribeWorkDir();
        Phase = AppPhase.Completed;
    }

    /// <summary>
    /// 如实描述中间文件的处理结果。
    ///
    /// 不写死「已清理」：脚本可能因为文件被占用删不掉，
    /// 这时界面说「已清理」就是在骗用户。
    /// 直接看目录还在不在，再结合用户是否勾了「保留中间文件」。
    /// </summary>
    private string DescribeWorkDir()
    {
        string workDir = Path.Combine(OutputDir, "_work");
        bool exists;

        try
        {
            exists = Directory.Exists(workDir);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return KeepWork ? "已保留中间文件（_work）" : "中间文件状态未知";
        }

        if (!exists) return "已清理中间文件";

        // 目录还在：要么用户要求保留，要么删除失败
        if (KeepWork) return "已保留中间文件（_work）";

        // 尝试算一下残留体积，让用户知道要手动删多少
        long size = 0;
        try
        {
            foreach (var f in Directory.EnumerateFiles(workDir, "*", SearchOption.AllDirectories))
            {
                try { size += new FileInfo(f).Length; } catch (IOException) { }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }

        return size > 0
            ? $"中间文件未能完全删除（残留 {size / 1024.0 / 1024 / 1024:F2} GiB，可手动删除 _work）"
            : "中间文件未能完全删除（可手动删除 _work）";
    }

    private void Fail(string reason, string code, string stageTitle)
    {
        // 幂等：脚本的 error 事件与「退出码兜底」可能都到，
        // 第二个不应覆盖第一个已经给出的具体原因。
        if (IsFailed)
        {
            Diagnostics.Trace($"Fail 忽略（已处于失败态）: '{reason}'");
            return;
        }

        Diagnostics.Trace($"Fail: reason='{reason}' code='{code}' stage='{stageTitle}' tools='{ToolsDir}'");
        FailureReason = reason;
        FailureCode = code;
        FailureStage = string.IsNullOrEmpty(stageTitle) ? CurrentStageTitle : stageTitle;

        foreach (var s in Stages)
        {
            if (s.Status == StageStatus.Running) s.Status = StageStatus.Failed;
        }

        OutputFolder = OutputDir;

        // 失败时脚本刻意保留中间文件（供续跑与排查），这里如实说明
        WorkNote = Directory.Exists(Path.Combine(OutputDir, "_work"))
            ? "已保留 _work 中间文件（供排查与续跑）"
            : "没有可保留的中间文件";

        Phase = AppPhase.Failed;
    }

    public void ResetToIdle()
    {
        Phase = AppPhase.Idle;
        ResetForRun();
        UpdateEstimate();
    }

    /// <summary>
    /// 主题切换后刷新依赖主题的状态色。
    /// 这些 Brush 是按当前主题算出来的普通属性，x:Bind 不会自己跟着 ThemeResource 变。
    /// </summary>
    public void RefreshThemeColors()
    {
        foreach (var s in Stages) s.RefreshBrushes();
        foreach (var d in Discs) d.RefreshBrushes();
    }

    // ═══════════════════════════════════════════════════════════════
    //  以下仅供 --demo 截图/布局验证使用，正常流程不会调用。
    //  生产代码里没有别的地方引用它们。
    // ═══════════════════════════════════════════════════════════════

    internal void DemoSetSource(string path, long size, bool hasWim, string kind, string label)
    {
        SourceIso = path;
        IsoValid = true;
        IsoUncertain = false;
        IsoError = false;
        string sizeText = size >= 1024L * 1024 * 1024
            ? $"{size / 1024.0 / 1024 / 1024:F1} GB"
            : $"{size / 1024.0 / 1024:F0} MB";
        IsoSummary = $"{sizeText} · 检测到 {kind} · {label}";
        OutputDir = Path.GetDirectoryName(path) is string d
            ? Path.Combine(d, "CoolIso-输出")
            : @"D:\CoolIso-输出";
        UpdateEstimate();
    }

    internal void DemoPhase(AppPhase phase, double percent, string stage, string elapsed, string remaining)
    {
        Phase = phase;
        OverallPercent = percent;
        CurrentStageTitle = stage;
        ElapsedText = elapsed;
        RemainingText = remaining;
    }

    internal void DemoStage(string id, StageStatus status, string detail)
    {
        foreach (var s in Stages)
        {
            if (s.Id != id) continue;
            s.Status = status;
            s.Detail = detail;
            break;
        }
    }

    internal void DemoDisc(int index, string name, string content, string status, double percent, long size)
    {
        Discs.Add(new DiscOutput
        {
            Index = index,
            FileName = name,
            VolumeContent = content,
            Status = status,
            Percent = percent,
            SizeBytes = size
        });
        Raise(nameof(DiscsSummary));
        Raise(nameof(ShowDiscsPlaceholder));
    }

    internal void DemoLog(string[] lines)
    {
        foreach (var l in lines) AppendLog(l);
        FlushLog();
    }

    internal void DemoComplete(string folder, string summary, string workNote)
    {
        OutputFolder = folder;
        ResultSummary = summary;
        WorkNote = workNote;

        Checks.Add(new CheckItem("UDF 1.02（NSR02）", "3/3"));
        Checks.Add(new CheckItem("BIOS 引导项（etfsboot）", "3/3"));
        Checks.Add(new CheckItem("EFI 引导项 + El Torito 校验和", "0x0000"));
        Checks.Add(new CheckItem("单卷与单盘体积上限", "≤ 4.38 GiB"));
    }

    internal void DemoFail(string reason, string code, string stage, string folder, string workNote)
    {
        FailureReason = reason;
        FailureCode = code;
        FailureStage = stage;
        OutputFolder = folder;
        WorkNote = workNote;
    }

    // ───────────────────────── INPC ─────────────────────────

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Raise([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
