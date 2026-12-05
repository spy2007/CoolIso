# CoolIso

把装不进单张 DVD 的 Windows 10 / 11 官方 ISO，拆成多张可启动光盘。

[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)
![Platform](https://img.shields.io/badge/platform-Windows%2010%20%7C%2011%20x64-lightgrey)

---

## 它解决什么问题

微软官方 ISO 里的 `sources\install.wim` 通常有 4–6 GB，超过单层 DVD 的 4.38 GiB。
CoolIso 把它切成多个分卷，每卷做成一张独立可启动光盘：

| 光盘 | 内容 |
|---|---|
| `disc1` | 完整引导环境 + `install.swm` + `收集分卷.cmd` |
| `disc2…N` | 完整引导环境 + `install2.swm` … |

装出来是**同一个** Windows 系统，不是每张盘一个版本。BIOS 与 UEFI 都能引导。

## 下载使用

到 [Releases](https://github.com/spy2007/CoolIso/releases) 下载 `CoolIso-x.x.x.zip`，解压后双击 `CoolIso.exe`。

首次运行会请求管理员权限（挂载镜像、调用 DISM 都需要）。
**不需要**安装 .NET 或 Windows App SDK，运行时已随包携带。

三步开始：

1. 选 **Windows 官方镜像**（`.iso`）
2. 选 **输出位置**
3. 点 **开始拆分**

## 装系统时怎么用这些盘

```
1. 把 disc1–discN 刻录成 DVD
2. 用 disc1 启动 → 进入 Windows 安装程序的语言页
3. 按 Shift+F10 打开命令行
4. 运行光盘根目录的「收集分卷.cmd」
5. 按提示逐张换盘，每张按 R 继续
6. 收齐后自动执行 setup /InstallFrom 开始安装
```

如果 `X:` 内存盘空间不够，指定硬盘目录：

```
收集分卷.cmd /W:D:\_swm
```

> **为什么必须手动收集分卷？**
> Win10/11 的安装程序不会像 Win7 那样提示「插入下一张盘」。
> 微软文档明确要求所有 `.swm` 必须在同一文件夹，所以必须先收集再安装。
> [参考文档](https://learn.microsoft.com/windows-hardware/manufacture/desktop/split-a-windows-image--wim--file-to-span-across-multiple-dvds)

## 命令行用法

不想要图形界面时，脚本版在 `CoolIso-Scripts/` 里（双击 `开始.cmd`），或直接用 PowerShell：

```powershell
.\Build-SplitDiscs.ps1 -SourceIso "D:\win10.iso" -OutputDir "D:\out"
```

| 参数 | 说明 | 默认 |
|---|---|---|
| `-DiscSizeGiB` | 单盘容量上限 | `4.38`（DVD-R） |
| `-FileSizeMiB` | 手动指定分卷大小 | 自动计算 |
| `-WorkDir` | 中间文件目录 | `<输出目录>\_work` |
| `-KeepWork` | 保留中间文件 | 关闭（成功后自动删除） |

脚本只依赖 Windows 自带的 PowerShell 5.1、`Dism.exe` 与 IMAPI2，无第三方组件。

## 两个容量限制

容易混淆，但含义不同：

| 限制 | 数值 | 原因 |
|---|---|---|
| 单个分卷文件 | **4.00 GiB** | ISO9660 的 extent 长度是 32 位 |
| 单张光盘 | **4.38 GiB** | DVD-R 实际可用容量 |

工具默认按 4.38 GiB 规划，同时保证每个 `.swm` 不超过 4.00 GiB。

## 界面

WinUI3 原生风格，浅色/深色双主题，四态在同一个窗口内切换：

| 状态 | 内容 |
|---|---|
| 待机 | 镜像 / 输出位置 / 单盘上限三张设置卡 + 产物预览 |
| 运行 | 百分比 + 阶段清单 + 计时 ｜ 产物进度 + 实时日志 |
| 完成 | 产物清单 + 装系统引导 + 自检结果 |
| 失败 | 错误原因 + 卡在哪一步 + 日志位置 |

设计稿见 [docs/ui-mockups](docs/ui-mockups/README.md)。

## 项目结构

```
├── src/CoolIso.App/          WinUI3 图形界面
│   ├── Views/                四态视图
│   ├── ViewModels/           状态机与数据绑定
│   ├── Services/             脚本驱动、事件解析、镜像探测、提权
│   └── Themes/               设计令牌与控件样式
├── tools/                    核心脚本（GUI 与命令行共用）
│   ├── Build-SplitDiscs.ps1      主入口
│   ├── Build-UdfDualBoot.ps1     生成 UDF + 补 EFI 引导项
│   ├── New-UdfIso.ps1            纯 IMAPI2 UDF 生成
│   ├── 收集分卷.cmd               装机时收集分卷
│   └── ProbeTest/                镜像探测的回归测试
├── build/Build-Portable.ps1  生成发布包
├── docs/                     设计文档与界面稿
└── legacy/                   历史代码（旧路线，仅存档）
```

## 已知限制

- **未在真实光驱上完成换盘安装**：引导结构已逐项验证，装机流程需实机确认
- 单套盘最多 9 个分卷（脚本按单数字编号判断）
- UDF 解析只覆盖「找 sources 目录」，少见布局会放行交由挂载后校验

## 许可

[MIT License](LICENSE)
