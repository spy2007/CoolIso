# FirPE 资产来源与校验基线

> **本文件是内置 PE 的唯一权威清单。** 任何 PE 资产的版本、来源与校验值变更，都必须先改本文件。
> 对应 PDR v3.0：D11（双内核）、D16（溯源）、NFR7（可复现）、R25（供应链）。

## ⚠️ 状态：待填写（M0 收尾动作）

下列 `TODO` 项**必须在打第一个 Release 之前填完**，否则不满足 PDR V11 验收。
填写方法见文末 [§4 校验流程](#4-校验流程)。

---

## 1. 官方来源

| 项目 | 内容 |
|------|------|
| 官网（唯一可信） | <https://firpe.cn> |
| 版本发布页 | <https://firpe.cn/page-247/> |
| 帮助文档 | <https://docs.firpe.cn/> |

> **安全提示（PDR R25）**：FirPE 官方明确警示网络上存在**假冒 FirPE 网站（经核实为银狐病毒）**。
> 只从 `firpe.cn` 获取，不要用搜索引擎的广告位或第三方"高速下载站"。
> 本仓库只记录校验值，**不托管 PE 二进制**。

## 2. 内核资产清单

### 2.1 兼容内核（默认）

| 字段 | 值 |
|------|-----|
| 用途 | 旧机型；含缺 SSE4.2 的 x64 CPU |
| FirPE 版本 | `TODO` 例：`V1.9.3`（Win11 23H2 内核） |
| 文件名 | `TODO` 例：`FirPE-V1.9.3.iso` |
| 下载页 | `TODO`（`firpe.cn` 上的具体页面 URL） |
| 文件大小 | `TODO` 字节 |
| **SHA-256** | `TODO` |
| 获取日期 | `TODO` |
| 内含 PE 内核路径 | `TODO` 例：`boot\BOOT.WIM` 或 `sources\boot.wim`（须实测确认） |
| PE 内核 WIM 的 SHA-256 | `TODO` |

### 2.2 新硬件内核

| 字段 | 值 |
|------|-----|
| 用途 | 2020 年后新平台（新 NVMe / VMD / 网卡） |
| FirPE 版本 | `TODO` 例：`V2.1.1`（Win11 25H2 内核） |
| 文件名 | `TODO` 例：`FirPE-V2.1.1.iso` |
| 下载页 | `TODO` |
| 文件大小 | `TODO` 字节 |
| **SHA-256** | `TODO` |
| 获取日期 | `TODO` |
| 内含 PE 内核路径 | `TODO` |
| PE 内核 WIM 的 SHA-256 | `TODO` |

### 2.3 引导映像（disc1 组装的输入，PDR §7.4 / R24）

> **不要**假设引导映像等于卷内某个可见文件。必须从原 ISO 的 El Torito 引导目录读出 LBA 后原样复制。
> 用 [`tools/Read-IsoElTorito.ps1`](../../tools/Read-IsoElTorito.ps1) 生成下表。

| 内核 | 引导条目 | Platform | 映像 LBA | 扇区数 | 映像 SHA-256 |
|------|----------|----------|----------|--------|--------------|
| 兼容 23H2 | BIOS 默认项 | `0x00` | `TODO` | `TODO` | `TODO` |
| 兼容 23H2 | EFI 项 | `0xEF` | `TODO` | `TODO` | `TODO` |
| 新硬件 25H2 | BIOS 默认项 | `0x00` | `TODO` | `TODO` | `TODO` |
| 新硬件 25H2 | EFI 项 | `0xEF` | `TODO` | `TODO` | `TODO` |

校验要求：引导目录 Validation Entry 的校验和须满足**按 16 位小端字累加 ≡ 0x0000**
（v1.0 曾因按大端累加导致 BIOS 完全不读盘，见 PDR R15）。

### 2.4 引导环境体积（供 `DiscLayoutPlanner`，PDR §7.5）

| 内核 | disc1 引导环境体积（含 `\FirPE\` 接口目录与脚本） | 单盘可用分卷预算 @x=4.38 GiB |
|------|----------------------------------------------------|------------------------------|
| 兼容 23H2 | `TODO` MiB | `TODO` MiB |
| 新硬件 25H2 | `TODO` MiB | `TODO` MiB |

> 预算算法：`分卷 ≤ min(x − 引导环境 − 结构开销, 4095 MiB, 4096 MiB − 1 B)`，向下取整到 MiB。

## 3. 版本锁定策略

- **两个内核各自锁定一个具体版本**，升级需走变更流程：改本文件 → 重跑校验 → 回归 V2/V3/V12 → 提交。
- 不跟随上游"最新版"自动漂移（PDR R19：体积与引导链变化会直接改变盘数）。
- 主程序通过 `third_party/FirPE/SOURCE.md` 读取版本与校验值，实现 `PeProfileResolver`（FR7/NFR8）——
  升级 PE 不需改主程序代码。

## 4. 校验流程

```powershell
# 1) 把已下载的 ISO 放进 assets\（该目录已被 .gitignore 排除，不进仓库）
# 2) 计算校验值并写入本文件
Get-FileHash .\assets\FirPE-V1.9.3.iso -Algorithm SHA256 | Format-List

# 3) 校验下载物（自动对比本文件中登记的 SHA-256）
.\tools\Get-FirPeAssets.ps1 -Verify

# 4) 解析 El Torito 引导目录，得到 §2.3 表格
.\tools\Read-IsoElTorito.ps1 -IsoPath .\assets\FirPE-V1.9.3.iso
```

## 5. 参考（非权威，仅供交叉核对）

- 历史版本 ISO 存档镜像（第三方，**不作为分发来源**）：<https://archive.org/download/FirPE_COLLECTION_ZH-CN_ISO>
- 历史经验体积参考：FirPE 各版本 ISO 约 0.6–1.1 GiB（**仅供预估，实际以锁定版本实测为准**）