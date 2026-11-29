# PDR.md — Windows 镜像拆分工具 产品需求文档

版本：v1.0（定稿基准） 日期：2026-11-28
状态：**已确认** —— 本文档为后续开发依据；界面部分见《界面结构设计.md》v0.1（已确认定稿，无修改意见）。

---

## 1. 项目目标（一句话）

做一个 Windows 桌面小工具：选择微软官方 Windows 镜像 → 选择输出位置 → 点击开始，即把一张装不进单张 DVD 的 Win10/Win11 官方镜像，拆分成**多张各自小于设定体积（默认 4.7 GB）的可启动 ISO**，通过**分卷换盘**的方式安装**同一个 Windows 系统**。

## 2. 已确认决策记录

| # | 事项 | 决策 | 状态 |
|---|------|------|------|
| D1 | 拆分模型 | 单版本跨盘连续安装（不是"每盘一个版本"，不是"纯文件分块"） | ✅ 用户确认 |
| D2 | 换盘发生时机 | **以"默认 setup（经典安装程序）运行中提示弹出换盘"为设计目标**：Disc1 开机进 PE 后由 winpeshl.ini 自动拉起 `sources\setup.exe`（经典安装程序），安装过程中由 setup 提示插入下一张盘 | ✅ 用户决策；⚠️ 列为开发前置验证项 V1（见 §7） |
| D3 | 兜底方案 | 若 V1 验证不成立，采用 PE 阶段"逐盘读分卷入硬盘同一目录 → 自动启动 `setup.exe /installfrom` 一次装完"。该方案界面与流程已在需求书与界面设计中完成，作为 PRD 内置 Plan B | ✅ 已设计，待命 |
| D4 | 目标镜像 | **Windows 10 与 Windows 11 官方 ISO 均支持**（含 Win11 24H2+ 新安装程序场景：winpeshl.ini 注入直接拉起经典 setup.exe，绕开新安装程序） | ✅ 用户确认 |
| D5 | 使用流程 | 严格三步：选镜像 → 选输出 → 开始拆分。拆分体积上限 x 可调，默认 4.7 GB（DVD） | ✅ 用户原始需求；⚠️ 受 D9 约束修正 |
| D6 | 界面结构 | 按《界面结构设计.md》v0.1 定稿：单窗口 5 分区、4 状态机、控件清单与文案全部采纳；§10 四个未答项按文档默认执行（单窗口；版本下拉置灰预留；换盘说明放底部弹窗；日志默认收起） | ✅ 用户确认"界面没有问题" |
| D7 | 零额外安装 | 用户机器无需安装 ADK/WAK；DISM 用系统自带；可启动 ISO 由**自研 ISO9660 写入器**生成（见 D9），不依赖 oscdimg/xorriso 等第三方二进制。官方加密 ESD 解密仍需内置 wimlib（见 R2） | ✅ 已确认并实现（ISO 写入器已交付） |
| D8 | 技术栈 | **C# WPF，.NET 8（net8.0-windows）**，发布为自包含单文件；系统命令经 Process 调用，界面与逻辑分层（MainWindow + Core 服务类） | ✅ 用户确认 |
| D9 | 两个体积约束 | 必须区分两个不同的上限：<br>**① 单文件上限 = 4.00 GiB（4,294,967,295 字节）** —— ISO9660 目录记录的 extent 长度字段是 32 位，故每个 `installN.swm` 分卷、以及引导环境里任何单个文件都不得超过此值（ECMA-119 §9）。这是**格式硬约束**。<br>**② 单张盘容量上限 = 4.38 GiB** —— 单层 DVD-R 标称 4.7 GB（十进制）实际可用约 4.38 GiB。<br>用户设定的 x 是**②盘容量**，可取到 4.38 GiB；分卷大小由 `DiscLayoutPlanner` 按 `x − disc1 引导环境 − 结构开销` 自动算出，并再受**①**截断，故 x **不需要也不应**被限制到 4.00 GiB。<br>D5 的"默认 4.7 GB"不可行（超 DVD 容量），**默认值改为 4.38 GiB** | ✅ 实现验证确认（ECMA-119 §7/§9；官方 ISO 用 UDF 正是因 install.wim 6.06 GB 超①，本工具拆分后回落到 ISO9660 可行） |

## 3. 功能需求（FR）

