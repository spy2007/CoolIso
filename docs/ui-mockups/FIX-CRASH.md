# 运行中闪退修复记录

## 现象

点击「开始拆分」后，构建进行到一半时应用窗口突然消失，没有任何提示。
日志显示构建本身是成功的（产物正常生成），只有界面进程没了。

## 根因：跨线程修改 UI 状态

WinUI3（和 WPF 一样）要求 `ObservableCollection` 与绑定属性**只能在 UI 线程修改**。
违反时会抛 `RPC_E_WRONG_THREAD`，而这个异常发生在**线程池线程**上，
那里没有捕获点，于是直接终止进程 —— 表现就是「闪退」。

原代码有三处违反：

### 1. 构建事件直接改状态

```csharp
// BuildRunner：Process.OutputDataReceived 的回调跑在线程池线程
proc.OutputDataReceived += (_, e) => Dispatch(e.Data);

// MainViewModel：直接改绑定属性与集合
private void OnBuildEvent(BuildEvent e)
{
    OverallPercent = ...;        // ← 跨线程
    Checks.Add(...);             // ← 跨线程，ObservableCollection 会抛异常
    Discs.Add(...);              // ← 跨线程
}
```

### 2. 日志逐行追加

```csharp
private void OnLogLine(string line)
{
    LogLines.Add(line);                              // ← 跨线程
    while (LogLines.Count > 500) LogLines.RemoveAt(0);
    LogTail = string.Join(Environment.NewLine, LogLines);  // ← 每行重建整个字符串
}
```

DISM 拆分一个 4.9 GiB 的 `install.wim` 能刷出上万行日志。
除了跨线程，这里还有第二个问题：**每行都重建整个字符串并触发一次绑定刷新**，
界面会卡到无响应。

### 3. `System.Timers.Timer` 回调

```csharp
var timer = new System.Timers.Timer(1000);
timer.Elapsed += (_, _) =>
{
    ElapsedText = ...;      // ← 在线程池线程上改绑定属性
    RemainingText = ...;
};
```

`System.Timers.Timer` 的回调同样在线程池线程。

## 修复

### 统一封送：`Post()`

```csharp
private void Post(Action action)
{
    var ui = _ui;
    if (ui is null || ui.HasThreadAccess) { action(); return; }
    ui.TryEnqueue(() =>
    {
        try { action(); }
        catch (Exception ex) { CrashLog.Write("UI 回调异常", ex); }
    });
}
```

`_ui` 由 `MainWindow` 在构造时通过 `AttachUi(DispatcherQueue)` 注入。
`TryEnqueue` 在窗口已关闭时返回 false，事件被安全丢弃。

所有入口都改为先封送：

```csharp
private void OnBuildEvent(BuildEvent e) => Post(() => HandleBuildEvent(e));
private void OnLogLine(string line)     => Post(() => AppendLog(line));
```

### 计时器换成 UI 线程计时器

```csharp
var timer = _ui?.CreateTimer();     // DispatcherQueueTimer
timer.Interval = TimeSpan.FromSeconds(1);
timer.Tick += (_, _) => UpdateElapsed();
```

回调天然在 UI 线程，不需要额外封送。

### 日志：普通 List + 节流刷新

```csharp
private readonly List<string> _logLines = new();
private DispatcherQueueTimer? _logTimer;   // 250ms

private void AppendLog(string line)
{
    _logLines.Add(line);
    while (_logLines.Count > 2000) _logLines.RemoveAt(0);
    _logDirty = true;                       // 只打标记，不碰界面
}

private void FlushLog()                     // 每 250ms 一次
{
    if (!_logDirty) return;
    _logDirty = false;

    int start = Math.Max(0, _logLines.Count - 200);
    // 只拼接最后 200 行
    LogTail = _logBuffer.ToString();
}
```

两个上限：

| 常量 | 值 | 作用 |
|---|---|---|
| `LogKeepLines` | 2000 | 内存里保留的行数（供落盘与回溯） |
| `LogShowLines` | 200 | 界面 `TextBlock` 只渲染这么多行 |

原来把上万行一次性塞进一个 `TextBlock` 本身也是卡顿来源 ——
即使不跨线程，界面也会冻住几十秒。

### 订阅方异常隔离

`BuildRunner.Raise()` 包住每个订阅调用：

```csharp
private static void Raise(Action action)
{
    try { action(); }
    catch (Exception ex) { CrashLog.Write("构建事件订阅者异常", ex); }
}
```

订阅方抛异常不能把回调线程（线程池）带崩。

## 附带修复：完整日志落盘

界面只显示最后 200 行，但排错需要全量。`BuildRunner` 现在把**每一行**
（含被解析成事件的行）写入 `<输出目录>\_work\build.log`：

```
# CoolIso 构建日志  2026-12-05 10:41:07
[00:42] 挂载 D:\ISO\Win11_23H2_x64.iso → E:
...
```

## 附带修复：崩溃日志与全局兜底

即使还有未预见的异常，也不该静默消失。新增 `CrashLog`：

- 路径：`%LOCALAPPDATA%\CoolIso\crash.log`
- 记录：时间、上下文、进程路径、版本、线程 ID、是否 UI 线程、完整堆栈

并在 `App` 构造里挂三个兜底：

```csharp
UnhandledException += ...                                  // UI 线程
AppDomain.CurrentDomain.UnhandledException += ...          // 后台线程
TaskScheduler.UnobservedTaskException += ...               // 未观察的 Task
```

UI 线程的 `UnhandledException` 里设 `e.Handled = true`：界面可能处于不一致状态，
但用户能继续操作或正常退出，且日志已经落盘 —— 比直接消失好。

## 验证

### 压力测试（8000 行日志）

用假脚本瞬间刷出 8000 行日志 + 数十个事件，模拟 DISM 的最坏输出量：

```
SURVIVED 25s -> OK
crash log: none
build.log: 8040 lines, 446726 bytes
```

界面正确走到完成态：

```
CoolIso · 拆分完成
共生成 3 张可启动镜像，总计 12.60 GiB
产物  3 张 · 共 12.6 GiB
  disc1.iso  2.10 GiB
  disc2.iso  4.20 GiB
  disc3.iso  6.30 GiB
自检  全部通过
```

### 真实端到端（Windows 10 22H2，6.5 GB）

用真实脚本完整跑一次，全程存活 4 分钟以上、零崩溃：

```
pid=32248  开始真实拆分
  15s  alive, log=21 lines
  60s  alive, log=73 lines
 240s  alive, log=107 lines
--- crash log: none
```

界面最终状态：

```
CoolIso · 拆分完成
共生成 2 张可启动镜像，总计 7.35 GiB
  disc1.iso  4.14 GiB
  disc2.iso  3.21 GiB
自检  全部通过
```

### 取消路径

运行中点「取消」：进程存活、无崩溃日志、正确回到待机态，
且**已选的镜像信息保留**（不需要重新选文件）。

## 教训

**「能编译、能跑通一次」不代表健壮。** 之前的验证都集中在静态布局与短时启动上，
没有一条覆盖「后台线程持续向 UI 推数据」这个真实工作负载 ——
而这恰恰是这个应用最主要的行为模式。

并发问题不会在冒烟测试里暴露，只在真实数据量下暴露。
