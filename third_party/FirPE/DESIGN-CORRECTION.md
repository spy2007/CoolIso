# ⚠️ 关键设计修正：disc1 必须采用「混合引导环境」

日期：2026-11-29
触发：M3 端到端组装时发现 **FirPE ISO 不含 `sources\setup.exe`**，PDR v3.0 的 D2 路线存在设计缺口。
结论：**disc1 = Windows 官方引导环境（含 sources\setup.exe）+ FirPE 的 `\FirPE\` 接口钩子**，而不是"FirPE 整盘 + 分卷"。

---

## 1. 事实

| 事实 | 证据 |
|---|---|
| **FirPE ISO 无 `sources` 目录，无 `setup.exe`** | 实测：根目录仅 `BOOT/ EFI/ BOOTMGR BOOTMGR.EFI GRLDR VENTOY.DAT`；全盘搜索 `setup.exe` 无结果 |
| FirPE 是**纯维护 PE**，不含 Windows 安装程序文件集 | 与 FirPE 定位一致（维护/装机工具箱，装机靠 EasyRC/CGI/WinNTSetup 等第三方工具） |
| Windows 官方 ISO **有** `sources\setup.exe`（294,312 B）与完整引导环境 | 实测 `bootmgr`、`bootmgr.efi`、`boot\bcd`、`boot\boot.sdi`、`boot\etfsboot.com`、`efi\microsoft\boot\efisys_noprompt.bin` 全部存在；`sources\` 173 文件 / 6527 MiB |

---

## 2. 为什么原 D2 路线不成立

PDR v3.0 的 D2 写的是：

> "disc1 开机进入 FirPE → FirPE 桌面阶段自动拉起光盘 `sources\setup.exe`（经典安装程序）"

**前提是那张盘上存在 `sources\setup.exe`。** 若拿 FirPE ISO 当基底，盘上根本没有这个文件，脚本必然找不到目标，表现为"进 PE 后什么都没发生"。

---

## 3. 修正后的架构

### 3.1 disc1 组成（修正）

```
disc1-boot.iso =
    Windows 官方引导环境            ← 提供 bootmgr / BCD / boot.sdi / etfsboot.com / efisys.bin
  + sources\（setup.exe 及其依赖）   ← 经典安装程序本体（★ 关键，FirPE 没有）
  + sources\install.swm             ← 第一分卷
  + \FirPE\（Hooks + config.ini）    ← 由 FirPE 提供的接口钩子机制
```

**等等** —— 这里有个矛盾必须点明：`\FirPE\` 的 Hook 只有在 **FirPE 自己的 PE 内核**启动后才会执行（`pecmd.ini` 里调用 `WinPE_Hook`）。
若 disc1 用 Windows 官方 `boot.wim` 启动，则 `\FirPE\` 目录**不会被读取**。

因此有两条互斥的可行路线：

### 3.2 路线 R-A：官方 PE + 注入 winpeshl.ini（不需要 FirPE）

```
disc1 = Windows 官方引导环境 + sources\（setup.exe 等）+ install.swm
        改 boot.wim 索引 2，写 Windows\System32\winpeshl.ini：
            [LaunchApps]
            %SYSTEMDRIVE%\sources\setup.exe
```

- ✅ 与官方安装介质同构，`setup.exe` 的依赖（DLL、语言包、`sources\` 数据）天然齐全
- ✅ 这正是 v1.0 已实现并验证的方案（`BootWimPatcher.cs`，V9 曾通过）
- ❌ 用不上 FirPE，等于**放弃 D7 的"内置 FirPE"原则**
- ❌ 需要改 boot.wim（R27 的镜像修改风险回来了）

### 3.3 路线 R-B：FirPE 引导 + 用 PE 内工具装（推荐，符合 D7）

```
disc1 = FirPE 完整引导环境 + sources\install.swm + \FirPE\Hooks
        钩子不拉 setup.exe（盘上没有），而是调用 FirPE 自带的装机工具：
            EasyRC / CGI / WinNTSetup / Dism++
        参数指向 sources\install.swm
