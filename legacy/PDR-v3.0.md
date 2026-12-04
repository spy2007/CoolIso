# PDR v3.0 — Windows 镜像拆分工具（基于 FirPE 双内核）

版本：v3.0（收敛定稿版） 日期：2026-11-29
状态：**已收敛 —— 待开工**（基准版；取代 v1.0《PDR.md》与 v2.0《PRD-v2.0-FirPE.md》的全部技术路线描述）
项目性质：**个人自用工具 + 开源发布（GitHub）**

> 版本关系：`PDR.md`(v1.0) 与 `PRD-v2.0-FirPE.md`(v2.0) 转为历史存档，其**已验证资产与踩坑经验**（§15 附录 A）继续有效并在本文引用；技术路线以本文为准。
> 界面依据：《界面结构设计.md》结构沿用，**须按 §16 同步修订**（文案与阶段清单）。

---

## 0. 本轮两项需求的落定结果

| 你的要求 | 落定 | 连带影响 |
|---|---|---|
| **个人自用，且将签署开源协议、发布到 GitHub** | 项目定位为**免费/非商业开源项目**；FirPE 的「非盈利非商业用途」限制由此**满足**，原 B2 阻塞**解除**。须履行 MPL-2.0 署名义务（§4） | 加入 §4 许可与开源发布章节；新增发布形态约束（GitHub Release 2 GiB 上限） |
| **既兼容旧机型，也兼顾新机型，用户可自行选择** | **内置 FirPE 双内核，拆分时由用户下拉选择**（旧机→V1.9.x/23H2；新机→V2.1.x/25H2）；**Win03PE 明确排除**（32 位，无法安装 Win10/11） | D11 转正为「双内核可选」；体积模型按所选内核分别计量；§8 兼容性矩阵 |

**结论：v2.0 遗留的 B1（版本锁定）、B2（许可）两项阻塞全部关闭。** 仅余 **B3（FirPE 拉起机制实测）** 为开工前置验证项。

---

## 1. 项目定位

- **主用途**：作者个人自用——把装不进单张 DVD 的 Win10/Win11 官方镜像拆成多张可启动 ISO，分卷换盘安装同一系统。
- **次用途**：以开源项目形式发布到 GitHub，供同好使用与改进。
- **不追求**：商业发行、企业部署、规模化批量作业。因此功能保持精简，不为商业化需求预留复杂度（例如不做多语言、不做批量队列、不做静默服务）。

---

## 2. 项目目标（一句话）

做一个 Windows 桌面小工具：选择微软官方 Windows 镜像 → 选择输出位置 → 点击开始，即把一张装不进单张 DVD 的 Win10/Win11 官方镜像，拆分成**多张各自小于设定体积的可启动 ISO**，**以内置的第三方 FirPE 作为引导环境**，通过**分卷换盘**的方式安装**同一个 Windows 系统**。

---

## 3. 决策记录（已全部收敛，无待定项）

