# CoolIso 图形界面（WinUI3）

这是 CoolIso 的实际界面实现。设计稿与方向选择过程见上一级目录的
[README.md](README.md)，本文件只记录**已实现的部分**与验证方式。

![四态总览](flow-live.png)

## 技术栈

| 项 | 取值 |
|---|---|
| UI | WinUI3（Windows App SDK 1.8） |
| 运行时 | .NET 8，`net8.0-windows10.0.19041.0` |
| 打包 | 免打包（`WindowsPackageType=None`）+ 自包含 |
| 标题栏 | `ExtendsContentIntoTitleBar` + 系统标题栏按钮（保留 Snap Layouts） |
| 材质 | Mica（`MicaKind.BaseAlt`），不支持时回退 Acrylic → 纯色 |

自包含 + 免打包的含义：目标机**不需要**安装 .NET 运行时，也**不需要**安装
Windows App SDK，双击 exe 即可运行。

## 项目结构

```
src/CoolIso.App/
├── App.xaml(.cs)              应用入口，主题强制开关（--theme）
├── MainWindow.xaml(.cs)       窗口外壳：标题栏 + 四态视图宿主
├── Theme.cs                   主题令牌解析（含合并字典递归查找）
├── DemoData.cs                --demo 演示数据（仅验证用）
├── Models/BuildModels.cs      阶段、产物、自检项、状态机枚举
├── Services/
│   ├── BuildRunner.cs         启动 powershell 跑脚本，解析事件流
│   ├── BuildEvent.cs          ##COOLISO##{json} 协议
│   ├── IsoProbe.cs            不挂载读 ISO9660，即时校验镜像
│   └── Privilege.cs           管理员检测与提权重启
├── ViewModels/MainViewModel.cs 全部状态与命令
├── Views/                     IdleView / RunningView / DoneView / FailedView
└── Themes/                    Tokens.xaml（令牌）+ Controls.xaml（控件模板）
```

## 与脚本的关系

界面**不重新实现**拆分逻辑。`tools/Build-SplitDiscs.ps1` 里那套 DISM / IMAPI2 /
UDF 的处理是经过实测验证的（见 `docs/PDR.md`），重写等于把所有坑再踩一次。

界面只做两件事：收集参数、展示进度。执行仍交给脚本。

为了让进度是**真实**的而不是解析日志文本，脚本增加了结构化事件通道：

```powershell
# 脚本内部
$script:UiEvents = ($env:COOLISO_EVENT_STREAM -eq '1')
Emit @{ kind = 'stage'; id = 'split'; status = 'running' }
```

界面侧 `BuildEvent.TryParse` 解析 `##COOLISO##{json}` 行，其余行一律当普通日志。
**直接跑脚本时（控制台用法）完全不受影响** —— 不设环境变量就不输出事件行。

## 四态

| 态 | 视图 | 要点 |
|---|---|---|
| 待机 | `IdleView` | 三张设置卡 + 底部常驻命令栏 + 产物预览；非管理员时顶部显示提权提示条 |
| 运行 | `RunningView` | 左：大号百分比 / 阶段清单 / 计时；右：产物进度 + 实时日志（自动滚动） |
| 完成 | `DoneView` | 产物清单 + 下一步装系统引导 + UDF/BIOS/EFI/体积四项自检 |
| 失败 | `FailedView` | 原因 + 错误码 + 卡在哪一步 + 中间文件状态；日志高亮 |

切换由 `MainViewModel.Phase` 驱动，`MainWindow` 监听属性变更后换 `ContentControl.Content`。
视图实例缓存复用，不会每次重建。

## 验证方式

界面代码写完不算完。本仓库在**没有图形界面**的环境下开发，因此用程序代替肉眼：

### 1. 编译即校验

`dotnet build -c Release` 走 XAML 编译器，`x:Bind` 的路径在编译期检查。
绑定写错、类型不匹配、模板 `DataType` 对不上都会直接编译失败。

### 2. UI Automation 读取真实控件树

`docs/ui-mockups/uia-dump.ps1` 启动 exe，用 UIA 枚举窗口内所有元素的
类型、文本、精确位置与尺寸。用来确认「控件真的存在、文字真的填进去了、
位置符合设计稿」。

```
Text          324,133   583x38  | 拆分 Windows 镜像
Text          371,221   431x19  | Windows 官方镜像
Button        802,223    88x32  | 浏览…
RadioButton   845,498    52x30  | 4.00
```

### 3. 文本墨迹校验（逐态 × 逐主题）

`docs/ui-mockups/verify-text-live.ps1` 对 UIA 报出的每个文本控件，
在其包围盒内采样像素，要求存在与背景对比 >40 的墨迹。

这条检查抓的是「控件存在但看不见」：字体缺失、前景色等于背景、
被后画的元素遮住、主题切换后颜色没跟着变——这些都不会让编译失败，
但用户会看到空白。

`docs/ui-mockups/verify-all.ps1` 跑完整矩阵：

```
light  idle     PASS
light  running  PASS
light  done     PASS
light  failed   PASS
dark   idle     PASS
dark   running  PASS
dark   done     PASS
dark   failed   PASS

---- text controls checked: 308, failing cases: 0
RESULT: ALL PASS
```