```

- ✅ 符合 D7（内置 FirPE）、D12（PE 负责引导）、不改 PE 二进制（P-A）
- ✅ FirPE 自带 EasyRC（支持 WIM/SWM/ESD）与 CGI，`common.cmd` 里甚至有现成的 `AutoInstallSystem` 函数
- ❌ **不是** D2 的"经典 setup 换盘"，而是"PE 内一次装完" → 实为 **D3 兜底方案**，不是 D2

### 3.4 路线 R-C：FirPE 引导 + 从 disc1 直接调 setup.exe（需把安装程序文件集也放进 disc1）

```
disc1 = FirPE 引导 + Windows 引导环境文件 + sources\（setup.exe 全套）+ install.swm + \FirPE\Hooks
        钩子拉 sources\setup.exe
```

- ✅ 符合 D7，且保留 D2 的"经典 setup 换盘"体验
- ❌ disc1 体积暴涨：`sources\` 光 setup 依赖就有数百 MiB（`sources\` 共 6527 MiB，其中 install.wim 5599 MiB；非映像部分约 900 MiB）
- ❌ 与 4.38 GiB 单盘容量冲突：引导环境 1143（FirPE）+ 900（setup 依赖）+ 分卷 → 分卷只剩约 2.3 GiB，盘数明显增加
- ❌ 两套引导环境（FirPE 的 BCD + 官方的 BCD）需合并，复杂度高

---

## 4. 决定

**采用 R-B：FirPE 引导 + PE 内装机工具一次装完（即 D3 转正）。**

理由：
1. **FirPE 根本不含 setup.exe**，R-A 等于放弃内置 FirPE 的全部价值，与 D7 冲突。
2. R-C 体积不可接受（引导环境挤占分卷空间，盘数上升，用户体验变差）。
3. R-B 用 FirPE 自带工具，**天然支持 SWM 分卷**，且 `common.cmd` 已有 `AutoInstallSystem` 现成实现可借鉴。
4. **D2（经典 setup 换盘）本身是 PDR 中风险最高、从未验证过的假设**（V1 一直待做，"分卷必须安装前位于同一文件夹"是微软文档明示的约束）。R-B 绕开这个不确定性。

**这意味着 D2/D3 的关系发生反转：D3（PE 内逐盘收集分卷 → 一次装完）为主路径，D2 不再是目标。**

---

## 5. 对 PDR 的修订要求

| 项 | 原 | 新 |
|---|---|---|
| D2 | 以经典 setup 换盘为设计目标 | **降级**：不再是目标，仅在 R-C 未来可选 |
| D3 | V1 不成立时的兜底 | **转正为主路径** |
| D12 | PE 仅负责引导，交给 setup 换盘 | 改为：**PE 负责引导 + 用 PE 内工具完成安装** |
| FR6 | 注入脚本拉起 `sources\setup.exe` | 改为：注入脚本调用 FirPE 装机工具并指向 `sources\install.swm` |
| FR12 | 换盘说明按 D2 文案 | 改为 R-B 流程文案 |
| V1 | 验证经典 setup 换盘 | **作废**（不再依赖该行为） |
| 新增 | — | 验证 FirPE 内装机工具能否直接吃 SWM 分卷完成安装 |

---

## 6. 待验证（R-B 的关键前提）

1. FirPE 的 EasyRC / CGI 能否**直接以 `install.swm` 为源**完成安装（EasyRC 配置里有 `WimCore` 选项，支持 wimlib-Imagex / Dism 核心，理论上支持 SWM）。
2. 多张盘时，如何把 disc2..N 的分卷**收集到硬盘同一目录**（这是 PE 内脚本要解决的问题，也正是原 D3 的设计）。
3. 目标机分区选择：是完全自动（危险）还是弹出 EasyRC 图形界面让用户确认（更安全、更符合"个人自用工具"的定位）。

> 结论：**这三点验证完，才算真正确定 disc1 的最终形态。** 在此之前不应再按 D2 写死实现。