# 路线变更 v4.0：官方引导环境 + 分卷分盘（已跑通）

日期：2026-12-04
状态：**Demo 已跑通并实测引导成功。**

---

## 1. 变更原因

此前采用「内置 FirPE + Hooks 脚本自动装机」路线，BIOS 下虽装机成功，但：

1. **UEFI 始终无法引导**：FirPE 的 EFI 链在 OVMF / VMware UEFI 下均报
   `failed to load ... Not Found`，而微软官方 ISO 在同样环境正常。
2. **注入机制脆弱**：隐藏窗口、延迟展开、盘符遍历、PE 无 C: 盘、内存盘容量等
   大量环境细节，每个都是坑。
3. **偏离官方结构**：官方安装介质本身就是「引导环境 + sources\install.wim」。

用户指定新路线：放弃 FirPE 注入，改为**原样复用官方引导环境**。

## 2. 新路线（用户指定的 6 步）

```
1. 解压官方 ISO 到临时文件夹 A（本实现直接挂载读取，等价）
2. DISM /Split-Image 拆分 A\sources\install.wim → install.swm, install2.swm, ...
3. 每张盘用源镜像的 BIF 引导映像作为引导记录
4. 复制 A 内除 sources\install.wim 外的全部文件到每个新 ISO
5. install.swm → disc1\sources\，install2.swm → disc2\sources\，依此类推
6. 全部 ISO 输出到用户指定目录
```

## 3. 关键技术发现（本轮实测）

### 3.1 官方 ISO 是 ISO9660 + UDF 双文件系统

| 项 | 实测结果 |
|---|---|
| Windows 挂载识别 | **UDF** |
| 卷描述符序列 | PVD(16) → Boot Record(17) → Terminator(18) → **BEA01(19) / NSR02(20) / TEA01(21)** |
| ISO9660 主卷根目录 | **只有一个 `README.TXT`（135 B）**，其余全是 `.`/`..` |
| 实际文件位置 | **UDF 树**（bootmgr、efi、boot、sources 都在 UDF 里） |

**结论**：`etfsboot.com` 是靠 **UDF** 找到 `BOOTMGR` 的，不是 ISO9660。

### 3.2 UDF 版本必须是 1.02（NSR02）

| UDF 修订 | 识别序列 | 引导结果 |
|---|---|---|
| **1.02** | **NSR02** | ✅ **成功**（进入 Windows 安装程序） |
| 2.01 | NSR03 | ❌ 失败（`CDBOOT: Couldn't find BOOTMGR`） |

这是本轮最关键的发现：**`etfsboot.com` 只认 UDF 1.02**。
IMAPI2 的 `UdfRevision` 必须设为 `0x102`。

### 3.3 IMAPI2 只能写一条引导项，需后处理补 EFI 项

| 项 | 官方 ISO | IMAPI2 原生产物 | 后处理后 |
|---|---|---|---|
| 引导条目数 | 2 | **1**（只有 BIOS） | **2** ✅ |
| BIOS 项 | platform 0x00 | ✅ platform 0x00 | ✅ |
| EFI 项 | platform 0xEF | ❌ 缺失 | ✅ platform 0xEF |

`BootOptions` 只有一个 `AssignBootImage`，无法同时写 BIOS + EFI 两条记录。
因此需要：IMAPI2 生成基础镜像 → **后处理追加 EFI 段头与条目 → 重算校验和**。

### 3.4 只有 ISO9660 的盘无法 UEFI 引导

自研 `Iso9660Writer` 只写 ISO9660+Joliet，实测 OVMF 报
`failed to load ... Not Found` —— 因为 UEFI 固件优先从 UDF 找 `\EFI\BOOT\BOOTX64.EFI`。

## 4. 实现与产物

### 4.1 工具链

| 文件 | 作用 |
|---|---|
| `tools/Build-SplitDiscs.ps1` | **主入口**：6 步流程全流程 |
| `tools/Build-UdfDualBoot.ps1` | IMAPI2 生成 UDF + 后处理补 EFI 引导项 |
| `tools/New-UdfIso.ps1` | 纯 IMAPI2 生成 UDF 可引导 ISO（BIOS 项） |
| `tools/ComStreamHelper.cs` | 把 COM IStream 落盘（PowerShell 直接调会失败） |

