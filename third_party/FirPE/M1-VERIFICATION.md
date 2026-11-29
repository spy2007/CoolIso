# M1 引导可行性实测报告（R18 结案）

日期：2026-11-29
结论：**R18 已解除 —— `\FirPE\` 接口目录在光盘根目录完全可用，P-A 方案成立，无需改 PE 二进制。**
同时新发现两个风险（R26、R27），已回写 PDR v3.0 §13。

---

## 1. 测试对象

| 项 | 值 |
|---|---|
| 内核 A | `FirPE-V1.9.3.iso` · 1,197,846,528 B · SHA-256 `E237ADCB…A357807C` |
| 内核 B | `FirPE-V2.1.1.iso` · 1,218,586,624 B · SHA-256 `5E038C12…6D5823` |
| PE 内核 | `\BOOT\11PEX64.WIM` · 786,680,952 B · SHA-256 `6A912806…A09D05DA`（index 1 带网络 / 2 无网络） |
| 工具 | `tools/Get-FirPeAssets.ps1`、`tools/Read-IsoElTorito.ps1` |

---

## 2. 实测结果

### 2.1 El Torito 引导参数（两内核一致）

| 项 | 值 |
|---|---|
| 卷描述符 Boot Record | LBA 17，标识 `EL TORITO SPECIFICATION` |
| 引导目录 | **LBA 19** |
| Validation Entry 校验和字段 | `0x494C` |
| 小端字累加 | **`0x0000`** ✅（符合 ECMA-107；v1.0 R15 的教训已转为回归断言） |
| Key 字节 | `55AA` ✅ |
| BIOS 引导项 | Platform `0x00`，**LBA 37，8 扇区（4096 B）** |
| EFI 引导项 | Platform `0xEF`，**LBA 39，1 扇区（512 B）** |

### 2.2 【关键】引导映像没有同名可见文件

| 事实 | 证据 |
|---|---|
| FirPE ISO 根目录**没有** `BOOT\ETFSBOOT.COM` | 实测不存在 |
| FirPE ISO **没有** `EFI\MICROSOFT\BOOT\EFISYS.BIN` | 实测不存在 |
| 但其 BIOS 引导映像哈希 = **官方 Win10 ISO 的引导映像哈希** | 均为 `F425E135AAC26B55E2BAC655E62E2CE0B16255226C583D9AB43B2E93E8A6D932` |

> **这直接证伪了"引导映像等于某个可见文件"的假设（R24 成立）。**
> 引导映像只存在于引导目录区，disc1 组装**必须按 LBA 原样读取复制**。
> 另：该哈希与官方 Win10 一致，说明 FirPE 的 El Torito 路径走的是**微软 bootmgr 引导扇区**（ISO 根有 `BOOTMGR`、`BOOTMGR.EFI`、`GRLDR`、`BOOT\BCD`），而非纯 GRUB4。

### 2.3 启动链（PECMD 接管，无 winpeshl.ini）

```
El Torito(BIOS LBA37 / EFI LBA39)
   └─ BOOTMGR / BOOTMGR.EFI  →  BOOT\BCD  →  BOOT\BOOT.SDI + BOOT\11PEX64.WIM
        └─ X:\Windows\System32\Pecmd.exe  +  pecmd.ini
             └─ CALL WinPE_Hook <stage> [sync|async]
                  └─ 执行 X:\Windows\hooks\<stage>.cmd
                       └─ 内置脚本末尾：
                          if defined CustomHooks if exist "%CustomHooks%\%~nx0" call %CustomHooks%\%~nx0
