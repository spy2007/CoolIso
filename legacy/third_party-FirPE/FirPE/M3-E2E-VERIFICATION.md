# M3/M4 端到端验证报告 —— disc1 装机全链路打通

日期：2026-11-30
结论：**端到端成功。** disc1 引导 → FirPE 桌面 → 注入钩子自动执行 → MBR 分区 → DISM 多分卷应用 → bcdboot/bootsect 写引导 → 重启进入 **Windows 10 OOBE**。

---

## 1. 验证环境

| 项 | 值 |
|---|---|
| 虚拟化 | VMware Workstation Pro 17.5.2 |
| 固件 | BIOS（Legacy） |
| 磁盘控制器 | **SATA (AHCI)** ← 关键，见 §5 |
| 磁盘 | 40 GB 全新空白 |
| 内存 | 4 GB |
| 源镜像 | Win10 22H2 官方 ISO（`install.wim` 5599.9 MiB） |
| PE | FirPE V1.9.3 |
| 分卷 | 4 个 SWM，每卷 1500 MiB，共 5600 MiB |
| disc1 体积 | 6743.1 MiB（含全部分卷，用于单盘验证） |

> 验证前已按要求**从磁盘彻底清除 VMware 全部虚拟机**（17 个目录 / 44 个 .vmx / 53.6 GB），并清理 92 条会话记录与 `inventory.vmls`。

---

## 2. 最终成功证据

### 2.1 安装阶段（Hook 日志）

```
[5b] bootsect err=0
DiskPart 版本 10.0.22621
磁盘 0 现在是所选磁盘。
分区 1 现在是所选分区。
DiskPart 将当前分区标为活动。
[5c] active err=0
[6] 自检:
  ntoskrnl OK
  registry SYSTEM OK
  winload OK
  bootmgr OK
  BCD OK
==== 安装完成 ====
```

### 2.2 启动阶段

从硬盘启动后进入 **Windows 10 区域设置（OOBE 首屏）**：
> “让我们先从区域设置开始。这样对吧?”
> 中国 / 智利 / 泽西岛管区 / 直布罗陀 …

### 2.3 引导结构保真（每轮构建都校验）

```
PASS  校验和 0x0000
PASS  条目数一致 2 -> 2
PASS  [0] 引导映像逐字节一致  4096 字节 sha256=F425E135AAC26B55…
PASS  [1] 引导映像逐字节一致  512 字节 sha256=9E4E2C4F7DD18188…
==> 引导结构完全保真
```

---

## 3. 本轮修复的缺陷清单（全部为实测发现）

| # | 缺陷 | 症状 | 修复 |
|---|---|---|---|
| **B1** | 写入器给文件名加 `;1` 版本后缀 | FirPE 报"WinPE 引导失败" | 去掉 `;1` |
| **B2** | 目录名 `ZH-CN` 被替换成 `ZH_CN` | 同上 | 白名单加入 `-` 与 `.` |
| **B3** | 强制 8.3 截断，`afterDesktop.cmd` → `AFTERDES.CMD` | **Hook 永不执行** | 改为 ISO9660 **Level 2**（单名最长 31） |
| **B4** | `HasBootDescriptor` 未含原样引导模式 | 引导目录错位到 LBA 18 | 加入 `HasRawBoot` |
| **B5** | 多出 Joliet + 伪 UDF 描述符 | 与源结构不符 | 增加 `--no-joliet` / `--no-udf` |
| **B6** | 参数解析循环 `i < Length-1` | 末尾开关被静默忽略 | 改为 `i < Length` |
| **B7** | Hook 在隐藏窗口运行 | 用户"看不到任何反应" | 复制到本地短路径后 `start` 重启 |
| **B8** | `%~d0` 取的是 X: 而非光驱 | 找不到分卷 | 遍历所有盘符找 `sources\install.swm` |
| **B9** | `%DISC%` 在 `for` 循环后取旧值 | 同上 | 改用 `!DISC!` 延迟展开 |
| **B10** | 中间文件放 `C:\` | PE 无 C: 盘，`md` 失败 | 改放 `%TEMP%` / `W:\` |
| **B11** | 只给 `install.swm` | DISM 报 **1812**，装出的系统 `0xc000000f` | 收齐全部分卷再 DISM |
| **B12** | 分卷复制到 X: 内存盘 | "内存不足" | 收到 `W:\_swm`（硬盘） |
| **B13** | 缺 `bootsect /mbr` | BIOS 报 **Operating System not found** | 补 `bootsect /nt60 S: /mbr /force` |
| **B14** | MBR 下用 `bcdboot /f ALL` 到 ESP | BIOS 固件不读 ESP | 改 `/f BIOS` 到活动主分区 `S:` |
| **B15** | `if not !X!==0` 语法错 | 总是误判失败 | 改 `if not "!X!"=="0"` |

---

## 4. Hook 流程（最终版）

```
0) 从隐藏窗口迁移到可见窗口
     copy 自身到 %SystemRoot%\_isosplit.cmd → start