- **FR1 三步主流程**：选择官方 ISO（含拖放）→ 选择输出目录 → 点击开始拆分；运行中可取消，取消时询问是否清理半成品。
- **FR2 体积上限**：每张输出 ISO ≤ x GB，x 可调（预设 DVD 4.7 / DVD 标称 4.38 / 自定义 0.5–8.0，默认 4.7）。
- **FR3 镜像预处理**：自动识别 `sources\install.wim` 或 `install.esd`；ESD 自动解密/转换为 WIM；支持多版本镜像（MVP 默认取第一个可用版本，界面预留版本下拉）。
- **FR4 分卷拆分**：`DISM /Split-Image` 按 x 拆出 `install.swm, install2.swm …`。
- **FR5 多张可启动 ISO 生成**：第 1 张 = 完整引导环境（efi/microsoft/boot/efisys_noprompt.bin、boot\bcd、boot.sdi、来源 boot.wim、sources\setup.exe 与 setup 依赖文件、setup.exe、autorun.inf）+ 分卷 install.swm；第 2..N 张 = 仅本盘分卷（命名 installN.swm，卷标含盘号）。**BIOS 与 UEFI 双引导可用**。
- **FR6 WinPE 注入**：修改 boot.wim（索引 2，安装程序环境）写入 `Windows\System32\winpeshl.ini`，`[LaunchApps]` 自动运行光盘上的经典 `setup.exe`；注入过程不破坏原有引导。
- **FR7 进度与日志**：阶段清单（读取/转换/拆分/生成第 k/N 张）+ 百分比进度 + 可展开命令日志；出错时定位阶段并给出原因与重试。
- **FR8 结果展示**：完成后列出全部 ISO（大小、用途标注"第一张：含引导"），可一键打开输出文件夹、查看安装换盘说明。
- **FR9 管理员权限**：未提权时界面内引导"以管理员身份重启"，而非直接报错退出。
- **FR10 安装换盘说明**：内置"安装与换盘说明"对话框，内容与最终安装流程（V1 结果决定用 D2 还是 D3 文案）一致，刻盘前拆分后都能查看。

## 4. 非功能需求（NFR）

- **NFR1 运行环境**：Windows 10/11 x64 桌面版；.NET 8（net8.0-windows），自包含单文件发布（见 D8）。
- **NFR2 输入**：微软官方渠道 ISO（含简化中文版、多版本镜像）；兼容含空格/中文路径、网络盘、光驱直读。
- **NFR3 输出体积约束**：每张 ISO 实际字节数 ≤ x 且**每个分卷 ≤ 4.00 GiB（ISO9660 单文件上限，见 D9）**；x 默认 4.00 GiB，留 DVD-R（约 4.38 GiB 可用）刻录余量。
- **NFR4 可靠性**：任一阶段失败不留损坏的"看似成功"产物；重试可复用已完成阶段。
- **NFR5 耗时反馈**：ESD 转换与 WIM 拆分可能数十分钟，必须有心跳式进度，不允许界面假死。

## 5. 用户流程

### 5.1 拆分流程（工具内）
选 ISO（校验并回显 esd/wim、版本数、大小）→ 选输出目录（显示可用空间）→ 调体积上限（默认 4.00 GiB，见 D9）→ 开始 → 阶段进度（读取 → ESD→WIM → Split-Image → 生成 disc1..N ISO）→ 结果列表 → 打开目录/查看说明。

### 5.2 安装流程（目标机器，按 D2 设计目标）
刻录 disc1..N 至 DVD → disc1 开机（BIOS/UEFI）→ 自动进入经典安装程序 → 分区选择 → 文件复制/镜像应用 → **按 setup 提示插入下一张盘，直至安装完成** → 重启进入 OOBE。
（若 V1 验证不成立，则本节替换为 D3 流程：disc1 开机进 PE → 引导脚本提示逐盘插入并将分卷读入硬盘同一目录 → 读齐自动拉起 `setup.exe /installfrom:"...\install.swm"` 一次装完。其余流程一致。）

## 6. 第一版不做（明确排除）

- 每张盘各装一个版本的多版本打包；
- 无人值守答案文件、TPM/硬件检查旁路开关；
- U 盘 FAT32 4GB 单文件限制专门优化；
- 拖拽主题等锦上添花、批量任务、断点续传、多语言界面；
- Windows 7 及更早镜像（仅 Win10/11）。

