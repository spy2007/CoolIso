# 第三方组件与许可声明

本项目（ISO Splitter）自身代码以 **MPL-2.0** 发布，见 [LICENSE](LICENSE)。
本文件汇总随附/依赖的第三方组件及其许可，供分发与合规核对。

> **本项目为免费、非商业的开源项目。** 内置 PE 的授权限定为非盈利非商业用途，两者一致。

---

## 1. 内置组件（随发行版分发）

### 1.1 FirPE（Windows 预安装环境）

| 项目 | 内容 |
|------|------|
| 名称 | FirPE 维护系统 |
| 唯一官网 | <https://firpe.cn> ⚠️ 官方警示存在**假冒站点投放病毒**，请只认此站 |
| 使用部分 | Win11PE 引导内核（`boot.wim`）、引导链、最小个性化接口目录 `\FirPE\` |
| 版本 | 双内核：**V1.9.x（Win11 23H2，兼容）** / **V2.1.x（Win11 25H2，新硬件）** |
| 具体版本与校验 | 见 [`third_party/FirPE/SOURCE.md`](third_party/FirPE/SOURCE.md) |
| 许可 | **MPL-2.0**（源码）**＋「所有非盈利非商业用途」** |
| 授权来源 | <https://wiki.edgeless.top/v2/cooperation/FirPE.html> |
| 许可全文 | [`third_party/FirPE/LICENSE`](third_party/FirPE/LICENSE) |
| 履约说明 | [`third_party/FirPE/AUTHORIZATION.md`](third_party/FirPE/AUTHORIZATION.md) |

**我们必须履行的义务：**

1. 在发布/宣传页面**显著标注「此作品修改自 FirPE」**并附官网超链接
   （不得故意缩小、加删除线，或仅放在二级页面）→ 已在 [README](README.md) 顶部与软件「关于」页履行。
2. 保留 MPL-2.0 许可文本 → 见 `third_party/FirPE/LICENSE`。
3. **不得用于商业用途**。
4. 依 MPL-2.0 §3.2，分发可执行形式时须告知获取源码的途径 → 源码即 FirPE 官方发布渠道，见 SOURCE.md。

**未使用**：FirPE 的 Win03PE（32 位，不能安装 Win10/11）、其全套插件/在线组件（按 PDR D18 不内置）。

### 1.2 未随包分发的可选外部工具

以下工具**不进入发行包**，仅在用户自行安装、且需要兜底处理时被调用（PDR R22）：

| 工具 | 用途 | 许可（需自行核对） |
|------|------|--------------------|
| `oscdimg` | ISO 写入兜底（需 Windows ADK） | 微软 EULA |
| `xorriso` | 在原 ISO 上追加文件（引导链兜底） | GPL-3.0 |
| `wimlib-imagex` | 加密 ESD 解密导出兜底 | GPL-3.0 / LGPL |

> 若将来改为随包分发，**必须**在此登记并复核再分发条款。

## 2. 系统组件（不随包分发）

| 组件 | 用途 | 说明 |
|------|------|------|
| `DISM.exe` | WIM 导出、分卷拆分 | Windows 自带 |
| `Mount-DiskImage` / 卷挂载 | 读写源 ISO | Windows 自带 |
| .NET 8 运行时 | 运行环境 | MIT（微软发布） |

## 3. 不使用/不分发的内容

- **Windows 镜像本体**：用户自备，本项目不分发，授权归微软所有。
- Windows ADK / WinPE 附加组件：不需要安装。

---

## 4. 合规检查清单（发布前逐项确认）

- [ ] README 顶部含「此作品修改自 FirPE」+ `https://firpe.cn` 链接，且未被弱化
- [ ] `third_party/FirPE/LICENSE` 存在且为 MPL-2.0 全文
- [ ] `third_party/FirPE/SOURCE.md` 已填写**真实版本号、下载 URL、SHA-256**
- [ ] 软件「关于」页含第三方组件清单与许可入口（PDR FR11）
- [ ] README 明示「免费、非商业」
- [ ] 发行包内未混入 Win03PE、未混入未登记的外部工具
- [ ] 若改动了 FirPE 的源码文件（正常只改脚本，不改源码）→ 已公开修改后源码