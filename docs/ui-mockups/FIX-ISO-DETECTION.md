# 镜像识别缺陷修复记录

## 现象

选择微软官方 Windows ISO，界面提示：

> 不是 Windows 安装镜像（缺少 sources 目录）

导致「开始拆分」按钮一直不可用，工具完全无法使用。

## 根因

**项目自己的 `docs/PDR.md` 早就写明了答案，而我实现预检时没有照做。**

官方 Windows ISO 是 **ISO9660 + UDF 双文件系统**，但两者的内容并不相同：

| 文件系统 | 根目录内容 |
|---|---|
| ISO9660 | 只有 `README.TXT`（112 字节的根目录） |
| UDF | `autorun.inf`、`boot`、`bootmgr`、`bootmgr.efi`、`efi`、`setup.exe`、`sources`、`support` |

实测输出（`zh-cn_windows_10_...22h2...iso`，6.5 GB）：

```
===== ISO9660 主卷描述符（sector 16） =====
  root dir: LBA=26 len=112
  --- 根目录条目 ---
    README.TXT                      135

===== UDF 根目录 =====
  autorun.inf
  boot          <DIR>
  bootmgr
  bootmgr.efi
  efi           <DIR>
  setup.exe
  sources       <DIR>
  support       <DIR>
```

`IsoProbe` 只扫描了 ISO9660，因此在根目录里永远找不到 `sources`，
对所有官方镜像都给出否定结论。

README 里那句话本来是作为「为什么必须用 UDF 生成产物」的技术依据写的，
而它同时也是「读取镜像」的前提——我只把它当成输出侧的约束，漏掉了输入侧。

## 修复

`src/CoolIso.App/Services/IsoProbe.cs` 重写为：

1. **先读 UDF**（官方 ISO 的实际布局）
2. **再读 ISO9660**（非混合镜像兜底）
3. **两者都读不了 → `IsUncertain`，放行**，交给挂载后的脚本校验

第 3 条是设计原则：**预检是加速反馈，不是准入门槛**。预检读不懂不该阻止用户，
真正的校验由 `Build-SplitDiscs.ps1` 挂载后完成（它本来就有这段逻辑）。

同时区分了三种否定结论，避免含糊提示：

| 情况 | 提示 |
|---|---|
| `sources` 里是 `install*.swm` | 这是已拆分的产物，请选择原始镜像 |
| `sources` 存在但没有 wim/esd | sources 目录里没有 install.wim 或 install.esd |
| 连 `sources` 都没有 | 不是 Windows 安装镜像（缺少 sources 目录） |

## UDF 解析的四个坑

写这个最小 UDF 读取器时踩到的，都记录在此备查：

### 1. 分配描述符起点要加 `extAttrLen`

File Entry 的 `LengthOfExtendedAttributes` @168 通常非零（实测 56），
分配描述符不是从固定的 176 开始：

```csharp
int adStart = 176 + (int)extAttrLen;   // 不是 176
```

读错时 `AD[0].type` 会是垃圾值（实测 6 而非 0），目录数据也取到错误位置。

### 2. 目录数据长度用 `InformationLength`，不是 `AD.length`

`AD[0].length` 是 extent 大小（131334），实际目录内容只有 492 字节。
按 extent 长度读会越界读到下一个文件的扇区。

### 3. FID 记录长度不是 `LengthOfFileIdentifier`

File Identifier Descriptor 的步进是：

```
记录长度 = 38 + L_IU + L_FI，再按 4 字节向上对齐
```

用 `L_FI` 当步进会立刻错位，第一个条目后就解析失败。

### 4. 名称的压缩 ID 在 `nameOff` 本身

d-characters 从 `L_FI` 位置开始，**第 1 字节是压缩 ID**（8 = Latin-1/UTF-8，
16 = UCS-2 BE），名称从 `+1` 开始，长度是 `L_FI - 1`。

按 `L_FI - 2` 且从 `+2` 读，会得到 `a u t o r u n . i n f` 这种带空字符的字符串。