1) 定位 disc1：遍历 D..Z 找 sources\install.swm
2) 分区：diskpart → MBR，500MB 主分区 S:(active) + 剩余主分区 W:
3) 收分卷：
     单盘模式 → 直接 WORK=!DISC!\sources（不复制）
     多盘模式 → 逐盘复制到 W:\_swm（硬盘，非内存盘）
4) DISM /Apply-Image /SWMFile:install*.swm /ApplyDir:W:\ /Index:N
5) 写引导：bcdboot /s S: /f BIOS → bootsect /nt60 S: /mbr /force → diskpart active
6) 清理 W:\_swm（多盘模式）+ 自检 5 项
7) pause → wpeutil reboot
```

---

## 5. 重要运维结论：磁盘控制器

| 控制器 | 结果 |
|---|---|
| **LsiLogic (scsi0)** | 安装全部成功，但启动 **INACCESSIBLE_BOOT_DEVICE**（0x7B）—— Win10 映像缺 LSI 驱动 |
| **SATA / AHCI** | ✅ **完整成功进 OOBE** |

→ **验证与实机部署优先用 AHCI**。若目标机是 RAID/SCSI/NVMe，需在 DISM 后额外注入对应驱动。

---

## 6. 多盘模式的剩余风险

多盘模式（分卷分散在多张盘）逻辑已实现但**未做物理多盘验证**（本次用单盘容纳全部分卷）。

风险点：
- 换盘提示只在日志与窗口输出，用户需自行按提示插盘
- 缺少「分卷收集完成度校验」——若某张盘漏收，DISM 会报 1812
- 建议后续增加：收集完后核对 `installN.swm` 连续性

---

## 7. 复现命令

```powershell
# 1) 生成钩子
.\tools\HookGen\bin\Release\net8.0\HookGen.exe .\_build\iface --index 1 --single

# 2) 组装 disc1（需先由 pwsh 挂载源 ISO —— 子进程挂载会被沙箱阻断）
$m = Mount-DiskImage -ImagePath .\素材库\FirPE-V1.9.3.iso -PassThru
$L = ($m | Get-Volume).DriveLetter
.\tools\DiscProbe\bin\Release\net8.0\DiscProbe.exe build `
    .\素材库\FirPE-V1.9.3.iso .\_build\out `
    --mount $L --swm-dir .\_build\swm --name disc1.iso `
    --iface .\_build\iface\FirPE --no-joliet --no-udf
Dismount-DiskImage -ImagePath .\素材库\FirPE-V1.9.3.iso
```

---

## 8. 结论

**PDR v3.0 的 D3 主路径（PE 引导 + PE 内工具一次装完）已验证可行。**

- V3（disc1 可引导）：✅ BIOS 通过
- V4（端到端安装）：✅ 到 OOBE
- V10（钩子注入）：✅ 自动执行
- V12（双内核可选）：引导参数两内核一致，单内核已验通
- V13（El Torito 原样提取）：✅ 逐字节保真

待办：
- UEFI 启动实测（本机 VMware UEFI+IDE 光驱有限制，见 v1.0 R16）
- 物理多盘换盘流程
- 双内核中的 V2.1.1 完整装机验证