# PRD v2.0（重置版）— Windows 镜像拆分工具（基于 FirPE）

版本：v2.0（重置版） 日期：2026-11-29
状态：**草案 —— 待确认**（由 v1.0 重置而来；核心变更：§D7 原则由「零额外安装 + 自研引导」改为「内置第三方 FirPE 作引导环境」）

> 本文件为 v1.0《PDR.md》的重置版，取代其全部技术路线描述。界面结构仍以《界面结构设计.md》为基准（**待同步修订**，见 §13）。
> v1.0 中已被验证通过的自研模块与踩坑经验（§6、§12）予以保留复用，不随路线变更作废。

---

## 1. 项目目标（一句话）

做一个 Windows 桌面小工具：选择微软官方 Windows 镜像 → 选择输出位置 → 点击开始，即把一张装不进单张 DVD 的 Win10/Win11 官方镜像，拆分成**多张各自小于设定体积的可启动 ISO**，**以内置的第三方 FirPE 作为引导环境**，通过「分卷换盘」的方式安装**同一个 Windows 系统**。

---

## 2. 本次重置的核心变更（相对 v1.0）

| 项 | v1.0（旧） | v2.0（本重置） | 影响面 |
|----|-----------|----------------|--------|
| **§D7 原则** | 零额外安装；**自研 ISO9660 写入器 + 自改官方 boot.wim 注入 winpeshl.ini** | **内置/捆绑第三方 FirPE 作为引导环境**；不再改官方 boot.wim | 引导环境、注入方式、体积模型、LICENSE |
| **引导来源** | 官方 `boot.wim` 索引 2 + El Torito 自组装 | **FirPE 的 Win11PE（boot.wim）** 作 disc1 引导内核 | disc1 组成 |
| **自动拉起 setup** | 改官方 boot.wim 写 `winpeshl.ini`（§R6/§V9） | **FirPE 个性化接口目录 `\FirPE\` + 生命周期钩子 `Hooks\afterDesktop.cmd`**（或 `Startup`/`config.ini`）拉起 `sources\setup.exe` | FR6 重写 |
| **许可** | 无第三方授权负担 | **FirPE 为 MPL-2.0，仅授权「非盈利非商业用途」**；修改后发布须显著标注「此作品修改自 FirPE」并附官网链接 → 项目定位须为免费/非商业并遵守署名 | 合规、法务（R17） |
| **体积模型** | −disc1（官方引导环境≈876 MiB） | −**FirPE 引导环境**（Win11PE ISO 实测约 **0.6–1.1 GiB**，须锁定版本后精确计量） | DiscLayoutPlanner 入参 |
| **ESD 支持** | DISM 不能直接转加密 ESD，需内置 wimlib（R2，未验证） | **主要借 FirPE 自带工具（EasyRC / Dism++）处理 ESD**；自研 DISM 为主、三方兜底 | FR3 |
| **ISO/分卷工具** | 自研 ISO9660 写入器（已过 V6/V7/V8） | **自研为主、三方兜底**：默认仍用自研写入器，必要时可降级到 oscdimg/xorriso/wimlib；仍受 ISO9660 单文件 ≤4.00 GiB 约束（R5 不变） | 写入器、DISM |

> **不变项**：三步主流程、单版本跨盘连续安装模型（D1）、体积双约束（D9）、管理员提权、界面 5 分区 / 4 状态机、Win10/Win11 双支持。

---

## 3. 已确认决策记录

| # | 事项 | 决策 | 状态 |
|---|------|------|------|
| D1 | 拆分模型 | 单版本跨盘连续安装（不是"每盘一个版本"，不是"纯文件分块"） | ✅ 沿用 v1.0 |
| D2 | 换盘发生时机 | **以"经典 setup（`sources\setup.exe`）运行中提示弹出换盘"为设计目标** | ✅ 用户决策；⚠️ 待验证 V1 |
| D3 | 兜底方案 | 若 V1 不成立，改用 PE 阶段"逐盘读分卷入硬盘同一目录 → `setup.exe /installfrom` 一次装完" | ✅ 已设计，待命 |
| D4 | 目标镜像 | **Windows 10 与 Windows 11 官方 ISO 均支持**（含 Win11 24H2+ 场景，由 FirPE 直接拉起经典 setup.exe 绕开新安装程序） | ✅ 沿用 |
| D5 | 使用流程 | 严格三步：选镜像 → 选输出 → 开始；拆分体积上限 x 可调（受 D9 约束，默认见 D9） | ✅ 沿用；受 D9 修正 |
| D6 | 界面结构 | 按《界面结构设计.md》定稿；**§2 引导环境描述与 §3 阶段清单需按 FirPE 路线同步修订（见 §13）** | ◐ 结构采纳，文案待修订 |
| D7 | **技术原则（本次重置）** | **不再追求"零额外安装"**。引导环境改为**内置/捆绑第三方 FirPE**；镜像生成与分卷**自研为主、三方兜底** | ✅ 用户确认（2026-11-29） |
| D8 | 技术栈 | **C# WPF，.NET 8（net8.0-windows）**，发布为自包含单文件；系统命令经 Process 调用；界面与逻辑分层（MainWindow + Core 服务类） | ✅ 沿用 |
| D9 | 两个体积约束 | **① 单文件上限 = 4.00 GiB（4,294,967,295 字节）**（ISO9660 extent 长度 32 位硬约束，ECMA-119 §9），每个 `installN.swm`、以及引导环境里任何单个文件都不得超过；**② 单张盘容量上限 = 4.38 GiB**（单层 DVD-R 标称 4.7 GB 实约 4.38 GiB）。用户设定的 x 是②盘容量，分卷大小由 `DiscLayoutPlanner` 按 `x − FirPE 引导环境 − 结构开销` 算出并受①截断 | ✅ 沿用；引导环境基线改为 FirPE |
| D10 | **FirPE 来源与分发** | **工具内置/捆绑指定 FirPE** 发布 | ✅ 用户确认 |
| D11 | **FirPE 具体版本** | **待锁定**（建议 V1.9.3 / 23H2 兼容版，对旧硬件友好；或 V2.1.1 / 25H2 最新版）。锁定后其 ISO 体积、`boot.wim`、引导链进入冻结基线 | ⬜ 阻塞项 B1 |
| D12 | **FirPE 启动编排** | **保留经典 setup 换盘提示（D2）**；**FirPE/PE 仅负责引导**——即由 FirPE 桌面阶段自动拉起光盘上的 `sources\setup.exe`，随后交由其原生换盘提示接管 | ✅ 用户确认 |
| D13 | **工具链** | **自研为主、三方兜底**：默认仍走自研 ISO9660 写入器 + 系统自带 DISM；ESD/疑难镜像可调用 FirPE 自带工具或 oscdimg/xorriso/wimlib 兜底 | ✅ 用户确认 |
| D14 | **许可与项目定位** | FirPE-Modified 分发须遵守 MPL-2.0 且**仅限非盈利非商业用途**，显著署名「此作品修改自 FirPE」+ 官网链接；软件本体面向**免费/非商业**发布 | ⚠️ 待法务确认（R17 / B2） |

---

## 4. 功能需求（FR）

- **FR1 三步主流程**：选择官方 ISO（含拖放）→ 选择输出目录 → 点击开始拆分；运行中可取消，取消时询问是否清理半成品。
- **FR2 体积上限**：每张输出 ISO ≤ x（预设 DVD-R 4.38 / 自定义 0.5–8.0，默认见 D9/NFR3）。
- **FR3 镜像预处理**：自动识别 `sources\install.wim` 或 `install.esd`；WIM 用系统 DISM 导出；**加密 ESD 优先借 FirPE 自带 EasyRC/Dism++ 或 wimlib 兜底解密导出**（R2）；多版本镜像 MVP 取第一个可用版本，界面预留版本下拉。
- **FR4 分卷拆分**：`DISM /Split-Image` 按 x 拆出 `install.swm, install2.swm …`。
- **FR5 多张可启动 ISO 生成**：**第 1 张 = FirPE 引导内核（Win11PE）+ 最小接口目录 `\FirPE\` + 首卷 `install.swm`**（FirPE 的 BIOS/UEFI 双引导链原样保留，不捆绑其全套插件）；**第 2..N 张 = 仅本盘分卷 `installN.swm`（卷标含盘号，刻意不写引导记录以防换盘误启动）**。
- **FR6 FirPE 自动拉起 setup（v2.0 重写）**：向 disc1 的 FirPE 个性化接口目录注入启动脚本，使 FirPE 进入桌面后自动运行光盘上的经典 `sources\setup.exe`。**首选手法**：`\FirPE\Hooks\afterDesktop.cmd`（或 `\FirPE\Startup\`）内执行 `start "" <光驱>\sources\setup.exe`；**Hooks 脚本须 GBK/ANSI 编码**。若 FirPE 版本不支持接口目录落光盘，退回「改 FirPE `boot.wim` 写 `winpeshl.ini`」方案。**注入不得破坏 FirPE 原有引导与工具。**
- **FR7 进度与日志**：阶段清单（读取/转换/拆分/生成第 k/N 张）+ 百分比进度 + 可展开命令日志；出错定位阶段并给出原因与重试。
- **FR8 结果展示**：列出全部 ISO（大小、用途标注"第一张：含 FirPE 引导"），一键打开输出目录、查看安装换盘说明。
- **FR9 管理员权限**：未提权时界面内引导"以管理员身份重启"，不直接报错退出。
- **FR10 安装换盘说明**：内置对话框，内容与最终安装流程（V1 结果决定 D2 或 D3 文案）一致；**须注明 FirPE 为 PE 来源，并给出第三方组件署名与许可链接**。
- **FR11 第三方组件声明（v2.0 新增）**：关于/帮助内提供第三方组件清单（FirPE 及其中内置工具）与许可声明，满足 MPL-2.0 署名与「非商业用途」提示。

---

## 5. 非功能需求（NFR）

- **NFR1 运行环境**：Windows 10/11 x64 桌面版；.NET 8（net8.0-windows），自包含单文件发布（D8）。
- **NFR2 输入**：微软官方渠道 ISO（含简化中文版、多版本镜像）；兼容含空格/中文路径、网络盘、光驱直读。
- **NFR3 输出体积约束**：每张 ISO 实际字节数 ≤ x 且**每个分卷 ≤ 4.00 GiB（ISO9660 单文件上限，D9）**；**默认 x = 4.38 GiB**（DVD-R 可用容量，D9 ②），实际分卷大小受①截断。**（v1.0 内部不一致的"默认 4.00 GiB"表述在本版统一为 4.38 GiB 口径。）**
- **NFR4 可靠性**：任一阶段失败不留损坏的"看似成功"产物；重试可复用已完成阶段。
- **NFR5 耗时反馈**：ESD 转换与 WIM 拆分可能数十分钟，必须有心跳式进度，不允许界面假死。
- **NFR6 许可合规（v2.0 新增）**：分发包必须含 FirPE 的 MPL-2.0 许可文本、修改署名与官网链接；软件不得用于商业用途。

---

## 6. 技术路线（v2.0）

### 6.1 现状与边界（务必先读）

- **v2.0 PRD 阶段尚未新增/改动任何代码**。下述「待实现」为新路线需补的工程；「已具备」为 v1.0 已验证可复用的模块。
- **已具备（v1.0 已验证，复用）**：`Iso9660Writer`（自研 ISO9660+Joliet+El Torito，过 V6/V8）、`DiscLayoutPlanner`、`DiscBuilder`、`SplitJob`、`SplitService`（DISM 封装）、WPF 界面骨架、以及 §12 全部踩坑修正。
- **待实现（v2.0 新增）**：① FirPE 资产内置与版本冻结；② FirPE 启动脚本注入器（`\FirPE\Hooks\...` 或 boot.wim `winpeshl.ini`）；③ disc1 组装从"官方引导环境"改为"FirPE 引导环境"；④ ESD 走 FirPE 工具的兜底封装；⑤ 第三方组件声明 UI。

### 6.2 总体架构

```
[MirrorProbe] 探测官方ISO → install.wim/esd、版本、大小
      │
      ▼