## 验证

新增 `tools/ProbeTest/`：不启动 UI，直接对真实 ISO 跑 `IsoProbe`。

```
dotnet run --project tools/ProbeTest -- <iso>     期望识别为 Windows 镜像
dotnet run --project tools/ProbeTest -- "!<iso>"  期望判定为非镜像
```

前缀 `!` 用于回归「本来就该被拒绝」的文件。

### 测试矩阵（全部通过）

| 文件 | 期望 | 结果 |
|---|---|---|
| Windows 10 22H2 x64（6.5 GB） | 识别 | PASS，UDF，install.wim |
| Windows 11 26H2 x64（8.6 GB） | 识别 | PASS，UDF，install.wim |
| Windows 11 26H2 x64 未更新（8.4 GB） | 识别 | PASS，UDF，install.wim |
| Windows 11 26H2 arm64（8.4 GB） | 识别 | PASS，UDF，install.wim |
| 本工具产出的 disc1.iso | 拒绝 | PASS，明确提示「已拆分的产物」 |
| 本工具产出的 disc2.iso | 拒绝 | PASS，同上 |
| FirPE PE 镜像 | 拒绝 | PASS，ISO9660，缺少 sources |

单个 ISO 探测耗时 **4–11 ms**（只读几个扇区，不挂载）。

## 端到端验证

修复后跑了一次完整拆分（Windows 10 22H2，6.5 GB → 2 张盘）：

```
=== [1] 挂载源 ISO ===
  挂载为 H:  (UDF)
=== [2] 拆分 sources\install.wim ===
  找到: H:\sources\install.wim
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

产物引导结构用 `docs/ui-mockups/verify-disc.ps1` 逐项核对：

```
=== disc1.iso
  ISO9660 卷标: 'WIN_DISC1'
  UDF 修订: 1.02 (NSR02)
  Boot Record: type=0 id='EL TORITO SPECIFICATION'
    Validation Entry: id=0x01 platform=x86 key=0x55AA
    校验和: 存储=0x6BA3 实测总和=0x0000  OK
      默认条目: bootable media=no emulation sectors=8 LBA=1407
    Section Header: type=0x91 platform=UEFI 条目数=1
      section0: bootable sectors=1 LBA=2170464
```

| 检查项 | disc1 | disc2 |
|---|---|---|
| UDF 1.02（NSR02） | ✅ | ✅ |
| El Torito 校验和 = 0x0000 | ✅ | ✅ |
| BIOS 引导项（x86，8 扇区） | ✅ | ✅ |
| EFI 引导项（Section 0x91） | ✅ | ✅ |
| 体积 ≤ 4.38 GiB | ✅ 4.14 GB | ✅ 3.21 GB |

## 教训

**文档里的技术结论要用在它适用的所有方向。** PDR 记录「官方 ISO 的内容在 UDF 树里」
是为了解释产物为什么必须用 UDF；但同一个事实也决定了「读取源镜像必须读 UDF」。
我只把结论用在了输出侧，输入侧照着 ISO9660 的常规假设写，于是把正确输入全判成错误。

实现前应该先问一句：这个结论反过来用还成立吗？

## 顺带修掉的问题

- **`.gitignore` 的 `assets/` 规则误伤应用图标**：`src/CoolIso.App/Assets/CoolIso.ico`
  被忽略，别人克隆后无法构建。已加 `!src/CoolIso.App/Assets/` 例外。
- **标题栏按钮重复**：初版同时画了自绘按钮和系统按钮。改为只用系统按钮
  （保留 Snap Layouts 与无障碍），仅自定义配色。
- **深色主题状态图标不可见**：`Theme.Resolve` 无法从合并字典里取到
  `ThemeDictionaries`，静默回退浅色值。已改为递归查找 + 主题切换时刷新。
- **发布包 208 MiB**：元包连带引入 AI/ML（onnxruntime + DirectML ≈ 38 MB）、
  Widgets 等无用组件。改用四个基础包后降到 157.8 MiB。
