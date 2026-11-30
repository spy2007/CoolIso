# Hyper-V 切换与 UEFI 验证准备

日期：2026-11-30
状态：**Hyper-V 已启用，等待重启；重启后一条命令即可完成验证。**

---

## 1. 为什么要换 Hyper-V

VMware Workstation 的 UEFI 固件**读不到 IDE 光驱**（v1.0 R16 已记录），导致 PDR V3 要求里的
UEFI 启动路径一直无法验证。Hyper-V 的 **Gen2 是纯 UEFI**，且光驱走 SCSI，正好补上这个空白。

## 2. 已完成的动作

| 动作 | 结果 |
|---|---|
| 停止 VMware 全部进程与服务 | ✅ |
| 启用 `Microsoft-Hyper-V-All`（含管理工具与 PowerShell 模块） | ✅ 17 秒完成，`RestartNeeded=True` |
| 确认 `hypervisorlaunchtype` | `Auto` |
| 编写 UEFI 支持的双固件 Hook | ✅ `HookGen` 新增 GPT+ESP 分支 |
| 构建 UEFI 版 disc1 | ✅ `C:\vmiso\disc1-uefi.iso`（6743 MiB，含 4 分卷） |
| 编写一键验证脚本 | ✅ `tools/hv-verify.ps1` |

## 3. 顺带证实的结论（重要）

**启用 Hyper-V 后，VMware Workstation 立即无法启动虚拟机**，报：

```
无法打开内核设备 \\.\Global\vmx86: 系统找不到指定的文件
未能初始化监视器设备
```

这是 VMware 与 Hyper-V 争用 VT-x 的典型冲突。**两者不能同时用**——
本机今后跑虚拟机请统一用 Hyper-V（或关闭 Hyper-V 回到 VMware）。
这也是本次切换的一个既成事实，非配置错误。

## 4. Hook 的双固件支持（本次新增）

`HookGen` 生成的脚本会先识别固件类型，再分派分区与引导方案：

```bat
rem  PEFirmwareType: 1=BIOS, 2=UEFI
set "FW=BIOS"
for /f "tokens=3" %%a in ('reg query "...\Control" /v PEFirmwareType 2^>nul') do set "FWTYPE=%%a"
if defined FWTYPE if "!FWTYPE!"=="0x2" set "FW=UEFI"
```

| 固件 | 分区方案 | 写引导 |
|---|---|---|
| **BIOS** | MBR + 500MB 活动主分区 `S:` + 主分区 `W:` | `bcdboot /f BIOS` → `bootsect /nt60 S: /mbr /force` → `diskpart active` |
| **UEFI** | GPT + 300MB ESP(FAT32) `S:` + 16MB MSR + 主分区 `W:` | `bcdboot /f UEFI`（无需 bootsect / active） |

**两者不可混用**：MBR 分区在纯 UEFI 固件下根本无法启动，反之亦然。

## 5. 重启后如何继续

重启后（`vmms` 自动启动），在工作区执行：

```powershell
.\tools\hv-verify.ps1
```

该脚本会：检查 Hyper-V 就绪 → 构建 UEFI disc1 → 创建 Gen2 VM（关 Secure Boot）
→ 启动并轮询 OCR → 从硬盘重启确认进入 Windows OOBE。

若已有 ISO 想跳过构建：

```powershell
.\tools\hv-verify.ps1 -SkipBuild -IsoPath C:\vmiso\disc1-uefi.iso
```

### 关键参数说明

- **Secure Boot 必须关闭**：FirPE 的 `bootmgr` 未由微软 UEFI CA 签名，开启会被固件拒绝
  （对应 PDR R23：`UEFI CA_2011` 已于 2026-06 过期）。
- **内存 4 GB**：PE 的 `X:` 是内存盘，多盘模式要把分卷收到 `W:` 而非内存盘；
  4 GB 足够缓存与验证。

## 6. 重启后需要观察的验收点

| 编号 | 验收项 | 期望 |
|---|---|---|
| V3 | disc1 UEFI 可引导 | 进 FirPE 桌面 |
| V10 | 钩子注入 | 自动弹出安装窗口并执行 |
| — | 固件识别 | 日志出现 `[2] 固件 = UEFI` |
| — | GPT+ESP 分区 | 日志 `[3c] 分区完成`，`S:` 为 FAT32 ESP |
| — | DISM 多分卷 | `[5b] DISM err=0` |
| — | bcdboot UEFI | `[6d] bcdboot UEFI err=0`，`bootmgfw.efi OK` |
| V4 | 端到端 | 重启后进入 Windows OOBE |

## 7. 已知风险

- **Hyper-V Gen2 UEFI 下 FirPE 能否引导**：FirPE 的 EFI 引导链基于微软 `bootmgr.efi`
  + `BOOT\BCD`，理论上通用；但 Hyper-V 的 UEFI 实现较严格，若失败需考虑：
  1. 关闭 Secure Boot（脚本已做）
  2. 检查 El Torito EFI 条目是否被正确识别（已逐字节验证）
  3. 必要时改用 `\EFI\BOOT\BOOTX64.EFI` 直引导
- **重启会中断当前 DSH 会话**：工作区文件已全部留存，重启后重新打开即可继续。
