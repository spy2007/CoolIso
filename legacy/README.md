# legacy/ — 历史代码存档

本目录是项目早期实现的存档，**已被当前路线取代**，不参与构建，不随发布包分发。

保留原因：记录技术演进过程，以及早期遇到的坑位与解法，供参考。

---

## 1. 旧路线是什么

早期方案是「内置第三方 PE + 自动装机脚本」：

```
disc1 启动 FirPE → \FirPE\Hooks\afterDesktop.cmd
  → 按固件类型分区（BIOS: MBR / UEFI: GPT）
  → 收集各盘分卷到 W:\_swm
  → DISM /Apply-Image /SWMFile:install*.swm
  → bcdboot + bootsect 写引导
  → wpeutil reboot
```

这套流程在 BIOS 下**装机成功**（Win10 22H2 实测到 OOBE），但有两个硬问题：

1. **UEFI 引导始终失败**：PE 的 EFI 引导链在 OVMF / VMware UEFI 下均报
   `failed to load ... Not Found`，而微软官方 ISO 在同样环境正常。
2. **注入机制脆弱**：需要处理隐藏窗口、延迟展开、盘符遍历、PE 无 C 盘、
   内存盘容量等大量环境细节，每个都是坑。

## 2. 为什么放弃

当前路线（见 [README](../README.md)）改为**完全复用官方引导环境**：

| 项 | 旧路线 | 当前路线 |
|---|---|---|
| 引导环境 | 内置 FirPE，需注入 Hooks | **原样复用官方引导记录** |
| 自动装机 | 脚本自动分区 + DISM | **官方 setup + 手动收集分卷** |
| UEFI 兼容 | ❌ 未通过 | ✅ 已通过 |
| 技术风险 | 高 | 低 |
| 第三方依赖 | 强绑定 FirPE | **无** |

关键发现：官方 ISO 是 ISO9660 + UDF 双文件系统，且**文件实际在 UDF 树里**
（ISO9660 主卷根目录只有一个 `README.TXT`）。旧路线的自研写入器只实现
ISO9660+Joliet，因此 UEFI 固件找不到 `\EFI\BOOT\BOOTX64.EFI`——这才是失败的根因。

## 3. 目录内容

| 路径 | 说明 |
|---|---|
| `src-wpf/` | C# WPF 图形界面（.NET 8）。含自研 `Iso9660Writer`（ISO9660+Joliet+El Torito）与 `ElToritoExtractor` |
| `tests/` | 单元测试（ISO 写入器、布局规划）与 E2E 测试 |
| `tools-debug/` | 历史调试脚本：虚拟机控制、截图 OCR、VNC 客户端、QEMU 按键注入、各类一次性验证工具 |
| `third_party-FirPE/` | FirPE 相关的许可与资产登记 |
| `PDR-v1.0.md` | 最初的设计文档 |
| `PRD-v2.0-FirPE.md` | 引入 FirPE 后的设计文档 |
| `PDR-v3.0.md` | 双固件双内核方案的设计文档 |
| `界面结构设计.md` | WPF 界面的设计稿 |
| `NOTICE-FirPE.md` | 第三方组件许可声明 |
| `原始命令备忘.txt` | 最初那条 `Dism /Split-Image` 命令的备忘 |

## 4. 第三方许可

`third_party-FirPE/` 与 `NOTICE-FirPE.md` 记录了早期方案对
[FirPE](https://firpe.cn) 的使用。FirPE 的授权限定为**非盈利、非商业用途**。

**当前路线不再包含或依赖 FirPE**，发布包中不含任何 FirPE 组件。
这些文件仅作为历史记录保留在本目录。

## 5. 仍可复用的部分

`src-wpf/Core/Iso/Iso9660Writer.cs` 和 `ElToritoExtractor.cs` 是自研的
ISO9660 写入器与 El Torito 提取器，逻辑本身可用（83 个单元测试通过）。
当前路线没有使用它们（改用 IMAPI2 生成 UDF），但如果将来需要
纯托管实现 UDF，这两个文件是有价值的起点。