```

**关键点：镜像内不存在 `winpeshl.ini`**（实测三个候选路径全部不存在）→ 原 P-B 方案（写入 winpeshl.ini）属"新建"而非"覆盖"，风险升高。**P-A 不需要碰二进制，因此直接采用 P-A。**

### 2.4 【结案】接口目录定位机制

`X:\Windows\hooks\common.cmd` 中的实现：

```bat
:initWinPEProfile
for /f "tokens=3*" %%P in ('REG QUERY "HKLM\SOFTWARE\FirPE" /v ProfilePath 2^>nul') do set "ProfileRoot=%%P"
if defined ProfileRoot if exist "%ProfileRoot%" goto :applyWinPEProfile
call :findWinPEProfile
...
:findWinPEProfile
for /f "usebackq delims=" %%P in (`FindWinPEProfilePath.exe FirPE`) do set "ProfileRoot=%%P"
...
:applyWinPEProfile
set "ConfigPath=%ProfileRoot%\config.ini"
set "CustomHooks=%ProfileRoot%\Hooks"
```

即：**`ProfileRoot` 由 `FindWinPEProfilePath.exe FirPE` 动态搜索得到**，并非硬编码为 U 盘。

### 2.5 决定性实验（`FindWinPEProfilePath.exe`）

| # | 场景 | 结果 |
|---|------|------|
| 1 | `C:\__firpe_probe__\FirPE`（**非**盘根） | 退出码 1，无输出 |
| 2 | `subst Y:` → `Y:\FirPE`（盘根） | 退出码 0，输出 **`Y:\FirPE`** |
| 3 | 挂载测试光盘（**CDFS**），根有 `FirPE` | 退出码 0，输出 **`E:\FirPE`** ✅ |
| 4 | 光盘 + `subst Z:` 同时有 `FirPE` | 输出 `E:\FirPE`（取字母序靠前者） |
| 5 | 只有 `Y:\sub\FirPE`（深层） | 退出码 1，无输出 → **不递归** |
| 6 | 再把 `FirPE` 提到 `Y:\FirPE` | 退出码 0，输出 `Y:\FirPE` |

**结论：能识别 CDFS 光盘根目录；只认盘根、不递归；多盘命中时按盘符字母序取首个。**

> 实验 3 的测试光盘是用 v1.0 的 `Iso9660Writer` 现场生成的（源码在 `ISO拆分工作区`，另含 `\FirPE\Hooks\afterDesktop.cmd`），
> 挂载为 CDFS 后由 `FindWinPEProfilePath.exe` 成功命中——这是对自研写入器的又一次正向验证。

### 2.6 接口目录实际结构（解包 `个性化目录接口.exe` 得到）

该 exe 是 **7z 自解压包**（偏移 233384，LZMA2），解包后：

```
FirPE\
├─ config.ini              个性化配置（[系统]/[自动重装系统]/[Zerotier] 等）
├─ EasyRC.ini              EasyRC 装机工具配置
├─ 目录说明.txt            官方使用说明（含 Hooks 用法）
├─ FirPE帮助文档.url
├─ Desktop\                桌面文件
├─ Drivers\                驱动（wim/7z/zip/rar/cab）
├─ HotPEModule\            HotPE 模块
├─ Resource\               Edgeless 插件
├─ Startup\                ★ 进桌面后自动运行的程序
└─ Tools\                  自定义工具（Tools.toml）
```

**注意：默认不含 `Hooks\`**，需用户自建。我们的 disc1 会写入 `Hooks\afterDesktop.cmd`。

`目录说明.txt` 原文明确：
- **「此目录仅在根目录下有效，请勿将此目录移动至其他目录内。」**（与实验 1/5 完全一致）
- Hooks 六阶段：`beforeBoot` / `afterBoot` / `beforeDesktop` / `afterDesktop` / `onBootFinished` / `beforeExit`
- 内置变量：`%USBDrive%`（`U盘:\FirPE`）、`%SystemRoot%`、`%ProgramFiles%`、`%ProgramFiles(x86)%`

---

## 3. 对 PDR 的影响

| 项 | 变化 |
|---|---|
| **R18** | ⛔ → ✅ **解除**，P-A 成立 |
| **R24** | 由"很可能"升级为**已实证**：无同名可见文件，必须原样提取 |
| **R26（新）** | `\FirPE\` 会被硬盘抢先命中（字母序、不优先光盘）→ 脚本须以 `%~d0` 自身盘为准 |
| **R27（新）** | PE 内无 `winpeshl.ini`，P-B 须新建且风险高 → 确定走 P-A |
| V10 | 可在真实光盘上验证（测试光盘 + `FindWinPEProfilePath` 已先行通过） |
| D11 | 两内核 El Torito 参数完全一致 → 资产可共用一套引导目录重建逻辑 |

---

## 4. 仍未验证（需真机/VM）

1. **真机/VM 从 disc1 启动进 FirPE 桌面**（本机 VMware 对 UEFI+IDE 光驱有限制，见 v1.0 R16）。
2. **`afterDesktop.cmd` 实际被执行**并拉起 `sources\setup.exe`（本报告只验证了"目录能被找到"这一环）。
3. **T-5 秒的菜单超时**：FirPE 的 GRUB 菜单 `timeout 15 / default 0`（默认项 = 启动 Win11PE），光盘启动时是否仍显示菜单、是否需 `default 0` 生效，需实测。
4. Secure Boot + CA2023 场景（R23）。

> 上述 2 的脚本已具备可写条件：`Hooks` 目录、GBK 编码、`start ""` 语法均已确认。见 `tools/New-DiscHook.ps1`（待建）。