| # | 事项 | 决策 | 状态 |
|---|------|------|------|
| D1 | 拆分模型 | **单版本跨盘连续安装**（不是"每盘一个版本"，不是"纯文件分块"） | ✅ |
| D2 | 换盘时机 | ⚠️ **已降级，不再是设计目标**。实测 FirPE **不含** `sources\setup.exe`，经典 setup 换盘路线需把官方安装程序文件集（~900 MiB）也塞进 disc1，与 4.38 GiB 冲突。详见 [DESIGN-CORRECTION](third_party/FirPE/DESIGN-CORRECTION.md) | ⛔ 降级 |
| D3 | **主路径（原兜底，已转正）** | **PE 引导 + 用 FirPE 自带装机工具一次装完**：disc1 开机进 FirPE → 钩子调用 EasyRC/CGI 等，源指向 `sources\install.swm`；多盘时先把 disc2..N 的分卷收集到硬盘同一目录 | ✅ **转正为主路径** |
| D4 | 目标镜像 | Win10 与 Win11 官方 ISO 均支持（含 24H2+ 新安装程序场景，改用 PE 内工具安装，不受其安装程序变化影响） | ✅ |
| D5 | 使用流程 | 严格三步：选镜像 → 选输出 → 开始；体积上限 x 可调（受 D9 约束） | ✅ |
| D6 | 界面结构 | 沿用《界面结构设计.md》单窗口 5 分区 / 4 状态机；文案与阶段清单按 §16 修订 | ◐ 结构定稿，文案待同步 |
| **D7** | **技术原则（路线重置）** | **放弃"零额外安装 / 自研引导"**。引导环境改为**内置第三方 FirPE**；镜像生成与分卷**自研为主、三方兜底** | ✅ 已确认 |
| D8 | 技术栈 | **C# WPF，.NET 8（net8.0-windows）**，自包含单文件发布；`Process` 调外部命令；界面（MainWindow）与逻辑（Core）分层 | ✅ |
| D9 | 体积双约束 | **①单文件硬上限 4.00 GiB**（4,294,967,295 B，ISO9660 extent 长度 32 位，ECMA-119 §9）：每个 `installN.swm` 及引导环境内任何单文件不得超；**②单张盘容量上限 4.38 GiB**（单层 DVD-R 标称 4.7 GB 实约 4.38 GiB）。用户设的 x 是②，分卷大小由 `DiscLayoutPlanner` 按 `x − PE引导环境 − 结构开销` 算出并受①截断 | ✅ |
| D10 | PE 来源与分发 | **工具内置/捆绑 FirPE**（不再要求用户另装 PE） | ✅ |
| **D11** | **PE 内核与可选择性** | **内置双内核，用户拆分时自行选择**：<br>· **兼容内核** = FirPE **V1.9.x（Win11 23H2）** → 覆盖旧机型（含缺 SSE4.2 的 CPU）<br>· **新硬件内核** = FirPE **V2.1.x（Win11 25H2）** → 覆盖新平台、新驱动<br>· **Win03PE 不纳入**（32 位，无法安装 Win10/11，仅维护用途）<br>· 另提供**手动指定 PE ISO** 入口（精简发行版用） | ✅ 已确认（原 B1 关闭） |
| D12 | 启动编排 | **FirPE 负责引导 + 用 PE 内工具完成安装**（不是"交给经典 setup 换盘"）。钩子不拉 `setup.exe`（盘上没有），而是调 EasyRC/CGI 并指向 `sources\install.swm` | ✅ 已确认（2026-11-29 修正） |
| D13 | 工具链 | **自研为主、三方兜底**：默认自研 ISO9660 写入器 + 系统自带 DISM；ESD 解密、超大单文件、FirPE 引导链重建失败时，允许调 FirPE 自带工具或 oscdimg/xorriso/wimlib | ✅ 已确认 |
| **D14** | **许可与开源** | 本项目**免费、非商业**发布；**自身代码建议 MPL-2.0**（与 FirPE 同族、文件级 copyleft、无冲突）或 MIT；**内置 FirPE 部分保持 MPL-2.0 并单独存放**；须履行「此作品修改自 FirPE」署名 + 官网链接 | ✅ 已确认（原 B2 关闭） |
| D15 | 发布形态 | **完整版**（内置双内核）与**精简版**（不内置 PE，运行时选用户自备 FirPE ISO）并行发布 | ✅ 新增 |
| D16 | 安全与溯源 | 内置 FirPE 资产须记录**来源 URL + SHA-256 + 版本号**，随包发布校验值；README 标注唯一官网 `www.firpe.cn`（官方警示存在假冒站点投放病毒） | ✅ 新增 |
| D17 | 管理员权限 | 未提权时界面内引导"以管理员身份重启"，不直接报错退出 | ✅ |
| D18 | 精简原则 | 只内置 FirPE 的**引导内核 + 最小接口目录**，不捆绑其全套插件/工具集（ESD 兜底仅调用其已有工具，不追加） | ✅ |
| D19 | 语言与范围 | 中文单语言界面；仅 Win10/Win11，不含 Win7 及更早 | ✅ |
| D20 | 失败处理 | 任一阶段失败不留损坏的"看似成功"产物；重试可复用已完成阶段；取消时询问是否清理半成品 | ✅ |

---

## 4. 开源与许可（v3.0 新增，必须落地）

### 4.1 FirPE 授权义务（合规底线）

FirPE 授权为：**MPL-2.0 源码 + 「所有非盈利非商业用途」+ 保留随时收回权**。本项目个人自用且免费开源 → 落在授权范围内。但分发时必须满足：

1. 修改后发布的页面（含 GitHub README / Release 说明）**显著标注「此作品修改自 FirPE」**，并附 **`https://firpe.cn` 超链接**（不得故意缩小、加删除线、或塞进二级页面）。
2. 内置 FirPE 部分**保留 MPL-2.0 许可文本**，在其所在目录（如 `third_party/FirPE/LICENSE`）单独存放。
3. 不得用于商业用途；README 中明示"本工具免费、非商业"。
4. 若修改了 FirPE 的源码文件（本项目一般只改二进制与接口目录脚本，不改源码），须公开对应修改后的源码。

### 4.2 本项目自身许可（建议）

| 方案 | 说明 | 建议 |
|---|---|---|
| **MPL-2.0** | 与 FirPE 同族，文件级 copyleft，聚合无冲突，GitHub 上最省事 | ⭐ **首选** |
| MIT | 最宽松、最普及；与内置 MPL 二进制聚合也合法 | 可接受 |
| GPL-3.0 | 与 FirPE 的「非商业」附加限制存在兼容争议 | ❌ 不建议 |

> 采用 MPL-2.0 时，本项目**自有源码**与 `third_party/` 下 FirPE 资产边界清晰，互不污染。

### 4.3 第三方组件清单（FR11 的数据源）

