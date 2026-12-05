# CoolIso

把装不进单张 DVD 的 Windows 10 / 11 官方 ISO，拆成多张各自小于 DVD 容量的可启动光盘。

[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)
![Platform](https://img.shields.io/badge/platform-Windows%2010%20%7C%2011%20x64-lightgrey)
![PowerShell](https://img.shields.io/badge/PowerShell-5.1%2B-blue)

---

## 这是什么

微软官方的 Win10/Win11 ISO 里，`sources\install.wim` 通常有 4–6 GB，超过单层 DVD 的 4.38 GiB。
本工具把它拆成多个 `.swm` 分卷，每卷独立成一张可启动光盘：

| 光盘 | 内容 |
|---|---|
| `disc1` | 完整引导环境 + `install.swm` + `收集分卷.cmd` |
| `disc2..N` | 完整引导环境 + `install2.swm` … |

装完是**同一个** Windows 系统，不是每张盘一个版本。

## 为什么这样做

早期版本内置第三方 PE 环境来自动装机，但遇到两个硬问题：

1. **UEFI 引导不稳定**——PE 的 EFI 引导链在多种固件下报 `Not Found`
2. **注入机制脆弱**——隐藏窗口、延迟展开、盘符遍历、PE 无 C 盘等大量环境细节

现在的做法是**完全复用官方引导环境**：不改引导记录、不注入脚本，产物与官方 ISO 同构，
因此 BIOS 与 UEFI 双固件天然兼容。

## 快速开始

### 图形界面（推荐）

双击 `CoolIso.exe`，三步即可：

1. **Windows 官方镜像** → 浏览… 选 `.iso`
2. **输出位置** → 浏览… 选目录
3. **单盘上限**（默认 4.38 GiB = 单层 DVD-R）→ 点「开始拆分」

首次运行会请求管理员权限。界面用 WinUI3 实现，运行中可看阶段进度、产物与实时日志，
完成后给出自检结果与装系统引导。

### 命令行

```powershell
# 便携版脚本：双击 开始.cmd，按提示输入路径
# 或直接用 PowerShell（需管理员权限）
.\Build-SplitDiscs.ps1 -SourceIso "D:\win10.iso" -OutputDir "D:\out"
```

可选参数：

| 参数 | 说明 | 默认 |
|---|---|---|
| `-DiscSizeGiB` | 单盘容量上限 | `4.38`（DVD-R） |
| `-FileSizeMiB` | 手动指定分卷大小 | 自动计算 |
| `-WorkDir` | 中间文件目录 | `<输出目录>\_work` |
| `-KeepWork` | 保留中间文件 | 关闭 |

## 安装流程

```
1. 用 disc1 启动 → Windows 安装程序语言页
2. 按 Shift+F10 打开命令行
3. 运行光盘根目录的 收集分卷.cmd
4. 按提示逐张换盘，每张按 R 继续
5. 收齐后自动执行 setup /InstallFrom 开始安装
```

X: 是内存盘，空间不足时可指定硬盘目录：

```
收集分卷.cmd /W:D:\_swm
```

### 为什么要手动收集分卷

微软官方文档明确说明：

> Applying split image (.swm) files is only supported when **all of the .swm files are in the same folder**.
> This means for DVD deployment, you'll need to copy the files over to the destination PC before you can use Windows Setup.

Win10/11 的安装程序**不会**像 Win7 那样提示「插入下一张盘」。所以必须先收集再安装。

参考：[Microsoft Learn — Split a Windows image file to span across multiple DVDs](https://learn.microsoft.com/windows-hardware/manufacture/desktop/split-a-windows-image--wim--file-to-span-across-multiple-dvds)

## 体积约束

存在两个不同的上限，容易混淆：

| 约束 | 数值 | 原因 |
|---|---|---|
| 单文件硬上限 | **4.00 GiB** | ISO9660 的 extent 长度是 32 位（ECMA-119 §9） |
| 单盘上限 | **4.38 GiB** | DVD-R 实际可用容量 |

默认按 4.38 GiB 规划，同时保证每个 `.swm` 不超过 4.00 GiB。

## 技术要点

产物必须是 **UDF 1.02** 文件系统，这是两个关键实测结论：

**1. 官方 ISO 靠 UDF 引导**

官方 ISO 是 ISO9660 + UDF 双文件系统。实测其 **ISO9660 主卷根目录只有一个 `README.TXT`**，
`bootmgr`、`efi`、`sources` 全在 UDF 树里。`etfsboot.com` 是靠 UDF 找到 `BOOTMGR` 的。

**2. UDF 版本必须是 1.02（NSR02）**

| UDF 修订 | 识别序列 | 结果 |
|---|---|---|
| **1.02** | **NSR02** | ✅ 引导成功 |
| 2.01 | NSR03 | ❌ `CDBOOT: Couldn't find BOOTMGR` |

**3. 需要手动补 EFI 引导项**

Windows 内置的 IMAPI2 只能写一条引导项。官方 ISO 有 BIOS + EFI 两条，
因此生成后需追加 EFI 段头与条目，并重算校验和。

详见 [docs/PDR.md](docs/PDR.md)。

## 验证状态

| 项目 | Win10 22H2 | Win11 26H2 |
|---|---|---|
| 分盘构建 | ✅ 2 盘 | ✅ 3 盘 |
| BIOS 引导项 | ✅ | ✅ |
| EFI 引导项 | ✅ | ✅ |
| El Torito 校验和 | ✅ `0x0000` | ✅ `0x0000` |
| UDF 1.02 | ✅ NSR02 | ✅ NSR02 |
| 体积 ≤ 4.38 GiB | ✅ | ✅ |
| **BIOS 实测引导** | ✅ 进安装程序 | — |
| **UEFI 实测引导** | ✅ 进安装程序 | ✅ 引导链成功 |

UEFI 实测使用 QEMU + OVMF（edk2 参考实现）。本机 VMware 的 UEFI 读不到虚拟光驱、
Hyper-V Gen2 无法引导任何 ISO（连微软官方 ISO 都失败），均属虚拟化环境限制。

## 环境要求

- Windows 10 / 11 x64
- **管理员权限**（挂载 ISO、调用 DISM）

**图形界面版**：无需安装 .NET、无需安装 Windows App SDK —— 运行时随包携带（自包含发布）。

**命令行版**：只需 Windows 自带的 PowerShell 5.1。

全部依赖都是 Windows 内置组件：`Dism.exe`、`IMAPI2FS`（COM）、PowerShell。

## 项目结构

```
├── src/CoolIso.App/        WinUI3 图形界面（C#）
│   ├── Views/              四态视图：待机 / 运行 / 完成 / 失败
│   ├── ViewModels/         状态机与数据绑定
│   ├── Services/           脚本驱动、事件解析、ISO 探测、提权
│   ├── Themes/             设计令牌与控件样式（浅色/深色）
│   └── DemoData.cs         --demo 截图/布局验证用
├── tools/                  核心脚本（GUI 与命令行共用）
│   ├── Build-SplitDiscs.ps1      主入口（6 步流程）
│   ├── Build-UdfDualBoot.ps1     IMAPI2 生成 UDF + 补 EFI 引导项
│   ├── New-UdfIso.ps1            纯 IMAPI2 UDF 生成
│   ├── ComStreamHelper.cs        COM IStream 落盘
│   ├── 收集分卷.cmd               分卷收集 + 启动安装（UTF-8 源）
│   ├── 收集分卷_GBK.cmd           同上，GBK 编码（打包用）
│   └── DiscProbe/                构建与校验工具
├── build/
│   └── Build-Portable.ps1   生成便携版发布包（GUI + 脚本版）
├── docs/
│   ├── PDR.md               设计文档：技术发现、坑位、决策
│   ├── ROUTE-CHANGE.md      路线变更说明
│   └── ui-mockups/          界面设计稿与渲染/校验脚本
└── legacy/                  历史代码（旧 WPF 界面 + 第三方 PE 路线）
```

`legacy/` 里是早期基于第三方 PE 自动装机的实现（C# WPF 界面），
已被当前路线取代，仅作存档保留。相关第三方许可说明见 `legacy/NOTICE-FirPE.md`。

## 界面设计

界面走 WinUI3 原生风格：32px 自绘标题栏、8px 窗口圆角、半透明卡片、
Segoe UI Variable 字阶、Mica 材质，浅色/深色双主题。

同一个窗口内四态切换，不跳转、不弹二级窗：

| 态 | 内容 |
|---|---|
| 待机 | 三张设置卡 + 底部命令栏 + 产物预览 |
| 运行 | 左：百分比 / 阶段清单 / 计时；右：产物进度 + 实时日志 |
| 完成 | 产物清单 + 下一步装系统引导 + UDF/BIOS/EFI/体积四项自检 |
| 失败 | 原因（含错误码）、卡在哪一步、中间文件是否保留、日志高亮 |

设计稿与渲染脚本见 [docs/ui-mockups](docs/ui-mockups/README.md)。

## 更新日志

见 [CHANGELOG.md](CHANGELOG.md)。

## 已知限制

- **未在真实光盘上完成换盘安装**：用 ISO 模拟验证到引导阶段
- **Win11 未走到图形界面**：TCG 软件模拟下 PE 加载极慢，引导链已证明成功
- 单套盘最多支持 9 个分卷（脚本按单数字编号判断）

## 许可

[MIT License](LICENSE)
