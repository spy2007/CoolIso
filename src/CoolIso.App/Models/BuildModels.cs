using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace CoolIso.App.Models;

/// <summary>拆分任务的可调参数。</summary>
public sealed class BuildOptions
{
    public string SourceIso { get; set; } = string.Empty;
    public string OutputDir { get; set; } = string.Empty;

    /// <summary>单盘上限（GiB）。默认 4.38 = 单层 DVD-R 可用容量。</summary>
    public double DiscSizeGiB { get; set; } = 4.38;

    /// <summary>是否保留中间文件（_work）。</summary>
    public bool KeepWork { get; set; }

    /// <summary>DISM 是否可用 / 已挂载的源盘符，仅用于展示。</summary>
    public string? SourceDriveLetter { get; set; }
}

public enum StageStatus
{
    Pending,
    Running,
    Done,
    Failed
}

/// <summary>流程中的一个阶段（对应脚本里的 Step）。</summary>
public sealed class BuildStage : INotifyPropertyChanged
{
    private StageStatus _status = StageStatus.Pending;
    private string _detail = string.Empty;

    public BuildStage(string id, string title)
    {
        Id = id;
        Title = title;
    }

    public string Id { get; }
    public string Title { get; }

    public StageStatus Status
    {
        get => _status;
        set
        {
            if (_status == value) return;
            _status = value;
            Raise();
            Raise(nameof(StatusText));
            Raise(nameof(StatusGlyph));
            Raise(nameof(IsRunning));
        }
    }

    public string Detail
    {
        get => _detail;
        set { if (_detail != value) { _detail = value; Raise(); } }
    }

    public bool IsRunning => _status == StageStatus.Running;

    /// <summary>Segoe Fluent Icons 字形：勾 / 转圈 / 空心圈 / 叉。</summary>
    public string StatusGlyph => _status switch
    {
        StageStatus.Done => "\uE73E",
        StageStatus.Running => "\uE895",
        StageStatus.Failed => "\uE711",
        _ => "\uE921"
    };

    public string StatusText => _status switch
    {
        StageStatus.Done => "完成",
        StageStatus.Running => "进行中",
        StageStatus.Failed => "失败",
        _ => "等待"
    };

    /// <summary>状态色：完成=绿 / 进行中=强调 / 失败=红 / 等待=灰。</summary>
    public Microsoft.UI.Xaml.Media.Brush StatusBrush => _status switch
    {
        StageStatus.Done => Theme.Success,
        StageStatus.Running => Theme.Accent,
        StageStatus.Failed => Theme.Danger,
        _ => Theme.Tertiary
    };

    /// <summary>主题切换后通知重新取色。</summary>
    public void RefreshBrushes() => Raise(nameof(StatusBrush));

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Raise([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>一张产出的光盘。</summary>
public sealed class DiscOutput : INotifyPropertyChanged
{
    private string _status = "等待";
    private double _percent;

    public int Index { get; set; }
    public string FileName { get; set; } = string.Empty;
    public string VolumeContent { get; set; } = string.Empty;
    public long SizeBytes { get; set; }

    public string SizeText => SizeBytes > 0
        ? $"{SizeBytes / 1024.0 / 1024.0 / 1024.0:F2} GiB"
        : "—";

    public string Status
    {
        get => _status;
        set { if (_status != value) { _status = value; Raise(); Raise(nameof(StatusGlyph)); Raise(nameof(IsDone)); } }
    }

    public double Percent
    {
        get => _percent;
        set { if (Math.Abs(_percent - value) > 0.01) { _percent = value; Raise(); Raise(nameof(PercentText)); } }
    }

    public string PercentText => Percent > 0 ? $"{Percent:F0}%" : "—";

    public bool IsDone => _status == "完成";

    public string StatusGlyph => _status switch
    {
        "完成" => "\uE73E",
        "写入中" => "\uE895",
        _ => "\uE921"
    };

    /// <summary>状态色：完成=绿 / 写入中=强调 / 其他=灰。</summary>
    public Microsoft.UI.Xaml.Media.Brush StatusBrush => _status switch
    {
        "完成" => Theme.Success,
        "写入中" => Theme.Accent,
        _ => Theme.Tertiary
    };

    /// <summary>主题切换后通知重新取色。</summary>
    public void RefreshBrushes() => Raise(nameof(StatusBrush));

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Raise([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>自检结果行（完成页右侧）。</summary>
public sealed class CheckItem
{
    public CheckItem(string title, string result)
    {
        Title = title;
        Result = result;
    }

    public string Title { get; }
    public string Result { get; }
}

/// <summary>界面状态机。</summary>
public enum AppPhase
{
    Idle,
    Running,
    Completed,
    Failed
}