| 组件 | 用途 | 许可 | 分发方式 |
|---|---|---|---|
| FirPE（V1.9.x / V2.1.x 内核） | disc1 引导环境 | MPL-2.0 + 非商业 | 内置（完整版）/ 用户自备（精简版） |
| FirPE 内置 EasyRC / Dism++ | ESD 解密兜底（可选调用） | 见 FirPE 及其上游 | 随 FirPE |
| DISM | WIM 导出/拆分 | Windows 系统自带 | 不随包分发 |
| oscdimg / xorriso / wimlib | 写入器兜底（仅在需要时） | 各自许可 | **如需随包须逐一审查**（R22） |

### 4.4 GitHub 发布形态与体积约束

- **Release 单个 asset 上限 2 GiB** —— 完整版（双内核）安装包约 2 GiB+，**须拆成两个 asset**（如 `ISOSplitter-full-win11pe.zip` 与 `...-23h2.zip`），或主程序与 PE 包分离。
- 仓库本体**不放二进制**（超出 50 MB 建议上限），一律走 **Release + Git LFS 或外部校验清单**。
- README 必须包含：用途、三步流程、**免责声明**（第三方 PE 与微软镜像的授权归属）、PE 校验值、换盘说明入口。

---

## 5. 功能需求（FR）

- **FR1 三步主流程**：选官方 ISO（含拖放）→ 选输出目录 → 点开始；运行中可取消并询问清理半成品。
- **FR2 体积上限**：每张 ISO ≤ x（预设 DVD-R 4.38 / 自定义 0.5–8.0，默认 **4.38 GiB**）。
- **FR3 镜像预处理**：识别 `sources\install.wim|install.esd`；WIM 用系统 DISM `/Export-Image` 单版本导出；**加密 ESD 优先用 FirPE 自带 EasyRC/Dism++ / wimlib 兜底解密**；多版本 MVP 取首版本，界面预留版本下拉。
- **FR4 分卷拆分**：`DISM /Split-Image` 按 x 产出 `install.swm, install2.swm …`；按**数字序**排序（`install2` 先于 `install10`）。
- **FR5 多张可启动 ISO 生成**：**disc1** = 所选 PE 内核 + 最小接口目录 `\FirPE\` + 首卷 `install.swm`（BIOS/UEFI 双引导链原样保留）；**disc2..N** = 仅本盘分卷 `installN.swm`，卷标含盘号，**刻意不写引导记录**（防止换盘误启动进 PE）。
- **FR6 FirPE 钩子注入（已按实测修正）**：向 disc1 注入 `\FirPE\Hooks\afterDesktop.cmd`，使 FirPE 进桌面后自动开始安装。
  - **不再拉 `setup.exe`** —— 实测 FirPE ISO **不含** `sources\setup.exe`（它是纯维护 PE）。钩子改为调用 PE 自带装机工具：
    **EasyRC V3**（`X:\Program Files (x86)\系统部署\EasyRC\EasyRCV3.exe`，支持 WIM/SWM/ESD）或 **CGI**（`...\系统部署\CGI\CGI.exe`）。
  - **源指向** disc1 上的 `sources\install.swm`（首个分卷），由钩子以参数或 ini 传入。
  - **盘符定位**：用 `%~d0` 反推脚本自身所在盘（disc1 光驱），**不用 `%USBDrive%`**（官方定义为「U盘:\FirPE」，光盘下无意义）；
    并保留遍历 `D..Z` 探测 `sources\install.swm` 的回退（R21/R26）。
  - **编码**：脚本必须 GBK/ANSI、无 BOM（`cmd.exe` 按 ANSI 解析，BOM 会导致首行出错）。已实现于 `tools/DiscProbe` 的 `hooks` 命令。
  - **不破坏性注入**：只新增 `\FirPE\` 目录，不改 PE 二进制（P-A 路线，规避 R27）。
- **FR7 PE 内核选择（新）**：界面提供「引导内核」下拉：`兼容（旧机型 · 23H2）`（默认）/ `新硬件（新机型 · 25H2）` / `手动指定 PE ISO`；显示所选内核的估算体积与预估盘数。
- **FR8 进度与日志**：阶段清单 + 百分比进度 + 可折叠命令日志；失败定位阶段并给原因与重试。
- **FR9 结果展示**：列出全部 ISO（大小、"第一张：含 FirPE 引导"），一键打开目录、查看换盘说明。
- **FR10 管理员权限**：未提权时引导"以管理员身份重启"。
- **FR11 第三方声明与许可**：关于页/帮助内提供 §4.3 组件清单、许可、FirPE 署名与链接（满足 MPL-2.0 与 D14）。
- **FR12 安装与换盘说明**：内置对话框，文案随 V1 结论（D2/D3）分支；必须写明"disc1 开机进入 FirPE → 自动进入经典安装程序 → 按提示换盘"，并注明 FirPE 为 PE 来源。

---

## 6. 非功能需求（NFR）

- **NFR1 运行环境**：Windows 10/11 x64；.NET 8（net8.0-windows）自包含单文件。
- **NFR2 输入**：微软官方渠道 ISO；兼容中文/空格路径、网络盘、光驱直读。
- **NFR3 体积**：每张 ISO ≤ x 且每个分卷 ≤ 4.00 GiB；默认 x = 4.38 GiB（统一为 D9 口径，废止 v1.0 中"默认 4.00 GiB"的矛盾表述）。
- **NFR4 可靠性**：见 D20。
- **NFR5 响应性**：ESD 转换/WIM 拆分可能数十分钟，必须有心跳进度，界面不假死。
- **NFR6 合规**：分发包含 MPL-2.0 文本、FirPE 署名与链接、非商业声明（§4.1）。
- **NFR7 可复现**：内置 PE 版本、来源 URL、SHA-256 记录在 `third_party/FirPE/SOURCE.md`，可离线复核（D16）。
- **NFR8 可维护**：PE 内核以"资产包"形式与主程序解耦，升级 PE 不需改主程序代码。

---

## 7. 技术路线

### 7.1 现状边界（务必先读）

- **本文档阶段尚未改动任何代码。**
- **已具备（v1.0 已验证，复用）**：`Iso9660Writer`（自研 ISO9660+Joliet+El Torito，V6/V8 通过）、`DiscLayoutPlanner`、`DiscBuilder`、`SplitJob`、`SplitService`（DISM 封装）、WPF 界面骨架、§15 附录 A 全部踩坑修正。
- **待实现（v3.0 新增）**：① PE 双内核资产内置与解耦（FR7/NFR8）；② FirPE 启动脚本注入器（FR6）；③ disc1 组装改以 PE 内核为基底（§7.3）；④ El Torito 引导映像的**通用原样提取**（§7.4，关键）；⑤ ESD 走 FirPE 工具的兜底封装；⑥ 第三方声明 UI（FR11）；⑦ 开源骨架（LICENSE/README/third_party/校验清单）。

### 7.2 流水线架构

```
[MirrorProbe]           探测官方 ISO → install.wim|esd、版本数、大小
      │
      ▼