### 这条检查抓到过的真实缺陷

深色主题下 4 个状态图标不可见。根因：状态色由 `Theme.Resolve()` 按当前主题
算出 Brush，而令牌放在 `Tokens.xaml` 的 `ThemeDictionaries` 里——`Tokens.xaml`
本身是 `App.Resources` 的**合并**字典，WinUI 不会把合并字典里的
`ThemeDictionaries` 提升到 `Application.Resources.ThemeDictionaries`。
于是查找失败，静默回退到浅色值，深色下变成深底深色。

修复：`Theme.Resolve` 递归查找合并字典，并新增 `RefreshThemeColors()`
在 `ActualThemeChanged` 时重新取色。浅色下这个问题完全看不出来。

## 开发时如何逐态查看

不想等 12 分钟真实构建，可以带参数直接进入某个状态：

```powershell
CoolIso.exe --demo=idle                # 待机（预填示例路径）
CoolIso.exe --demo=running             # 运行中（62%，disc2 写入中）
CoolIso.exe --demo=done                # 完成
CoolIso.exe --demo=failed              # 失败（0x80070070 空间不足）
CoolIso.exe --demo=done --theme=dark   # 强制深色
```

`--demo` 只走 `DemoData.Apply`，正常启动路径完全不经过它。

## 构建与发布

```powershell
# 只构建
cd src\CoolIso.App
dotnet build -c Release

# 出便携版（GUI + 脚本版 + zip）
.\build\Build-Portable.ps1 -Version 1.1.0
```

## 关于体积

初版用 `Microsoft.WindowsAppSDK` 元包，发布后 208 MiB、454 个文件。
元包会连带引入 AI/ML（`onnxruntime.dll` 20.7 MB + `DirectML.dll` 17.8 MB）、
Widgets、Notifications 等本项目用不到的组件。

改为只引用四个基础包后降到 **157.8 MiB**，压缩包 60.9 MiB：

```xml
<PackageReference Include="Microsoft.WindowsAppSDK.Base" Version="1.8.251216001" />
<PackageReference Include="Microsoft.WindowsAppSDK.Foundation" Version="1.8.260803002" />
<PackageReference Include="Microsoft.WindowsAppSDK.InteractiveExperiences" Version="1.8.260708001" />
<PackageReference Include="Microsoft.WindowsAppSDK.WinUI" Version="1.8.260803003" />
```

剩余体积主要是 .NET 运行时（`System.Private.CoreLib` 12.6 MB、`coreclr` 4.8 MB）
与 WinUI 本身（`Microsoft.ui.xaml` 14.4 MB）。

如果更看重体积而非「免安装」，可以去掉 `SelfContained` 改依赖框架发布，
体积能降到 20 MiB 以内，代价是要求目标机装 .NET 8 运行时。

## 已知限制

- **UDF 解析只覆盖「找 sources 目录」这一条路径**：不需要完整 UDF 实现，但也
  因此没处理多分区、虚拟分区、扩展属性里的目录等少见布局。遇到时预检会返回
  「不确定」并放行，不影响实际拆分。
- **Mica 需要 Windows 11**：Windows 10 上自动回退到 Acrylic 或纯色。
- **UAC 提权后不继承参数**：`--demo` / `--probe` 等调试参数会透传，但真实任务
  参数不会（提权后是全新进程，用户需重新选文件）。
- **尚未在真实光驱上完成换盘安装**：端到端拆分、产物引导结构（UDF 1.02 /
  El Torito 校验和 / BIOS + EFI 双引导项）都已逐项验证，但「刻盘后真机装系统」
  仍需实机验证。
- **界面只渲染最后 200 行日志**：完整日志在 `<输出目录>\_work\build.log`。
  超长构建需要查早期输出时请看文件。

## 线程模型

**所有绑定状态只能由 UI 线程修改。** 构建事件来自 `Process.OutputDataReceived`
（线程池线程），必须经 `Post()` 封送到 UI 线程，否则会抛 `RPC_E_WRONG_THREAD`
并直接终止进程 —— 表现为「闪退」。

详见 [FIX-CRASH.md](FIX-CRASH.md)。要点：

| 来源 | 处理 |
|---|---|
| `Process.OutputDataReceived` | `Post()` 封送 |
| `System.Timers.Timer` | 换成 `DispatcherQueueTimer`（回调天然在 UI 线程） |
| 日志（可达上万行） | `List` 累积 + 250ms 节流，界面只渲染最后 200 行 |

## 崩溃排查

应用异常会写到 `%LOCALAPPDATA%\CoolIso\crash.log`（时间、上下文、线程、堆栈）。
`App` 已挂 UI 线程 / AppDomain / TaskScheduler 三层兜底，UI 线程异常会标记
`Handled = true` 以免进程直接消失。

## 镜像识别的坑

`IsoProbe` 最初只扫 ISO9660，导致所有官方 ISO 都被判成「不是 Windows 安装镜像」。
根因与修复过程见 [FIX-ISO-DETECTION.md](FIX-ISO-DETECTION.md)。

要点：官方 ISO 的 ISO9660 根目录**只有一个 README.TXT**，`sources` 在 UDF 树里。
预检必须读 UDF，并且读不懂时要**放行**而不是拒绝。