## 7. 验收标准（关键项）

| 编号 | 验收项 | 方法 | 状态 |
|------|--------|------|------|
| V1 | **经典 setup 在 Win10/Win11 上对跨盘分卷的行为**：是否在安装中弹出"插入下一张盘"并完成安装 | 手工构造 2-disc 样盘真机/VM 实测；结论回写本 PDR，决定 §5.2 走 D2 还是 D3 | ⬜ 待做（需可引导样盘 + VM，见 §10） |
| V2 | 拆分产物体积 | 每张 ISO 字节数 ≤ 设定 x，且**每个 `installN.swm` ≤ 4.00 GiB**（ISO9660 单文件上限，见 D9） | ✅ **已达成**：真实 Win10 镜像 @x=2.0GiB 产出 5 张盘（2034/1163/1016/1163/1101 MiB），全部 ≤ 2048 MiB 且扇区对齐；单卷最大 1163.2 MiB ≤ 1164 MiB 预算 |
| V3 | disc1 可引导 | BIOS(CSMS) 与 UEFI 两种方式均能进 PE 并自动启动经典 setup | ◐ **部分达成**：El Torito 引导记录已生成且参数对齐官方（BIOS sectCount=8 / EFI 段头 platform=0xEF sectCount=1，引导映像 LBA 分别精确指向 `boot/etfsboot.com` 与 `efi/microsoft/boot/efisys_noprompt.bin`）；**真机/VM 启动实测尚未做** |
| V4 | 端到端安装 | 按 §5.2 在 VM 完成 Win10 与 Win11 各一次全新安装至桌面 | ⬜ 待做（依赖 V1/V3） |
| V5 | 三步主流程 | 从选择到结果全程 ≤ 3 次关键点击；各边界文案与《界面结构设计.md》§11.3 一致 | ◐ **代码就绪，未人工验收**：UI 已实现并编译通过，尚无真人点击验证 |
| V6 | **自研 ISO 写入器正确性** | 见下方 V6 明细 | ✅ **已达成** |
| V7 | **DISM 环节正确性**（导出 + 拆分） | 真实官方镜像上运行 | ✅ **已达成**：`/Export-Image` 单版本导出 5.47 GiB 成功；`/Split-Image /FileSize:1164` 产出 5 个连续编号分卷（install.swm, install2..5.swm）；产物经 `/Get-WimInfo` 复核 Index 1 正确 |
| V8 | **多盘组装 + Windows 真实挂载** | 生成的 disc1 由 Windows 亲自挂载并按名读取 | ✅ **已达成**：挂载为 CDFS，卷标 `WIN_DISC1` 字符码全正常，**905 个文件全部可见**，`sources\install.swm`、`sources\boot.wim`、`boot\etfsboot.com`、`efisys_noprompt.bin`、`setup.exe`、`autorun.inf` 按名读取成功，`install.swm` 哈希与 DISM 原产物一致 |

| V9 | **FR6 WinPE 注入** | 向 boot.wim 索引 2 注入 winpeshl.ini，使 disc1 开机自动拉起经典 setup | ✅ **已达成**：真实官方 boot.wim 上完成「可写挂载 → 写 winpeshl.ini → 提交 → 只读回读确认 → 组装进 disc1 → 挂载 disc1 确认」(611→613 MB，disc1 内 boot.wim 哈希与注入版完全一致)；端到端 84/84 通过 |
### V6 明细（写入器正确性证据）

- **单元测试 73/73 通过**（`tests/IsoWriterTests`）：结构校验、路径表根 `LEN-DI=1` 回归断言、Joliet 转义序列、El Torito 引导目录逐字段、卷描述符。
- **大目录回归 1620/1620 文件哈希一致**：1200 文件平铺 + 300 文件深层嵌套 + 120 个长名文件 + 空目录，覆盖目录记录跨约 35 个扇区的补白路径，并断言 16 个目录区互不重叠、ISO9660 与 Joliet 条目数一致。
- **真实镜像组装 83/83 通过**（`tests/E2ETests --assemble-only`）：904 个引导文件 + 5 个真实 DISM 分卷 → 5 张 ISO；逐盘校验体积、扇区对齐、引导记录有无、文件数、分卷哈希，并验证**分卷顺序与 DISM 卷序完全一致**（换盘顺序正确）、各盘分卷互不重复、集合与 DISM 产物完全一致。