[MirrorPrep]            WIM: DISM /Export-Image 单版本导出
                        ESD: FirPE 自带 EasyRC/Dism++ 或 wimlib 兜底解密
      │
      ▼
[PeProfileResolver]     按用户所选内核(FR7) → 载入对应 PE 资产包 + 实测引导环境体积
      │
      ▼
[DiscLayoutPlanner]     分卷大小 = x − PE引导环境 − 结构开销，且 ≤ 4095 MiB 且 ≤ 4.00 GiB
      │
      ▼
[DismSplit]             DISM /Split-Image → install.swm, install2..N.swm
      │
      ▼
[PeIntegrator]          以 PE 内核为基底 + 最小接口目录 \FirPE\ + 注入 afterDesktop.cmd
                        + 从原 PE ISO 原样复制 El Torito 引导映像
      │
      ▼
[DiscBuilder]           disc1 = PE 引导环境 + 首卷（可启动，双引导）
                        disc2..N = 仅本盘分卷（无引导记录）
      │
      ▼
[Iso9660Writer]（主）  /  xorriso 追加法（兜底，见 §7.4）
```

### 7.3 引导与自动拉起

- **引导来源**：disc1 引导内核 = 所选 FirPE 的 Win11PE `boot.wim`；BIOS（GRUB4）与 UEFI 链**原样沿用 FirPE 出品**，不自研 El Torito（v1.0 的 R15 坑不再相关）。
- **注入策略**：优先 P-A 接口目录（不改 PE 二进制，风险最低、可逆、升级 PE 不冲突）；P-A 实测失败才用 P-B 改 boot.wim。
- **启动链冲突警惕**：FirPE 桌面由 `PECMD.ini` 接管；`winpeshl.ini` 若与 PECMD 并存可能被覆盖或抢跑 → P-B 必须先读 PE 内既有 `winpeshl.ini`/PECMD 配置再定改法。

### 7.4 ISO 组装与引导映像（关键新风险）

> **v1.0 的结论不可沿用——本项已实证（2026-11-29）。**
> v1.0 §R3 证明过:官方 Windows ISO 的隐藏引导映像与卷内 `boot\etfsboot.com`、`efisys_noprompt.bin` **逐字节相同**,故可直接引用可见文件。
> **但 FirPE 不成立**:实测 FirPE V1.9.3 / V2.1.1 两个 ISO 的根目录**均不存在** `BOOT\ETFSBOOT.COM` 与 `EFI\MICROSOFT\BOOT\EFISYS.BIN`;
> 而其 El Torito BIOS 引导映像哈希 `F425E135…E8A6D932` 与**官方 Win10 ISO 的引导映像逐字节相同**(即均为微软 `bootmgr` 引导扇区),EFI 项 `9E4E2C4F…E5C57BA2` 亦然。
> **结论:引导映像只存在于引导目录区,没有同名可见文件可引用。必须原样提取。**

**因此 disc1 组装采取"读引导目录、原样复制"策略：**
1. 解析 FirPE 原 ISO 的 **El Torito 引导目录**（Validation Entry / Initial Entry / Section Entry），取得每个引导映像的 **LBA + 扇区数 + platform（0x00/0xEF）+ 校验特性**；
2. 按 LBA 读原始字节，**逐字节复制**，不接受"找同名可见文件"的等价假设；
3. 在自研写入器的引导目录中按原参数重建条目（含 **16 位小端字累加校验和 ≡ 0x0000** —— v1.0 R15 的教训，务必回归）；
4. **兜底路线**：若重建后固件不识别（症状：BIOS/VMware 完全不发 SCSI 命令、报 `Operating System not found`），改用 **xorriso 在 FirPE 原 ISO 上追加文件**（`-indev`/`-outdev`/`-map`），保留原引导记录不动，仅新增 `sources\install.swm` 与 `\FirPE\`。

### 7.5 体积

- `DiscLayoutPlanner` 的 `PE 引导环境` 入参**按所选内核分别实测**（兼容内核与 25H2 内核体积不同），并包含 `\FirPE\` 接口目录与脚本开销。
- 每个 `installN.swm` 强制 ≤ 4.00 GiB（D9①）；自研写入器不支持 UDF（R5）。

### 7.6 工具链

- 默认：`Iso9660Writer` + 系统自带 `DISM`。
- 兜底触发：ESD 解密、自研写入器处理不了的结构、引导链重建失败 → `oscdimg`/`xorriso`/`wimlib`。
- **注意**：兜底工具若随包分发，须纳入 §4.3 合规清单（R22）；**作者个人自用阶段可本机安装，开源发布时优先改为"可选外部依赖提示"以免污染许可**。

---

## 8. 兼容性与 PE 内核矩阵

| 目标机型 | 建议内核 | 理由 |
|---|---|---|
| 2020 年后新平台（含 VMD、新 NVMe、新网卡） | **V2.1.x（25H2）** | 新驱动、新硬件支持；需 CPU 支持 SSE4.2 |
| 2010–2019 主流旧机 | **V1.9.x（23H2）** ← **默认** | 官方定位"兼容性极佳，适用于所有新旧电脑" |
| ~2010 年前、**缺 SSE4.2** 的 x64 CPU | **V1.9.x（23H2）** | 25H2 内核明确不支持缺 SSE4.2，会启动失败 |
| 32 位 / 无 x64 的远古机 | **不支持** | Win10/11 需 x64 PE；**Win03PE 为 32 位，不能安装 Win10/11**（D11） |
| 开启 Secure Boot 且仅信任 CA2023 | **需实测** | `UEFI CA_2011` 已于 2026-06 过期；FirPE 的"双分区证书"方案面向 U 盘，ISO 形态能否覆盖须验证（R23） |

**用户可选择性（D11/FR7）**：下拉三选一，默认「兼容（23H2）」；界面需回显所选内核体积与预估盘数，避免用户不知代价。

---

## 9. 发布形态

| 版本 | 内容 | 体积（估） | 适用 |
|---|---|---|---|
| **完整版** | 主程序 + **双内核**（23H2 + 25H2） | 2 GiB+ → **必须拆多个 Release asset**（§4.4） | 离线、开箱即用 |
| **标准版** | 主程序 + **单个内核**（默认 23H2） | ~1.2 GiB | 多数人 |
| **精简版** | 仅主程序，运行时**手动指定自备 FirPE ISO** | ~数十 MB | 想自选/自行升级 PE；也是对冲 FirPE 上游变更的形态 |

> 建议：GitHub 主推**标准版 + 精简版**，完整版以两个 asset 或"内核补充包"形式提供。

---

## 10. 用户流程

### 10.1 拆分流程（工具内）
选 ISO（校验并回显 esd/wim、版本数、大小）→ 选输出目录（显示可用空间）→ 选引导内核（FR7，默认兼容）→ 调体积上限（默认 4.38 GiB）→ 开始 → 阶段进度（读取 → WIM/ESD 预处理 → Split-Image → 组装 PE 引导环境 → 注入启动脚本 → 生成 disc1..N）→ 结果列表 → 打开目录 / 查看换盘说明。

### 10.2 安装流程（目标机器，按 D3 主路径）
刻录 disc1..N → **disc1 开机（BIOS/UEFI）进入 FirPE** → **FirPE 桌面阶段由 `\FirPE\Hooks\afterDesktop.cmd` 自动启动装机工具（EasyRC/CGI）** → 源指向 disc1 的 `sources\install.swm` → 提示插入 disc2..N 并把后续分卷收入硬盘同一目录 → 一次安装完成 → 重启进入 OOBE。

> 说明：FirPE 不含 `sources\setup.exe`，故不走"经典 setup 换盘"。详见 [DESIGN-CORRECTION](third_party/FirPE/DESIGN-CORRECTION.md)。
---

## 11. 第一版不做

- 每盘一个版本的多版本打包；无人值守应答文件；TPM/硬件检查旁路。
- U 盘 FAT32 4 GB 单文件优化（本工具目标是 DVD）。
- Win7 及更早镜像。
- 批量队列、断点续传、多语言界面、主题美化。
- ⚠️ **【新增】不内置 FirPE 的 Win03PE（D11）与全套插件（D18）**。
- 不提供自动联网下载 PE（保持离线、可审计）。

---

## 12. 验收标准

| 编号 | 验收项 | 方法 | 状态 |
|---|---|---|---|
| V1 | ~~经典 setup 跨盘换盘行为~~ | - | ⛔ **作废**：D2 已降级，不再依赖该行为（见 [DESIGN-CORRECTION](third_party/FirPE/DESIGN-CORRECTION.md)） |
| V2 | 拆分产物体积 | 每张 ISO ≤ x 且每个 swm ≤ 4.00 GiB；**双内核各回归一次** | ◐ v1.0 @2.0GiB 已过；换内核对须重测 |
| V3 | disc1 可引导 | BIOS 与 UEFI 两种方式均能进 FirPE | ✅ **BIOS 双平台通过**（VMware + Hyper-V 均到 OOBE）。⚠️ UEFI 未能实测：本机 Hyper-V Gen2 连微软原版 ISO 都报 `boot loader failed`，属环境限制（见 R29） |
| V4 | 端到端安装 | VM 完成 Win10 与 Win11 各一次全新安装至桌面 | ◐ **Win10 已到 OOBE，两平台各一次**（VMware BIOS / Hyper-V Gen1）；Win11 待做 |
| V5 | 三步主流程 | ≤3 次关键点击；文案与界面设计一致 | ◐ 代码就绪，未人工验收 |
| V6 | 自研写入器正确性 | 单测 + 大目录回归 + 真实组装 | ✅ v1.0（73/1620/83 全过） |
| V7 | DISM 环节正确性 | 真镜像导出 + 拆分 + 复核 | ✅ v1.0 |
| V8 | 组装 + Windows 真实挂载 | disc1 由 Windows 挂载按名读取、哈希一致 | ◐ **须按 PE 版 disc1 重做** |
| V9 | ~~官方 boot.wim 注入 winpeshl.ini~~ | — | ⛔ **作废**（改由 V10 覆盖） |
| **V10** | **FirPE 钩子注入** | 注入 `afterDesktop.cmd` → 自动进桌面并执行安装流程 | ✅ **已达成**：钩子自动执行、可见窗口、分区/DISM/写引导全部完成 |
| **V11** | **开源与许可合规** | 仓库含 LICENSE、`third_party/FirPE` 许可与 SOURCE.md（URL+SHA-256）、README 含「此作品修改自 FirPE」+ 官网链接 + 非商业声明 | ⬜ 待做（§4） |
| **V12** | **双内核可选可用** | 两种内核各产出一次 disc1，均能进 PE | ◐ 引导结构已验一致；**完整装机仅验 V1.9.3** |
| **V13** | **El Torito 原样提取** | 自建 disc1 的引导目录与原 PE ISO 逐字段一致 | ✅ **已达成**：17/17 通过，引导映像逐字节一致 |

---

## 13. 风险登记

**沿用（与技术路线无关）**
- **R2（中）**：加密 ESD —— v3.0 改借 FirPE 自带工具兜底，该路径尚未真机验证。
- **R4（低）**：Win11 24H2+ 安装程序文件集变化，需实测。
- **R5（中）**：**UDF 不支持** —— 自研写入器仅 ISO9660+Joliet，单文件 ≤4.00 GiB；因分卷本就受限，不阻塞主流程。
- **R7/R8/R9/R10/R12/R13（已消解）**：DISM scratch/log 不可写、`/DestinationImageFile` 拼写、大目录跨扇区补白、Joliet 双字节填充、ReadOnly 属性、挂载点预建 —— 经验继续适用。
- **R11/R14（环境限制，非产品缺陷）**：开发环境子进程调 DISM/挂载的沙箱边界；真实环境不受限。

**FirPE 路线**
- **R15（已消解，历史）**：El Torito 校验和大小端错误 —— 结论继续作为**回归断言**保留（§7.4 步骤 3）。
- **R17（已关闭）**：~~许可不可行~~ → 项目定位免费非商业开源，落在 FirPE 授权内；义务见 §4.1。
- **R18（✅ 已解除，2026-11-29 实测）**：`\FirPE\` 在**光盘根目录**完全可用。实测链路：`pecmd.ini` → `WinPE_Hook afterDesktop` → `X:\Windows\hooks\afterDesktop.cmd` → 末尾 `if exist "%CustomHooks%\%~nx0" call ...`；其中 `ProfileRoot` 由 **`FindWinPEProfilePath.exe FirPE`** 动态搜索，实测**能识别 CDFS 光盘根目录**并返回 `E:\FirPE`。**P-A 方案（接口目录放光盘根）机制成立，无需改 PE 二进制。**
  实测附注（重要）：
  1. 该程序**只认各盘根目录**，不递归（`Y:\sub\FirPE` 返回空；`Y:\FirPE` 返回 `Y:\FirPE`）。
  2. 多个盘都有 `FirPE` 时**按盘符字母序取首个**，不优先光盘 → 见 R26。
  3. 钩子脚本会写 `X:\Users\Log.txt`（阶段启动/结束两条），可作排错锚点。
- **R19（中）体积基线漂移**：双内核体积不同且随版本变化；内核越大 → 单盘分卷越小、盘数越多。须锁定版本并精确计量。
- **R20（中）引导链脆弱性**：FirPE BIOS 依赖 GRUB4（`boot/grub/`）、UEFI 依赖 `EFI/Microsoft/Boot/BCD`；注入只可"加脚本"，**不得删链/精简文件**。
- **R21（低）盘符不确定性**：PE 下光驱盘符不固定，脚本必须动态探测。
- **R22（中）第三方再分发**：兜底工具随包分发须审查许可；开源发布优先改为"可选外部依赖"。
- **R23（中）Secure Boot 证书时效**：`UEFI CA_2011` 2026-06 过期；ISO 形态能否提供双证书链未验证。
- **⚠️ R24（高，新增，已实证）引导映像不可"同名替代"**：FirPE ISO 根目录**不存在 `BOOT\ETFSBOOT.COM` 与 `EFI\MICROSOFT\BOOT\EFISYS.BIN`**，而其 El Torito BIOS 映像哈希与官方 Win10 ISO **逐字节相同**（`F425E135…E8A6D932`）。若沿用 v1.0 的"可见文件即引导映像"结论，会得到**静默不可引导**的 ISO。必须走 §7.4 的原样提取 + 逐字段校验。
- **⚠️ R25（中，新增）供应链**：FirPE 官网警示存在假冒站点投放病毒。必须固定来源 URL、记录 SHA-256、README 标注唯一官网；下载与内置均需校验。
- **⚠️ R26（高，新增，实测发现）`\FirPE\` 会被硬盘抢先命中**：`FindWinPEProfilePath.exe` 按**盘符字母序**取第一个命中者，**不优先光盘**。若目标机某硬盘分区根目录恰好存在 `FirPE`，PE 会用它而不是 disc1 → 启动脚本不执行，表现为"进 PE 后什么都没发生"。
  缓解：① 脚本内以**自身所在盘**（`%~d0`）为准定位 `sources\setup.exe`，不依赖 `%USBDrive%`；② `\FirPE\config.ini` 写固定计算机名称作标识，启动时校验；③ 文档提示用户避免在硬盘根目录放 `FirPE`。
- **⚠️ R27（中，新增，实测发现）PE 内无 `winpeshl.ini`**：FirPE 的 Win11PE 启动完全由 `Pecmd.exe` + `X:\Windows\System32\pecmd.ini` 接管，镜像内**不存在 `winpeshl.ini`**。故 P-B 兜底须"新建"而非"覆盖"，并自行承担与 PECMD 链的兼容风险。
- **⚠️ R28（高，实测发现）存储控制器驱动**：Win10/11 官方映像**不含 LsiLogic/部分 RAID 驱动**。实测 LsiLogic 下装机全部成功，但启动立即 `INACCESSIBLE_BOOT_DEVICE`（0x7B）；**改用 SATA/AHCI 后一次成功进 OOBE**。缓解：① 文档明确建议 AHCI；② 若目标机为 RAID/NVMe/SCSI，需在 DISM 后额外注入驱动（后续 FR 扩展）；③ 安装前提示用户检查 BIOS 中 SATA 模式。
- **⚠️ R29（环境限制，非产品缺陷）本机 Hyper-V Gen2 无法引导任何 ISO**：实测 Gen2(UEFI) 下，**微软官方 Win10 原版 ISO** 同样报 `Microsoft Hyper-V UEFI - The boot loader failed`，而 Gen1(BIOS) 同一个 ISO 可正常启动进入安装程序。故本机无法验证 UEFI 路径；UEFI 代码分支（GPT+ESP+bcdboot /f UEFI）已实现并通过自检（`winload UEFI OK`），但**未经真机验证**。需在真机或其他虚拟化平台（QEMU+OVMF）复核。

---

## 14. 里程碑与剩余工作（按依赖顺序）

1. **M0 合规骨架**：建仓库、LICENSE（MPL-2.0）、`third_party/FirPE/{LICENSE,SOURCE.md}`、README（署名 + 非商业 + 免责），登记 PE 校验值（V11/D16）。
2. **M1 引导可行性（原 B3）—— ✅ 已完成（2026-11-29）**：实测 `FindWinPEProfilePath.exe` 能命中 **CDFS 光盘根目录**的 `FirPE`；确认 P-A 成立、P-B 不必启用。详见 [third_party/FirPE/M1-VERIFICATION.md](third_party/FirPE/M1-VERIFICATION.md)。
3. **M2 引导映像提取**：实现 El Torito 原样读取与重建，逐字段对齐 + 校验和回归（V13/R24）。
4. **M3 disc1 组装换基底**：`PeProfileResolver` + `PeIntegrator` + `DiscBuilder` 改造，回归 V6/V8（V2/V12）。
5. **M4 V1 里程碑验证**：2-disc 样盘实测换盘行为，回写 D2/D3（V1）。
6. **M5 端到端**：V3（BIOS+UEFI）、V4（Win10/Win11 各一次）。
7. **M6 界面与发布**：FR7 内核下拉、FR11 声明页、界面文案同步（§16）、V5 人工验收、Release 打包（§9）。
8. **清理**：v1.0 遗留诊断件（`tests/E2ETests/DismDiag.cs`、`e2e-diag.ps1`、`.e2e-letter`、`.e2e-src-path`）。

---

## 15. 附录 A：v1.0 已验证可复用资产（不随路线作废）

- **`Iso9660Writer`**：自研 ISO9660 + Joliet + El Torito，零外部依赖，BIOS/UEFI 双引导、多级目录、空目录、中文与长文件名。证据：单测 **73/73**、大目录 **1620/1620** 哈希一致、真实组装 **83/83**。
- **`DiscLayoutPlanner`**：按 `x − 引导环境 − 开销` 且 ≤ 4095 MiB 计算；超限输入明确拒绝。
- **`DiscBuilder`**：disc1 可引导、disc2..N 数据盘不写引导记录（防换盘误启动）—— 该设计**直接沿用**。
- **`SplitJob`**：阶段流水线 + 进度回报 + 单一 try/finally 释放源卷。
- **`SplitService`**：DISM 封装（`/English` 稳定解析、数字序排序、scratch/log 重定向）。
- **踩坑清单**：R7（scratch/log）、R8（`/DestinationImageFile`）、R9（跨扇区补白）、R10（Joliet 双字节填充）、R12（ReadOnly）、R13（挂载点预建）、R15（El Torito 小端校验和）。

## 附录 B：与 v2.0 的差异

| 项 | v2.0 | v3.0 |
|---|---|---|
| PE 内核 | 待锁定（B1 阻塞） | **双内核内置，用户可选**（D11） |
| 许可 | 待法务确认（B2 阻塞） | **免费非商业开源，落在授权内**（D14/§4） |
| 发布形态 | 未定 | **完整/标准/精简三形态**（D15/§9） |
| 溯源 | 未定 | **URL+SHA-256+官网标注**（D16/R25） |
| 引导映像 | 未识别为独立风险 | **提升为高风险 R24，单列 §7.4 与 V13** |
| 开工前置 | B1/B2/B3 | **仅 B3（R18）** |

## 附录 C：事实来源

- FirPE 官网（版本与双内核说明）：[firpe.cn](https://firpe.cn/page-247/)
- 官方文档 — 生命周期钩子（`afterDesktop.cmd`、Hooks 须 GBK）：[docs.firpe.cn/advanced/hooks](https://docs.firpe.cn/advanced/hooks/)
- 官方文档 — 个性化配置（`\FirPE\` 接口目录、`Tools`/`Startup` 自动运行）：[docs.firpe.cn/feature/configguide](https://docs.firpe.cn/feature/configguide/)
- 官方文档 — 启动盘与 ISO 生成：[docs.firpe.cn/feature/bootdisk](https://docs.firpe.cn/feature/bootdisk/)
- 授权信息（MPL-2.0 + 非盈利非商业 + 修改署名要求）：[Edgeless Wiki · FirPE 授权](https://wiki.edgeless.top/v2/cooperation/FirPE.html)
- ISO 体积参照（历史版本约 0.6–1.1 GiB）：[Internet Archive FirPE 集合](https://archive.org/download/FirPE_COLLECTION_ZH-CN_ISO)

---

## 16. 界面文档待同步清单（《界面结构设计.md》）

1. **§2 步骤区**：新增「引导内核」下拉（兼容 23H2 / 新硬件 25H2 / 手动指定 ISO）+ 体积与预估盘数回显（FR7）。
2. **§3 阶段清单**：新增「组装 PE 引导环境」「注入 FirPE 启动脚本」两个阶段；"install.esd → wim" 改为"WIM/ESD 预处理"。
3. **§5 换盘说明**：「用 disc1 开机进 PE」→「用 disc1 开机进入 **FirPE**」；补充"自动进入经典安装程序"。
4. **§1/关于**：新增「第三方组件与许可」入口（FR11/§4.3）。
5. **§11.3 文案常量表**：补「体积上限 >4.00 GiB」的一致口径（D9）、内核选择相关提示文案。
