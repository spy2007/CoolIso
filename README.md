# ISO Splitter — Windows 镜像拆分工具

> **此作品修改自 FirPE** — <https://firpe.cn>
>
> 本工具内置 [FirPE](https://firpe.cn) 作为引导环境（PE）。FirPE 的授权限定为**非盈利、非商业用途**，
> 本项目为**免费、非商业的开源项目**，据此使用并履行署名义务。

把一张装不进单张 DVD 的 Windows 10 / Windows 11 官方 ISO，拆分成**多张各自小于设定体积的可启动 ISO**，
通过**分卷换盘**的方式安装**同一个** Windows 系统。

---

## 这是什么

微软官方的 Win10/Win11 ISO 里，`sources\install.wim` 通常有 5–6 GB，超过单层 DVD 的 4.38 GiB。
本工具把它拆成多个 `install.swm` 分卷，每卷独立成一张可启动光盘：

| 光盘 | 内容 | 用途 |
|------|------|------|
| `disc1` | FirPE 引导环境 + `install.swm` | 开机进 PE，自动拉起经典安装程序 |
| `disc2..N` | 仅本盘分卷 `install2.swm` … | 安装过程中按提示换盘 |

安装时依次插入光盘，装完是**同一个**系统，不是每张盘装一个版本。

## 三步使用

1. 选择 Windows 官方镜像（`.iso`，可拖放）
2. 选择输出目录
3. 选择引导内核，点击开始

## 引导内核（按机型自选）

内置两种 FirPE 内核，拆分时由用户选择：

| 选项 | 内核 | 适用 |
|------|------|------|
| **兼容（默认）** | FirPE V1.9.x · Win11 23H2 | 2010–2019 主流旧机；**含缺少 SSE4.2 指令集的 x64 CPU** |
| **新硬件** | FirPE V2.1.x · Win11 25H2 | 2020 年后新平台、新 NVMe/VMD/网卡 |
| 手动指定 | 用户自备 FirPE ISO | 想自行升级 PE，或用精简发行版 |

> **不支持 Win03PE**：它是 32 位环境，无法安装 64 位 Win10/Win11。
> 需要照顾的"旧机型"是指 **x64 但缺少 SSE4.2 的 CPU**，由 23H2 内核覆盖。

## 系统要求

- Windows 10 / 11 x64（拆分端）
- 目标机器：支持 BIOS(Legacy) 或 UEFI 启动
- 管理员权限（调用 DISM、挂载镜像）
- .NET 8 运行时（或使用自包含发布版）

## 体积约束（重要）

存在两个不同的上限，容易混淆：

| 约束 | 数值 | 原因 |
|------|------|------|
| **单文件上限** | **4.00 GiB**（4,294,967,295 字节） | ISO9660 目录记录的 extent 长度是 32 位字段（ECMA-119 §9）。每个 `installN.swm` 都不能超 |
| **单张盘容量** | **4.38 GiB** | 单层 DVD-R 标称 4.7 GB（十进制），实际可用约 4.38 GiB |

界面里填的是**盘容量**（默认 4.38 GiB）；分卷大小由程序按 `盘容量 − PE 引导环境 − 结构开销` 自动算出，
并再受 4.00 GiB 硬上限截断。

## 构建

```powershell
# 需要 .NET 8 SDK
dotnet build src\IsoSplitter\IsoSplitter.csproj -c Release

# 自包含单文件发布
dotnet publish src\IsoSplitter\IsoSplitter.csproj -c Release -r win-x64 --self-contained `
  -p:PublishSingleFile=true
```

## 仓库结构

```
LICENSE                      MPL-2.0（本项目自有代码）
NOTICE                       第三方组件许可汇总
third_party/FirPE/           内置 PE 的来源、校验值、授权与许可文本
  SOURCE.md                  ← 版本、下载 URL、SHA-256（锁定基线）
  AUTHORIZATION.md           FirPE 授权条款原文与履约说明
  LICENSE                    MPL-2.0 文本
src/                         主程序（WPF）
tests/                       单元测试 / 端到端测试
tools/                       资产获取、注入脚本生成、ISO 引导信息解析
PDR-v3.0.md                  产品决策记录（当前基准）
界面结构设计.md               界面结构设计
```

## PE 资产不在仓库里

按 [PDR v3.0 §4.4](PDR-v3.0.md) 与 GitHub 仓库体积惯例，**二进制不进 Git**：

- 仓库只记录**版本号 + 下载 URL + SHA-256**，见 [`third_party/FirPE/SOURCE.md`](third_party/FirPE/SOURCE.md)
- 获取与校验：[`tools/Get-FirPeAssets.ps1`](tools/Get-FirPeAssets.ps1)
- Release 附件同样受 **单文件 2 GiB** 限制，完整版（双内核）需拆成多个附件

## 第三方声明

见 [NOTICE](NOTICE)。要点：

- 内置的 **FirPE** 遵循 **MPL-2.0**，并受其**「非盈利非商业用途」**授权限制；
  Edgeless 团队保留随时收回授权之权利。
- 本项目**免费、非商业**；不得用于商业用途。
- 修改自 FirPE 的署名要求已在本文件顶部与界面「关于」中履行。

## 免责声明

- 本工具涉及**磁盘分区、引导扇区与系统部署**，**误用会导致数据丢失**。请先备份，先在小容量测试镜像上验证。
- 拆分的对象应为**你合法持有的微软官方镜像**。Windows 的授权归微软所有，本项目不分发任何 Windows 镜像。
- 内置 PE 归 FirPE / 其上游作者所有，本项目仅按授权聚合分发，不对其内容作任何担保。
- 软件按 **MPL-2.0 §6/§7** 以"现状"提供，**不附带任何明示或暗示担保**；使用风险由使用者自行承担。

## 许可

本项目自有代码采用 **Mozilla Public License 2.0**，全文见 [LICENSE](LICENSE)。
内置 FirPE 部分保持其原始授权，单独存放于 [`third_party/FirPE/`](third_party/FirPE/)。

## 文档

- [PDR-v3.0.md](PDR-v3.0.md) — 产品决策记录（需求、验收、风险的唯一基准）
- [界面结构设计.md](界面结构设计.md) — 界面结构设计
- 历史：[PDR.md](PDR.md)（v1.0）、[PRD-v2.0-FirPE.md](PRD-v2.0-FirPE.md)（v2.0），已存档