### 4.2 命令行

```powershell
.\tools\Build-SplitDiscs.ps1 `
    -SourceIso 'D:\Downloads\zh-cn_windows_10_....iso' `
    -OutputDir '.\out-demo' `
    -DiscSizeGiB 4.38
```

可选参数：`-FileSizeMiB`（手动指定分卷大小）、`-WorkDir`（工作目录）、`-KeepWork`（保留中间文件）。

### 4.3 实测产物（Win10 22H2）

```
=== [2] 拆分 sources\install.wim ===
  引导环境（除 install.wim）: 876.0 MiB
  自动分卷: 3601 MiB（盘 4.38 GiB − 环境 876 MiB − 开销 8 MiB）
  产出 2 个分卷:
    install.swm       3,359.1 MiB
    install2.swm      2,407.7 MiB

=== [3] 体积核算 ===
  disc1: 环境   876.0 + 卷 3,359.1 = 4,235.1 MiB  [OK]
  disc2: 环境   876.0 + 卷 2,407.7 = 3,283.6 MiB  [OK]

=== [5] 完成 ===
  disc1.iso       4,240.6 MiB
  disc2.iso       3,289.2 MiB
```

两盘均 ≤ 4.38 GiB（DVD-R 可用容量）。

### 4.4 引导结构校验

| 项 | disc1 / disc2 |
|---|---|
| 引导条目数 | 2（BIOS + EFI）|
| BIOS 项 | platform 0x00，8 扇区，哈希 `F425E135…`（与官方一致）|
| EFI 项 | platform 0xEF，1 扇区 |
| 校验和 | `0x0000` ✅ |
| UDF 识别 | `BEA01 / NSR02 / TEA01` ✅ |

### 4.5 实测引导（**双固件均已通过**）

| 平台 | 固件 | 结果 |
|---|---|---|
| VMware Workstation 17.5.2 | BIOS (Legacy) | ✅ 进入 Windows 安装程序语言页 |
| **QEMU 11.1 + OVMF (edk2-x86_64)** | **纯 UEFI** | ✅ **进入 Windows 安装程序语言页** |

OVMF 串口日志（成功特征）：
```
BdsDxe: loading Boot0001 "UEFI QEMU DVD-ROM QM00005 "
BdsDxe: starting Boot0001 "UEFI QEMU DVD-ROM QM00005 "
```
> 失败时会显示 `failed to load ... : Not Found`，即找不到 EFI 引导器。

**同一份 `disc1.iso` 在 BIOS 与 UEFI 下均可引导**，说明 El Torito 双引导项 +
UDF 1.02 的组合是正确的。

## 5. 已踩的坑（全部记录）

| # | 坑 | 现象 | 解法 |
|---|---|---|---|
| 1 | .NET 8 创建 IMAPI2FS COM 对象 | `C0AAB138` | 用 PowerShell 的 `New-Object -ComObject` |
| 2 | PowerShell 调 COM 流 `.Read()` | 无此方法 | `QueryInterface(IStream)`（ComStreamHelper.cs） |
| 3 | IMAPI2 默认容量限制 ~2 GiB | "结果映像大小超过限制" | `FreeMediaBlocks = 0` |
| 4 | **UDF 2.01** | `CDBOOT: Couldn't find BOOTMGR` | **改用 UDF 1.02（0x102）** |
| 5 | 缺 EFI 引导项 | OVMF `Not Found` | 后处理追加 EFI 段与条目 |
| 6 | `FileSystemsToCreate = 5`（ISO9660+UDF） | `C0AAB132` 无效参数 | 用纯 UDF（4） |
| 7 | DISM `/LogPath` 路径过深 | `Error 5 无法创建日志文件` | 去掉 `/LogPath` 或缩短路径 |
| 8 | DISM 参数拼成单字符串 | `Error 87 参数错误` | 用参数数组 `@dismArgs` |

## 6. 遗留与后续