[MirrorPrep]  WIM: DISM /Export-Image 单版本导出
              ESD: FirPE 自带工具(EasyRC/Dism++) 或 wimlib 兜底解密导出
      │
      ▼
[DiscLayoutPlanner]  分卷大小 = x − FirPE引导环境 − 结构开销，且 ≤ 4095 MiB
      │
      ▼
[DismSplit]  DISM /Split-Image → install.swm, install2..N.swm
      │
      ▼
[FirPeIntegrator]  取内置 FirPE 引导环境
                   → 注入 \FirPE\Hooks\afterDesktop.cmd（拉起 sources\setup.exe）
      │
      ▼
[DiscBuilder]  disc1 = FirPE 引导环境 + 首卷（可启动）
               disc2..N = 仅本盘分卷（无引导记录）
      │
      ▼
[Iso9660Writer]（主）  /  兜底 oscdimg|xorriso|wimlib
```

### 6.3 引导与自动拉起（核心变更点）

- **引导来源**：disc1 的引导内核 = FirPE 的 Win11PE `boot.wim`；其 BIOS（GRUB4/BOOT）与 UEFI（EFI/Microsoft）双引导链**原样沿用 FirPE 出品**，不自研 El Torito（v1.0 R15 的 El Torito 坑不再相关）。
- **自动拉起 setup 的两条实现路径**（按 FirPE 版本实际支持择一，验证为准）：
  - **P-A（首选）个性化接口目录**：disc1 根放 `\FirPE\` 目录，`Hooks\afterDesktop.cmd` 内 `start "" "%CD%\..\sources\setup.exe"`（或经盘符探测定位光驱）；须 GBK 编码。`\FirPE\Startup\` 或 `config.ini` 亦可作为等效落点。
  - **P-B（兜底）改 FirPE boot.wim**：`Dism /Mount-Wim` 挂 FirPE 的 Win11PE 镜像 → 写 `Windows\System32\winpeshl.ini` 的 `[LaunchApps]` 指向 setup → `/Unmount-Wim /Commit`。**须确认 FirPE 内核是否已自带 winpeshl.ini/被 PECMD 接管**，避免与 PECMD 启动链冲突。
- **盘符不确定性**：PE 下光驱盘符不固定，脚本必须动态定位含 `sources\setup.exe` 的盘符（如遍历 `D:..Z:` 探测），不可硬编码。

### 6.4 分卷与体积

- 沿用 `DiscLayoutPlanner`，但 `disc1 引导环境` 入参改为**锁定版 FirPE 引导环境实测体积**（含 `\FirPE\` 接口目录与脚本）。
- 每个 `installN.swm` 仍强制 ≤ 4.00 GiB（D9 ①）；自研写入器不支持 UDF（R5 不变）。

### 6.5 工具链（自研为主、三方兜底）

- **默认**：`Iso9660Writer` + 系统自带 `DISM`。
- **兜底触发**：ESD 解密、自研写入器不支持的超大单文件、或 FirPE 引导环境含自研写入器处理不了的结构时，允许调用 `oscdimg`/`xorriso`/`wimlib`。
- **兜底二进制的分发**：如随包分发，须各自审查再分发许可（与 FirPE 一并纳入 §R17）。

---

## 7. 用户流程

### 7.1 拆分流程（工具内）
选 ISO（校验并回显 esd/wim、版本数、大小）→ 选输出目录（显示可用空间）→ 调体积上限（默认 4.38 GiB，D9）→ 开始 → 阶段进度（读取 → WIM/ESD 预处理 → Split-Image → 注入 FirPE 启动脚本 → 生成 disc1..N ISO）→ 结果列表 → 打开目录/查看说明。

### 7.2 安装流程（目标机器，按 D2 设计目标）
刻录 disc1..N 至 DVD → **disc1 开机（BIOS/UEFI）进入 FirPE** → **FirPE 桌面阶段自动拉起光盘 `sources\setup.exe`（经典安装程序）** → 分区选择 → 文件复制/镜像应用 → **按 setup 提示插入下一张盘，直至安装完成** → 重启进入 OOBE。
（若 V1 不成立，则本节替换为 D3：FirPE 开机 → 引导脚本提示逐盘插入并把分卷读入硬盘同一目录 → 读齐自动 `setup.exe /installfrom` 一次装完。）

---

## 8. 第一版不做（明确排除）

- 每张盘各装一个版本的多版本打包；
- 无人值守答案文件、TPM/硬件检查旁路开关；
- U 盘 FAT32 4GB 单文件限制专门优化；
- 拖拽主题等锦上添花、批量任务、断点续传、多语言界面；
- Windows 7 及更早镜像（仅 Win10/11）；
- **（v2.0 新增排除）不内置 FirPE 的全套可选插件/在线组件，仅取其引导内核 + 最小接口目录。**

---

## 9. 验收标准（关键项）

| 编号 | 验收项 | 方法 | 状态 |
|------|--------|------|------|
| V1 | **经典 setup 跨盘换盘行为**：Win10/Win11 上安装中是否弹"插入下一张盘"并完成安装 | 2-disc 样盘真机/VM 实测；结论回写决定 §7.2 走 D2 还是 D3 | ⬜ 待做（v1.0 未完成，v2.0 仍需） |
| V2 | 拆分产物体积 | 每张 ISO ≤ x，且每个 `installN.swm` ≤ 4.00 GiB | ✅ 已达成（v1.0 真镜像 @2.0GiB 出 5 张，均达标） |
| V3 | disc1 可引导 | **BIOS 与 UEFI 两种方式均能进 FirPE 并自动拉起 setup** | ⬜ 待做（v1.0 部分达成；**改为 FirPE 引导后须重测**） |
| V4 | 端到端安装 | VM 完成 Win10 与 Win11 各一次全新安装至桌面 | ⬜ 待做（依赖 V1/V3） |
| V5 | 三步主流程 | ≤3 次关键点击；边界文案与界面设计一致 | ◐ 代码就绪，未人工验收 |
| V6 | 自研 ISO 写入器正确性 | 单元测试 + 大目录回归 + 真实组装 | ✅ 已达成（v1.0，73/1620/83 全过） |
| V7 | DISM 环节正确性 | 真镜像导出 + 拆分 + 复核 | ✅ 已达成（v1.0） |
| V8 | 多盘组装 + Windows 真实挂载 | 生成 disc1 由 Windows 挂载按名读取 | ◐ **须按 FirPE 版 disc1 重做**（v1.0 版基于官方引导已过） |
| V9 | ~~官方 boot.wim 注入 winpeshl.ini~~ | — | ⛔ **作废**（改为 FR6 FirPE 注入，见 V10） |
| **V10** | **FirPE 启动脚本注入** | 向 FirPE 接口目录注入 afterDesktop.cmd，验证 FirPE 开机自动进桌面并拉起 `sources\setup.exe` | ⬜ 待做（对应 R18） |
| **V11** | **FirPE 内置与许可合规** | 分发包含 MPL-2.0 许可、修改署名、官网链接；非商业用途声明 | ⬜ 待做（对应 R17） |

---

## 10. 风险登记

**沿用（与技术路线无关，仍有效）**
- **R2（中）**：加密 ESD 处理 —— **v2.0 改为主要借 FirPE 自带 EasyRC/Dism++ 兜底**，但该路径尚未真机验证。
- **R4（低）**：Win11 24H2+ 安装程序文件集变化，需实测。
- **R5（中）**：**UDF 不支持** —— 自研写入器仅 ISO9660+Joliet，单文件硬上限 4.00 GiB；分卷本就 ≤4.00 GiB 不阻塞主流程。
- **R7/R8/R9/R10/R12/R13（已消解）**：DISM scratch/log 不可写、`/DestinationImageFile` 拼写、大目录跨扇区补白、Joliet 填充、ReadOnly 属性、挂载点预建 —— 经验照旧适用于自研写入器与 DISM 封装。
- **R14/R11（环境限制，非产品缺陷）**：本开发环境子进程调用 DISM/挂载的沙箱边界；产品面向真实环境不受限。

**新增（FirPE 路线）**
- **R17（高）许可合规**：FirPE 源码 MPL-2.0 且**仅授权非盈利非商业用途**；修改后发布必须显著标注「此作品修改自 FirPE」并附官网超链接（不得故意缩小/加删除线/置于二级菜单）。若本项目含商业意图，**此路不通**，需另择许可允许的 PE 或自研。→ 阻塞项 B2。
- **R18（高）自动拉起机制未定**：`\FirPE\Hooks\afterDesktop.cmd` 是否随 ISO 光盘根目录 `\FirPE\` 生效（官方文档示例面向 U 盘 `U盘:\FirPE`），需实测；若不生效，退回改 `boot.wim` 写 `winpeshl.ini`，且要避开 PECMD 启动链冲突。→ 阻塞项 B1/B3。
- **R19（中）体积基线漂移**：FirPE 版本间 ISO 体积差异大（约 0.6–1.1 GiB），引导环境越大，单盘可放分卷越小、盘数越多。锁定版本后须精确计量并回归 V2。
- **R20（中）引导链变化风险**：FirPE 的 BIOS 引导依赖 GRUB4（`boot/grub/menu.lst`）与消息文件，UEFI 依赖 `EFI/Microsoft/Boot/BCD`；替换/精简其文件可能破坏双引导，注入只应"加脚本、不删链"。
- **R21（低）盘符不确定性**：PE 下光驱盘符不固定，脚本须动态探测，不能硬编码。
- **R22（中）第三方工具再分发**：若兜底随包分发 `oscdimg`/`xorriso`/`wimlib`，须逐一审查许可与再分发条款，与 FirPE 一并纳入合规清单。
- **R23（中）安全启动/证书时效**：FirPE 官方提示 `UEFI CA_2011` 证书 2026-06 过期，开启 Secure Boot 且仅允许 CA2023 的环境可能无法启动 FirPE；须在支持矩阵与说明中注明（V1.9.3+ 支持双分区证书方案）。

---

## 11. 剩余工作 / 阻塞项（按依赖顺序）

1. **B2（法务，最先）**：确认本项目定位为**免费/非商业**并接受 MPL-2.0 署名要求；否则重新评估 PE 选型。→ 决定 R17 是否放行。
2. **B1（工程前置）**：锁定 FirPE 版本（建议 V1.9.3 兼容版），冻结其 ISO/`boot.wim`/引导链基线，精确计量引导环境体积（供 R19/D9）。
3. **B3（工程前置）**：实测两种拉起机制（P-A 接口目录 / P-B 改 boot.wim），确定可行路径（R18/R20/R21）。
4. **实现 FR6 FirPeIntegrator + disc1 改为 FirPE 引导**（§6.3/6.4），回归 V6/V8。
5. **V1 里程碑验证**（2-disc 样盘 VM/真机），决定 D2 还是 D3。
6. **V3/V4 完整验收**（BIOS+UEFI；Win10/Win11 各装一次）。
7. **V5 人工验收** + **V10/V11**（注入、许可合规）。
8. **清理**：v1.0 遗留诊断文件（`tests/E2ETests/DismDiag.cs`、根目录 `e2e-diag.ps1`、`.e2e-letter`、`.e2e-src-path`）。

---

## 12. 本轮已交付（v2.0 文档交付）

- **本 PRD v2.0（重置版）**：将引导路线由「自研/零安装」重置为「内置 FirPE」。
- 保留并复用 v1.0 已验证资产（`Iso9660Writer`/`DiscLayoutPlanner`/`DiscBuilder`/`SplitJob`/`SplitService`/WPF 骨架及 §10 踩坑修正）。
- 标注全部 FirPE 相关阻塞项（B1/B2/B3）与新风险（R17–R23）。

---

## 13. 文档关系与界面待修订项

- **唯一需求依据**：本文件 v2.0；v1.0《PDR.md》技术路线部分作废，仅保留 §6 已验证资产与 §10 踩坑经验。
- **界面基准**：《界面结构设计.md》结构沿用，但**须同步修订**：
  - §2 顶部副标题「把官方 ISO 拆成多张装得下 DVD 的可启动镜像」可保留；步骤① 识别文案无需变。
  - §3 阶段清单「install.esd → wim」「生成第 k/N 张 ISO」需补入 **「注入 FirPE 启动脚本」** 阶段。
  - §5 换盘说明第 2 步「用 disc1 开机进 PE」→ 改为 **「用 disc1 开机进入 FirPE」**。
  - 头部/关于新增 **第三方组件与许可** 入口（对应 FR11/V11）。
- 本文档为需求与验收唯一依据；B1/B2/B3 结论确定后以 v2.1 修订。

---

### 参考（FirPE 事实来源，外部，供核对）

- FirPE 官网/版本（V1.9.x 23H2 兼容版 / V2.1.1 25H2 最新版，双内核 Win11PE + Win03PE）：[firpe.cn](https://firpe.cn/page-247/)
- 官方帮助文档（ISO 生成、个性化 `\FirPE\` 目录、Hooks 生命周期钩子、Hooks 须 GBK、`afterDesktop.cmd` 自动打开工具示例）：[docs.firpe.cn](https://docs.firpe.cn/advanced/hooks/)、[个性化配置](https://docs.firpe.cn/feature/configguide/)、[启动盘制作](https://docs.firpe.cn/feature/bootdisk/)
- 授权信息（MPL-2.0、非盈利非商业、修改须署名「此作品修改自 FirPE」）：[Edgeless Wiki · FirPE 授权](https://wiki.edgeless.top/v2/cooperation/FirPE.html)
- ISO 体积参照（历史版本 ISO 约 0.6–1.1 GiB）：[Internet Archive FirPE 集合](https://archive.org/download/FirPE_COLLECTION_ZH-CN_ISO)
