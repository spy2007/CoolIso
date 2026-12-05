# 更新日志

## v1.1.0

首个带图形界面的版本。

### 新增

- **WinUI3 图形界面**（`src/CoolIso.App`）
  - 四态单窗口切换：待机 → 运行 → 完成 → 失败，不跳转、不弹二级窗
  - 待机页：三张设置卡（镜像 / 输出 / 单盘上限）+ 底部命令栏 + 产物预览
  - 运行页：大号百分比 + 阶段清单 + 计时｜产物进度 + 实时日志
  - 完成页：产物清单 + 装系统引导 + UDF / BIOS / EFI / 体积四项自检
  - 失败页：可读的错误原因 + 错误码 + 卡在哪一步 + 中间文件状态
  - Mica 材质、浅色/深色双主题、系统标题栏按钮（保留 Snap Layouts）
- **自包含发布**：GUI 版不要求安装 .NET 或 Windows App SDK，双击即用
- **结构化进度协议**：脚本通过 `##COOLISO##{json}` 事件行向界面报告进度，
  不设 `COOLISO_EVENT_STREAM=1` 时行为与以往完全一致
- **镜像预检**：选择文件后立即校验（4–11 ms），读 UDF 树判断是否为官方镜像
- **完整构建日志**：`<输出目录>\_work\build.log`
- **崩溃日志**：`%LOCALAPPDATA%\CoolIso\crash.log`

### 修复

- **官方 ISO 被判成「不是 Windows 安装镜像」**
  官方 ISO 的 ISO9660 根目录只有一个 `README.TXT`，`sources` 在 UDF 树里。
  预检改为先读 UDF、再退 ISO9660、读不懂则放行。
  详见 [docs/ui-mockups/FIX-ISO-DETECTION.md](docs/ui-mockups/FIX-ISO-DETECTION.md)。
- **运行中闪退**
  构建事件来自线程池线程，直接修改绑定集合会抛 `RPC_E_WRONG_THREAD` 并终止进程。
  改为统一封送到 UI 线程，日志改为节流刷新。
  详见 [docs/ui-mockups/FIX-CRASH.md](docs/ui-mockups/FIX-CRASH.md)。
- **提权重启后丢失已选文件**
  现在把已选镜像与输出目录带过新进程，提权后自动续跑。
- **失败页只显示「退出码 1」**
  改为提取脚本 stderr 的真实错误信息。
- **`.gitignore` 的 `assets/` 误伤应用图标**，导致克隆后无法构建。

### 变更

- 发布脚本同时产出 GUI 版（`dist/CoolIso`）与脚本版（`dist/CoolIso-Scripts`）
- 只引用 Windows App SDK 的四个基础包，发布体积从 208 MiB 降到 157.8 MiB

### 验证

| 项 | 结果 |
|---|---|
| 4 个官方 ISO（Win10 22H2 / Win11 26H2 x64×2 / arm64） | 全部正确识别，4–11 ms |
| 自产 disc1/disc2、FirPE 镜像 | 全部正确拒绝并给出原因 |
| 浅色/深色 × 四态文本墨迹 | 308 个控件全部通过 |
| 8000 行日志压力测试 | 无崩溃，界面正确走到完成态 |
| 真实端到端（Win10 22H2 6.5 GB → 2 张盘） | 2 分 35 秒完成，零崩溃 |
| 产物引导结构 | UDF 1.02 (NSR02)、El Torito 校验和 0x0000、BIOS+EFI 双引导项 |

### 已知限制

- 未在真实光驱上完成换盘安装（引导结构已验证，装机流程需实机确认）
- UDF 解析只覆盖「找 sources 目录」，少见布局会返回「不确定」并放行
- Mica 需要 Windows 11，Windows 10 回退到 Acrylic 或纯色

---

## v1.0.0

- 脚本版：把官方 Windows ISO 拆成多张 DVD 可启动盘
- 产物为 UDF 1.02（NSR02）+ El Torito 双引导，BIOS 与 UEFI 兼容
- 单盘 4.38 GiB，单卷 ≤ 4.00 GiB（ISO9660 限制）
- 附「收集分卷」脚本，解决 Win10/11 安装程序不提示换盘的问题