- [x] ~~**换盘行为**~~ —— **已由微软官方文档确认**：Win10/11 的 setup **不会**提示换盘，
      因为「所有 .swm 必须在同一文件夹」。已按官方推荐做法在 disc1 内置 `收集分卷.cmd`：
      先收集各盘分卷到硬盘，再 `setup /InstallFrom`。
      参考：[Microsoft Learn](https://learn.microsoft.com/windows-hardware/manufacture/desktop/split-a-windows-image--wim--file-to-span-across-multiple-dvds)
- [x] ~~**UEFI 实测**~~ —— **已完成**：QEMU 11.1 + OVMF（纯 UEFI）实测进入 Windows 安装程序。
      注：本机 VMware 的 UEFI 读不到虚拟光驱介质、Hyper-V Gen2 无法引导任何 ISO
      （连微软官方 ISO 都失败），故改用 QEMU+OVMF 才完成验证。
- [ ] **Win11 验证**：仅验了 Win10 22H2。
- [ ] **FirPE 相关资产可清理**：新路线不再需要 FirPE、`HookGen`、`third_party/FirPE` 的
      许可合规文档，可评估移除。
## 7. 分卷收集脚本（收集分卷.cmd）实现要点

由于 Win10/11 的 setup 不支持换盘提示，disc1 内置了 `收集分卷.cmd`，
把各盘分卷收到硬盘同一目录后启动 `setup /InstallFrom`。

### 7.1 分卷总数注入

构建时从 `install.swm` 头部读出总卷数，注入脚本的 `set "TOTAL=N"`：

| 字段 | 偏移 | 说明 |
|---|---|---|
| ImageTag | 0x00 | `MSWIM` |
| HeaderSize | 0x08 | 208 |
| PartNumber | 0x28 | 本卷编号 |
| **TotalParts** | **0x2A** | **总卷数** |

实测：Win10 `1/2` 与 `2/2`；Win11 三卷为 `1/3`、`2/3`、`3/3`。

**为什么需要精确总数**：脚本只靠「编号连续」无法判断是否收齐
（例如期望 3 卷但只收到 1、2 卷时，编号也是连续的）。注入总数后可精确判断。

### 7.2 已踩的批处理坑

| # | 坑 | 现象 | 解法 |
|---|---|---|---|
| 1 | `set /p` 在 stdin 关闭时立即返回 | 无限循环 | 改用 `choice /c RQ /t <秒>` |
| 2 | `pause` 在无人值守时永久阻塞 | 挂住 | 静默模式（`/Q`）下跳过所有 pause |
| 3 | **cmd 把 `=` 当参数分隔符** | `/W=C:\dir` 被拆成两个参数 | 改用 `/W:C:\dir`（冒号不是分隔符） |
| 4 | **标签写在 `()` 块内** | `此时不应有 )` 解析错误 | 把最多 9 卷判断直接展开，不用循环/标签 |
| 5 | `echo ... <- ...` | `<-` 被当重定向符，报"系统找不到指定的文件" | 改为 `from` |
| 6 | `echo [!]` 在延迟展开下 | `!` 被当变量，输出变 `[]` | 改用 `[注意]` |
| 7 | `echo a & set "X=1"` | 行尾多余空格 | 拆成两行 |
| 8 | CD-ROM 只读 | 无法在光盘上重命名/修改脚本 | 先 `copy` 到可写盘再执行 |

### 7.3 使用方法

```
1. disc1 启动 → Windows 安装程序语言页
2. 按 Shift+F10 打开命令行
3. 运行 收集分卷.cmd（默认收到 X:\_swm）
   若 X: 内存盘空间不足：收集分卷.cmd /W:D:\_swm
4. 按提示逐张换盘，每张按 R 继续扫描
5. 收齐后脚本自动执行 setup /InstallFrom
```

### 7.4 已验证的行为

| 场景 | 结果 |
|---|---|
| 分卷收齐 | 启动 setup /InstallFrom |
| 分卷缺失（TOTAL=5 实收 3） | 提示未收齐，退出码 1 |
| 静默模式 `/Q` | 不等待按键，缺卷即退出 |
| 自定义目录 `/W:路径` | 正确生效 |