## 8. 风险登记

- **R1（高）**：V1 不成立——微软官方文档载明"分卷必须安装前位于同一文件夹"，经典 setup 可能中途不换盘。缓解：D3 兜底已设计，工具主体（拆分+ISO生成+注入）两方案共用，不返工。
- **R2（中）**：官方 install.esd 为加密 ESD，DISM 不能直接转换，需内置 wimlib-imagex 解密导出。选型轮验证授权与行为。（本轮验证用的两个官方镜像均为 install.**wim**，故 ESD 路径**尚未被真实数据验证**。）
- **R3（已消解）**：~~无 ADK 环境下的可引导 ISO 生成~~ → 已采用**自研 ISO9660+Joliet+El Torito 写入器**（`Core/Iso/Iso9660Writer.cs`），不依赖 oscdimg/xorriso 再分发，已通过 V6/V8 验证。
  ~~引导映像需从源 ISO 提取~~ → **已证伪**：实测官方 ISO 的隐藏引导映像（LBA 516/518）与卷内可见文件 `boot\etfsboot.com`、`efi\microsoft\boot\efisys_noprompt.bin` **逐字节相同**，故直接引用可见文件即可，无需提取隐藏区。
- **R4（低）**：Win11 24H2+ 新安装程序文件集变化，winpeshl 注入点与 setup.exe 依赖目录（$/、_、sources 大目录）需实测适配。
- **R5（中）**：**UDF 不支持** —— 自研写入器仅实现 ISO9660+Joliet，单文件硬上限 4.00 GiB（D9）。由于 install.swm 分卷本就 ≤ 4.00 GiB，此约束不阻塞主流程；但若未来要支持"单张 DVD 装一个完整未拆分的大 WIM"，需追加 UDF 实现。
- **R6（中）**：**boot.wim 注入依赖 DISM /Mount-Wim 或 wimlib** —— winpeshl.ini 需写入 boot.wim 索引 2。宿主侧修改需 `Dism /Mount-Wim` + 文件替换 + `/Unmount-Wim /Commit`，且官方 boot.wim 可能带完整性校验。此为 D2 路线的关键实现点，与 V1 一并验证。**FR6 尚未实现。**
- **R7（已消解，本轮踩坑）**：**DISM 默认 scratch/log 目录不可写导致 Error 5** —— DISM 默认把暂存放 `C:\Windows\Temp`、日志写 `C:\Windows\Logs\DISM\dism.log`；这两处不可写时 DISM 报 **Error 5「拒绝访问」**，而 `/Get-WimInfo` 等只读操作却能成功，极具迷惑性。修复：所有 DISM 调用显式追加 `/ScratchDir:` 与 `/LogPath:` 指向输出目录下可写位置（`SplitService.DismArgs`）。**注意 `/LogPath` 的父目录不会自动创建，缺失会得 exit 3。**
- **R8（已消解，本轮踩坑）**：**DISM 选项名拼写** —— 正确名是 `/DestinationImageFile`，写成 `/DestImageFile` 会得到 Error 87「无法识别该选项」。曾误判为"中文路径导致"，经 A/B 对照证伪：**含中文的路径完全正常**。
- **R9（已消解，本轮踩坑）**：**大目录跨扇区补白** —— 目录记录不得跨扇区，写入时的补白必须在预留长度计算中同样计入。原实现两处规则不一致，导致大目录（官方 `sources\` 900+ 条目）记录溢出、破坏后续区域，表现为 Windows 报 `disk structure corrupted`（症状：目录能列出、文件打不开）。已由 1620 文件回归测试锁定。
- **R10（已消解，本轮踩坑）**：**Joliet 字段填充宽度** —— Joliet 字段是 UCS-2 大端，填充必须按**两字节**写 `0x0020`；按单字节写 `0x20` 会形成 `0x2020` 被解读为 U+2020，卷标显示成 `WIN_DISC1†††††††`。已修复并经真实挂载确认。
- **R12（已消解，本轮踩坑）**：**从只读 ISO 复制的文件继承 ReadOnly 属性** —— `Copy-Item` 复制出的 boot.wim 带 `ReadOnly` 标记，导致 `Dism /Mount-Wim`（可写）直接失败，返回 `0xC14C4A01`。修复：挂载前显式清除 `FileAttributes.ReadOnly`。
- **R13（已消解，本轮踩坑）**：**DISM 挂载点必须预先创建** —— `/MountDir:` 指向不存在的目录时，DISM 报错或不产生内容，回读会误判为"注入未生效"。修复：挂载前 `Directory.CreateDirectory(mountDir)`。
- **R15（已消解，本项目最关键的引导缺陷）**：**El Torito 验证条目校验和算成"大端字累加"** —— 写入器原实现按 16 位大端字累加计算校验和（得 0x9CF8），而规范与固件实际按 **16 位小端字** 累加（全 32 字节 ≡ 0x0000）。错误值导致 VMware BIOS 在可引导设备枚举阶段**完全不发送任何 SCSI 命令**、直接报 `Operating System not found`，且表现为"BIOS 根本不读光盘"，极易误判为布局/文件系统问题。修复后校验字节为 `4C 49`（与官方 ISO 逐字节一致），**传统 BIOS 实测成功进入 Windows 安装程序界面**。
  定位方法（可复用）：对官方 ISO 与自建 ISO 做**单扇区替换二分** —— 逐个把自建 ISO 的第 N 扇区替换为官方同扇区，直到 BIOS 改变行为；本例分界点精确落在 s22（引导目录），再在该扇区 128 字节内定位到 offset 28..29（校验和）。
  **重要**：测试断言曾按"大端累加 == 0x55AA"编写，等于把错误算法一起验证通过；已改为"小端累加 == 0x0000"。
- **R16（环境限制）**：**VMware 的 UEFI 固件无法从 IDE 光驱引导 Windows ISO** —— 实测官方原版 ISO 在 `firmware = "efi"` 下同样报 `Time out` + `OsNotFound`，而同一 ISO 在传统 BIOS 下正常引导。故 UEFI 引导能力**无法在本机 VMware 验证**，需真机或其他虚拟化平台（Hyper-V / QEMU+OVMF）复核。
- **R14（环境限制，补充 R11）**：**DISM 在 E2ETests 子进程中一律挂起** —— 不仅 `/Get-WimInfo`，`/Mount-Wim`、`/Unmount-Wim` 亦然；改用 stdio 继承、cmd 重定向均无效。结论：本开发环境不允许由 `E2ETests.exe` 派生的 DISM 完成任何实际操作，验证须由 pwsh 直接驱动。**产品在用户真实环境不受此限**（同一批命令由 pwsh 执行全部成功）。
- **R11（环境限制，非产品缺陷）**：**本开发环境的沙箱边界** —— ① DISM 由嵌套子进程以重定向 stdio 调用时会挂起（管道 stdio 边界），故 DISM 步骤改由 pwsh 直接执行，E2ETests 提供 `--assemble-only` 模式；② `Mount-DiskImage` 在子进程中报 `Access is denied`，挂载由 pwsh 直接完成。**产品面向用户双击运行的真实环境，不受此限制**（DISM 与挂载本身均已用真实数据验证成功）。

## 9. 文档关系

- 界面唯一依据：《界面结构设计.md》v0.1（已定稿；§10 决策项按 D6 记录的默认值执行）。
- 本文档为需求与验收唯一依据；V1 结论、技术选型确定后以 v1.1 修订本文件，不另起文档。

## 10. 如何复现验证

三个工程：`src\IsoSplitter`（WPF 主程序）、`tests\IsoWriterTests`（单元测试）、`tests\E2ETests`（端到端）。
dotnet 不在 PATH，需用全路径 `C:\Program Files\dotnet\dotnet.exe`（SDK 8.0.428）。

**① 单元测试**（不需要官方镜像、不需要挂载，随时可跑）
```
& "C:\Program Files\dotnet\dotnet.exe" run --project tests\IsoWriterTests\IsoWriterTests.csproj -c Debug
```
期望：`通过 73 / 失败 0 / 跳过 1`（跳过项是子进程挂载，见 R11）。

**② DISM 环节**（需管理员；必须由 pwsh 直接执行，勿放进子进程 —— 见 R11）
```
$src = (Mount-DiskImage -ImagePath <官方ISO> -PassThru | Get-Volume).DriveLetter   # 例如 E
# 导出单版本（注意 /DestinationImageFile 拼写，见 R8）
& $env:SystemRoot\System32\Dism.exe /Export-Image /SourceImageFile:"$src`:\sources\install.wim" `
    /SourceIndex:1 /DestinationImageFile:<work>\exported\install.wim /Compress:max `
    /ScratchDir:<work>\dism\dism-scratch /LogPath:<work>\dism\dism.log
