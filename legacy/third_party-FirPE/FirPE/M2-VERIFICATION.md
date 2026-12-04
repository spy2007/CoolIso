# M2/M3 组装验证报告（El Torito 原样提取 + disc1 组装）

日期：2026-11-29
结论：**M2 通过 —— 引导结构完全保真；M3 双内核均可组装出可引导 disc1。**
依据：PDR v3.0 §7.3/§7.4、R24、V10/V12/V13。

---

## 1. 交付的核心实现

| 文件 | 作用 |
|---|---|
| `src/IsoSplitter/Core/Iso/ElToritoExtractor.cs` | 从 PE 源 ISO **原样提取**引导目录与引导映像（按 LBA 读原始字节） |
| `src/IsoSplitter/Core/Iso/Iso9660Writer.cs`（扩展） | 新增原样引导模式：`RawBootCatalog` / `RawBiosBootImage` / `RawEfiBootImage` / `RawBiosEntryIndex` / `RawEfiEntryIndex`；`BuildBootCatalogFromRaw()` 复用原目录，仅改写 loadRBA 并重算校验和 |
| `tools/DiscProbe/Program.cs` | 验证器：`eltorito` / `build` / `verify` / `hooks` 四个命令 |

### 为什么必须"原样提取"（R24 已实证）

v1.0 曾证明官方 Windows ISO 的引导映像与卷内 `boot\etfsboot.com` 逐字节相同，故可直接引用可见文件。
**但 FirPE 的 ISO 根目录根本不存在 `ETFSBOOT.COM` / `EFISYS.BIN`** —— 引导映像只存在于引导目录区所指的 LBA 上。
若沿用旧结论，产出的是**静默不可引导**的 ISO（固件完全不读盘）。

---

## 2. 源 ISO 引导参数（两内核完全一致）

| 项 | FirPE V1.9.3 | FirPE V2.1.1 |
|---|---|---|
| 引导目录 LBA | 19 | 19 |
| 校验和字段 | `0x494C` | `0x494C` |
| 小端字累加 | **`0x0000`** ✅ | **`0x0000`** ✅ |
| Key | `55AA` | `55AA` |
| BIOS 条目 | platform `0x00`, LBA 37, 8 扇区/4096 B | 同左 |
| EFI 条目 | platform `0xEF`, LBA 39, 1 扇区/512 B | 同左 |
| BIOS 映像 SHA-256 | `F425E135…E8A6D932` | 同左（与官方 Win10 ISO 一致） |
| EFI 映像 SHA-256 | `9E4E2C4F…E5C57BA2` | 同左 |

> 两内核的 El Torito 部分来自同一套模板 → 引导目录重建逻辑可共用（PDR D11 预期成立）。

---

## 3. 组装验证结果

### 3.1 V1.9.3 内核

```
[1] 提取 El Torito: 目录 LBA 19, 条目 2, 校验和 0x0000
    BIOS 条目 #0: LBA 37, 4096 字节
    EFI  条目 #1: LBA 39, 512 字节
[2] 已加入 49 个文件（源 PE 文件树）
[3] 注入 \FirPE\{Hooks\afterDesktop.cmd, config.ini}（GBK）
[5] 写出 disc1-boot.iso: 1,198,704,640 字节 (1143.2 MiB)
```

**逐字段比对（17/17 通过）**：

| 断言 | 结果 |
|---|---|
| 产物有 El Torito 引导记录 | ✅ |
| Validation 校验和 `0x0000` | ✅ |
| 条目数 2 → 2 | ✅ |
| Validation platform `0x00` 一致 | ✅ |
| Key `55-AA` 一致 | ✅ |
| [0] platform / media / loadSeg / sectorCount 一致 | ✅ ×4 |
| [0] loadRBA 重定位 | ✅ 37 → 63 |
| [0] **引导映像逐字节一致** | ✅ 4096 B，sha256 `F425E135AAC26B55…` |
| [1] platform / media / loadSeg / sectorCount 一致 | ✅ ×4 |
| [1] loadRBA 重定位 | ✅ 39 → 65 |
| [1] **引导映像逐字节一致** | ✅ 512 B，sha256 `9E4E2C4F7DD18188…` |

