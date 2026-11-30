# Hyper-V 往返切换记录（回滚完成）

日期：2026-12-01
状态：**已恢复原状，等待重启生效。**

---

## 1. 恢复动作清单

| 项 | 原状 | 现状 | 结果 |
|---|---|---|---|
| `Microsoft-Hyper-V-All` 及全部子功能 | Disabled | **Disabled** | ✅ 已关闭 |
| `hypervisorlaunchtype` | Auto | **Off** | ✅ VMware 可独占 VT-x |
| HVCI（内存完整性）`Enabled` | 1 | **1** | ✅ 已恢复 |
| HVCI `WasEnabledBy` | 1 | **1** | ✅ 已恢复 |
| `EnableVirtualizationBasedSecurity` | 1 | **1** | ✅ 已恢复 |
| VMware 服务启动类型 | 自动 | **Automatic** | ✅ 已恢复 |

## 2. 已清除的 Hyper-V / 验证残留

| 路径 | 内容 | 大小 |
|---|---|---|
| `C:\hvtest` | Hyper-V VM（`disc1-hv`，含 12.9 GB vhdx） | 12.04 GB |
| `C:\vmiso` | 本轮验证产生的全部临时 ISO 与截图 | **133.7 GB** |
| `C:\vmdisc1` | VMware 验证 VM（BIOS 装机用） | 11.44 GB |
| `C:\vmfirpe` | VMware 对照 VM | 3.00 GB |
| `C:\vmshare` | VMware 共享文件夹 | — |
| `C:\vmuefi2` | VMware UEFI 测试 VM | — |
| `C:\ProgramData\Microsoft\Windows\Hyper-V` | Hyper-V 配置库 | 0.47 MB |
| `C:\Users\Public\Documents\Hyper-V` | Hyper-V 公共虚拟磁盘目录 | — |
| VMware `preferences.ini` 会话记录 | 本轮验证留下的 tab | 7 条 |

**累计释放约 160 GB**，C: 剩余空间 273.5 GB。

## 3. 保留未动

- **`素材库\`**：用户提供的 FirPE V1.9.3 / V2.1.1 原始资产（2.25 GB），未改动
- **仓库全部源码与文档**：`tools/HookGen`、`tools/DiscProbe`、`third_party/FirPE/*.md` 等
- **`_build` 下的构建中间物**：在 `.gitignore` 内，属可再生成的临时数据

## 4. 唯一未完全还原的一处（说明）

`HypervisorPlatform`（Windows 虚拟机监控程序平台）在启用 Hyper-V 之前就是 **Enabled**，
本次并未改动它，因此保持 Enabled 即为原状。

`vmms` / `vmcompute` 服务当前显示 Stopped，这是关闭功能后的正常状态；
**重启后这两个服务会随功能一起卸载**（`Get-Service vmms` 将查不到）。

## 5. 重启后的验证方法

```powershell
# 1) Hyper-V 应已不可用
Get-Service vmms -ErrorAction SilentlyContinue     # 期望：查不到
bcdedit /enum "{current}" | Select-String hypervisorlaunchtype  # 期望：Off

# 2) VMware 应能正常启动虚拟机
& "C:\Program Files (x86)\VMware\VMware Workstation\vmware.exe"
```

若 VMware 仍报「无法打开内核设备」或「未能初始化监视器设备」，说明 hypervisor 仍在运行，
需确认 `hypervisorlaunchtype` 为 `Off` 并再次重启。

## 6. 本轮验证的结论（已写入文档）

尽管环境已回滚，本轮取得的实证仍然有效：

- **disc1 在 Hyper-V (Gen1/BIOS) 上端到端装机成功 → Windows 10 OOBE**
- **同一份 disc1 在 VMware (BIOS) 上同样成功 → OOBE**
- **Hyper-V Gen2 (UEFI) 在本机无法引导任何 ISO**，连微软官方 Win10 原版都报
  `The boot loader failed` —— 属本机环境限制，与产物无关
- HookGen 已实现 BIOS/UEFI 双固件自适应（`PEFirmwareType` 分派 MBR / GPT+ESP）

详见 [M3-E2E-VERIFICATION.md](M3-E2E-VERIFICATION.md) 与 [HYPERV-SETUP.md](HYPERV-SETUP.md)。
