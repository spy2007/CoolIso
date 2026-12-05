# CoolIso · WinUI3 界面

## 两个阶段

| 阶段 | 内容 | 状态 |
|---|---|---|
| **设计** | 方向筛选（A/B/C/D）→ 选定 B+D → 四态细化（E/F/G） | ✅ 已完成 |
| **实现** | WinUI3 应用，四态落地、浅色/深色、自包含发布 | ✅ 已完成，见 [IMPLEMENTATION.md](IMPLEMENTATION.md) |

![四态总览](flow-live.png)

## 为什么现在的入口「太窗口化」

原来的入口是 `开始.cmd`：黑底控制台问路径 → `Start-Process -Verb RunAs`
再弹**第二个** PowerShell 控制台跑 `Build-SplitDiscs.ps1`。用户看到的是：

- 两个控制台窗口，其中一个还是管理员窗口，位置/字号/配色都不受控
- 没有进度可视化，只有滚动的 `Write-Host`
- 主流程散在「输路径 → 记住输出目录 → 翻日志 → 自己判断成败」里

根因不是窗口数量，而是**没有应用外壳**：没有标题栏、没有层级、没有状态区，
信息只能靠文字流往下滚。

## 选定方案：B + D

待机用**单页设置式**，运行用**任务面板**，结束后原地变成结果页。全程一个窗口。

| 态 | 实现 | 要点 |
|---|---|---|
| ① 待机 | `IdleView` | 三张设置卡（镜像 / 输出 / 单盘上限）+ 底部常驻命令栏；下方给产物预览 |
| ② 运行 | `RunningView` | 左：百分比 + 阶段清单 + 计时；右：产物进度 + 可折叠日志 |
| ③ 完成 | `DoneView` | 产物清单 + 下一步装系统引导；右侧 UDF / BIOS / EFI / 体积四项自检 |
| ④ 失败 | `FailedView` | 原因（含错误码）、卡在哪一步、中间文件是否保留；日志高亮 |

关键交互约定：

- 点「开始拆分」后，**设置区原地替换成任务面板**（同一窗口，不做页面跳转）
- 运行中不锁死整个窗口，只锁设置区；取消按钮常驻
- 结束后主按钮变成「打开输出文件夹」，次按钮「再次拆分」
- 失败时保留 `_work`，主按钮给「返回并重试」

## 其他候选（回顾）

| | 结构 | 结论 |
|---|---|---|
| A | 导航式 NavigationView | 未选。首屏有导航栏，单工具显重；但可作为后续演进 |
| B | 单页设置式 Settings | **选为待机页** |
| C | 向导式 Wizard | 未选。点击次数多，熟练用户嫌慢 |
| D | 任务面板 | **选为运行页** |

## WinUI3 语言取值

| 项 | 取值 |
|---|---|
| 字体 | Segoe UI Variable（回落 Segoe UI / Microsoft YaHei UI） |
| 字号 | 28 标题 · 20/16 小标题 · 14 正文 · 12 说明 |
| 圆角 | 窗口 8 · 卡片 6–8 · 控件 4 · 胶囊 10 |
| 主色 | Light `#005FB8` · Dark `#60CDFF` |
| 卡片 | `#B3FFFFFF` + 1px `#0F000000` 描边 |
| 窗口底 | Light `#F3F3F3` · Dark `#202020`，叠 Mica 材质 |
| 间距 | 外边距 28–36 · 卡片间 8 · 组间 16–24 |

刻意避开的「旧窗口感」：菜单栏/工具条/状态栏三段式、GroupBox 凹陷边框、
灰底密集表单、系统默认按钮的凹凸渐变、弹窗套弹窗。

## 文件

### 设计稿

| 文件 | 说明 |
|---|---|
| `draft-{a..g}.xaml` | 各方向稿源码（纯 XAML，引用 `_theme.xaml` + `_colors-*.xaml`） |
| `draft-*-light.png` / `-dark.png` | 设计稿渲染图，2560×1600 |
| `compare.png` | 四个方向总览（A / B / C / D） |
| `flow.png` | 选定方案四态设计稿（E → D → F → G） |
| `gallery.html` | 网页版对照，可切浅色/深色、点开看原尺寸 |
| `render.ps1` | 设计稿渲染 + 布局审计 + 文字墨迹校验 |
| `render-all.ps1` / `compose.ps1` / `compose-flow.ps1` | 批量出图与拼版 |

### 真实应用截图与验证

| 文件 | 说明 |
|---|---|
| `live-{idle,running,done,failed}.png` | 真实窗口截图（浅色），1180×720 |
| `live-dark-*.png` | 真实窗口截图（深色） |
| `flow-live.png` | 四态总览（取自发布包 exe） |
| `capture-live.ps1` | 启动 exe 并 `PrintWindow` 截图 |
| `uia-dump.ps1` | UI Automation 枚举真实控件树（类型/文本/位置/尺寸） |
| `verify-text-live.ps1` | 逐控件文本墨迹校验 |
| `verify-all.ps1` | 浅色/深色 × 四态全矩阵回归 |

## 校验结果

设计稿与实现都做了自动化校验，不靠肉眼：

**设计稿阶段**（`render.ps1 -Audit` / `-VerifyText`）
- 布局审计：遍历视觉树，报告越界与文本裁切 → A–G 全部 0 警告
- 文字墨迹：按 TextBlock 包围盒采样像素 → A–G 全部 0 问题

**实现阶段**（`verify-all.ps1`）
- 308 个文本控件 × 浅色/深色 × 四态，全部通过
- 抓到并修复了一个真实缺陷：深色下状态图标不可见（见 [IMPLEMENTATION.md](IMPLEMENTATION.md#这条检查抓到过的真实缺陷)）

**镜像识别**（`tools/ProbeTest`）
- 4 个官方 Windows ISO（Win10 22H2 / Win11 26H2 x64×2 / arm64）全部正确识别，4–11 ms
- 本工具产出的 disc1/disc2 与 FirPE 镜像全部正确拒绝并给出精确原因

**端到端**（真实拆分 + `verify-disc.ps1`）
- Windows 10 22H2 6.5 GB → disc1 4.14 GB + disc2 3.21 GB
- 两张盘均为 UDF 1.02 (NSR02)、El Torito 校验和 0x0000、
  BIOS（x86, 8 扇区）+ EFI（Section 0x91）双引导项

## 修复记录

| 文档 | 内容 |
|---|---|
| [FIX-ISO-DETECTION.md](FIX-ISO-DETECTION.md) | 官方 ISO 被判成「不是 Windows 镜像」的根因、UDF 解析的四个坑、验证矩阵 |
| [FIX-CRASH.md](FIX-CRASH.md) | 运行中闪退的根因（跨线程改 UI）、封送与日志节流方案、压力测试与端到端验证 |

## 重新生成

```powershell
cd docs\ui-mockups

# 设计稿
powershell -NoProfile -ExecutionPolicy Bypass -File .\render-all.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File .\compose.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File .\compose-flow.ps1

# 真实应用截图 + 回归
powershell -NoProfile -ExecutionPolicy Bypass -File .\verify-all.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File .\compose-live.ps1
```

设计稿走 WPF `RenderTargetBitmap` 离线出图；应用截图走 `PrintWindow` + UI Automation，
都不需要浏览器。