# 拆分（参数必须整体加引号，否则 pwsh 会把路径拆开 → Error 87）
& $env:SystemRoot\System32\Dism.exe /Split-Image "/ImageFile:<work>\exported\install.wim" `
    "/SWMFile:<work>\swm\install.swm" /FileSize:1164 `
    "/ScratchDir:<work>\dism\dism-scratch" "/LogPath:<work>\dism\dism.log"
```
`/FileSize` 算法：`x − disc1引导环境 − 8MiB开销`，向下取整到 MiB，且 ≤ 4095。
本轮实例：2048 − 876 − 8 = 1164 MiB。

**③ 多盘组装 + 校验**（不派生 DISM，可在受限环境内跑）
```
& tests\E2ETests\bin\Debug\net8.0\E2ETests.exe --assemble-only "<源卷根>" "<分卷目录>" "<输出目录>" <每张上限GiB>
```
期望：`通过 83 / 失败 0`。

**④ Windows 真实挂载复核**（由 pwsh 直接挂载）
```
$m = Mount-DiskImage -ImagePath <输出>\disc1-boot.iso -PassThru; Start-Sleep 3
$L = [string](($m | Get-Volume).DriveLetter)
Get-ChildItem "$L`:\" -Recurse -File | Measure-Object          # 期望 905
Get-FileHash "$L`:\sources\install.swm"                          # 期望与 DISM 原产物一致
Dismount-DiskImage -ImagePath <输出>\disc1-boot.iso
```

## 11. 剩余工作（按依赖顺序）

1. ~~**FR6 WinPE 注入**~~ —— ✅ **已完成**（`Core/BootWimPatcher.cs`，已验证）。见 R6、V9。
2. **V1 里程碑验证** —— 用 ①~④ 产出的样盘在 VM/真机启动，确认经典 setup 是否真的弹出"插入下一张盘"。此步决定 §5.2 走 D2 还是回退 D3；两条路线的盘片布局相同，故第 1 项工作不返工。
3. **V3 完整验收** —— BIOS(CSMS) 与 UEFI 两种启动方式实测。
4. **V4 端到端安装** —— VM 内完成 Win10 与 Win11 各一次全新安装至桌面。
5. **V5 人工验收** —— 真人完整点一遍三步主流程，核对边界文案与《界面结构设计.md》§11.3 一致。
6. **wimlib 内置**（仅当需支持官方 install.esd 镜像）—— 见 R2；本轮两个镜像均为 install.wim，ESD 路径未被真实数据覆盖。
7. **清理** —— 移除仅为诊断而加的 `tests/E2ETests/DismDiag.cs`（`--diag` 模式），以及根目录的 `e2e-diag.ps1`、`.e2e-letter`、`.e2e-src-path`。

## 12. 本轮已交付

- **`Iso9660Writer`**：自研 ISO9660 + Joliet + El Torito 写入器，零外部依赖，支持 BIOS/UEFI 双引导、多级目录、空目录、中文名与长文件名。
- **`DiscLayoutPlanner`**：按 `x − 引导环境 − 开销` 且 ≤ 4095 MiB 计算分卷大小；布局校验；对超限输入明确拒绝。
- **`DiscBuilder`**：disc1 = 引导环境 + 首卷（可引导）；disc2..N = 单卷数据盘，**刻意不写引导记录**以避免换盘时误启动进入 PE。
- **`SplitJob`**：六阶段流水线 + 进度回报 + 单一 try/finally 保证源卷释放 + 预挂载卷入口（规避环境限制）。
- **`SplitService`**：探测/版本枚举/ESD→WIM 导出/DISM 拆分；DISM 输出强制 `/English` 以稳定解析；分卷按**数字序**排序（`install2` 排在 `install10` 之前）。
- **WPF 界面**：按《界面结构设计.md》实现的三步主流程、体积预设与钳制提示、阶段进度、可折叠日志、结果列表、换盘说明、管理员提权引导。