### 3.2 V2.1.1 内核

```
[5] 写出 disc1-v211.iso: 1,219,444,736 字节 (1163.0 MiB)
```
同样 17/17 通过；loadRBA 同样重定位至 63/65。

### 3.3 Windows 真实挂载复核（V8）

```
盘符 E:  文件系统 CDFS  卷标 [WIN_DISC1]
根目录: BOOT/ EFI/ FirPE/ sources/ BOOTMGR BOOTMGR.EFI GRLDR VENTOY.DAT
文件数: 52
```

- 卷标正确显示为 `WIN_DISC1`（无 Joliet 填充残留）
- `\FirPE\` 接口目录已就位
- 注入的 `afterDesktop.cmd` 654 字节，**无 BOM**，按 GBK 解码中文完全正常

---

## 4. 注入的启动脚本

```bat
@echo off
rem 由 ISO Splitter 生成：进入 FirPE 桌面后自动运行经典安装程序
setlocal enabledelayedexpansion

rem ---- 定位 disc1 所在盘（脚本自身的盘符） ----
set "PE_DISC=%~d0"
if not exist "%PE_DISC%\sources\setup.exe" goto :scan
goto :run

:scan
for %%d in (D E F G H I J K L M N O P Q R S T U V W Y Z) do (
  if exist "%%d:\sources\setup.exe" set "PE_DISC=%%d:" & goto :run
)
echo [ISO Splitter] 未找到 sources\setup.exe >> X:\Users\Log.txt
goto :eof

:run
echo [ISO Splitter] 使用 %PE_DISC% 启动安装程序 >> X:\Users\Log.txt
start "" "%PE_DISC%\sources\setup.exe"
goto :eof
```

**设计要点（对应 R26/R21）**：

1. **不依赖 `%USBDrive%`** —— 官方定义为「U盘:\FirPE」，光盘下无意义。
2. **用 `%~d0` 反推脚本自身盘** —— 即 disc1 的光驱盘符，绕开"硬盘根目录同名 FirPE 抢先命中"的 R26。
3. **保留遍历回退** —— 盘符极端情况下的兜底。
4. **写 `X:\Users\Log.txt`** —— 与 FirPE 内置日志同路径，便于现场排错（实测 FirPE 的 hooks 也写这里）。
5. **GBK 编码、无 BOM** —— Windows `cmd.exe` 按 ANSI 解析，UTF-8 BOM 会导致首行命令出错。

---

## 5. 尚未验证

| 项 | 说明 |
|---|---|
| **真机/VM 启动 disc1 进 FirPE 桌面** | 本机 VMware 对 UEFI+IDE 光驱有已知限制（v1.0 R16）；需真机或 Hyper-V/QEMU |
| **`afterDesktop.cmd` 实际执行并拉起 setup.exe** | 已证明"目录能被找到"+"脚本内容正确"，但执行时机与效果需真机 |
| **带真实分卷的完整 disc1** | 进行中（E2E：Win10 install.wim → 导出 → 拆分 → 组装） |
| Secure Boot + CA2023 | R23 |
| V1（经典 setup 跨盘换盘行为） | 最高优先级，需真机 |

---

## 6. 复现命令

```powershell
# 解析引导结构
.\tools\DiscProbe\bin\Release\net8.0\DiscProbe.exe eltorito .\素材库\FirPE-V1.9.3.iso

# 组装 disc1（需先由 pwsh 挂载源 ISO —— 子进程挂载会被沙箱阻断，见 R11/R14）
$m = Mount-DiskImage -ImagePath .\素材库\FirPE-V1.9.3.iso -PassThru
$L = ($m | Get-Volume).DriveLetter
.\tools\DiscProbe\bin\Release\net8.0\DiscProbe.exe build .\素材库\FirPE-V1.9.3.iso .\_build\m2 --mount $L
Dismount-DiskImage -ImagePath .\素材库\FirPE-V1.9.3.iso

# 单独比对源与产物的引导结构
.\tools\DiscProbe\bin\Release\net8.0\DiscProbe.exe verify .\素材库\FirPE-V1.9.3.iso .\_build\m2\disc1-boot.iso
```