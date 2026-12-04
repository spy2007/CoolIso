# 技术路线变更（v4.0）：放弃 FirPE 注入，改用「官方引导环境 + 分卷分盘」

日期：2026-12-04
状态：**用户指定新路线，实施中。**

---

## 1. 变更原因

前几轮采用「内置 FirPE + Hooks 脚本自动装机」路线，虽然 BIOS 下验证成功，但：

1. **UEFI 无法验证成功**：FirPE 的 EFI 引导链在 OVMF/VMware UEFI 下均报
   `failed to load ... Not Found`，而官方 ISO 在同样环境下正常。
2. **注入机制复杂且脆弱**：需处理隐藏窗口、延迟展开、盘符遍历、
   PE 无 C: 盘、内存盘容量等大量环境细节，每个都是坑。
3. **偏离官方结构**：官方安装介质本身就是「引导环境 + sources\install.wim」，
   照它做天然兼容。

## 2. 新路线（用户指定的 6 步）

```
1. 解压官方 ISO 到临时文件夹 A
2. DISM /Split-Image 把 A\sources\install.wim 拆成 install.swm, install2.swm, ...
3. 新建 N 个可引导 ISO，每个都用**源镜像的 BIF 引导文件**作为引导记录
4. 把 A 内除 sources\install.wim 外的所有文件，复制进**每一个**新 ISO
5. install.swm → disc1\sources\，install2.swm → disc2\sources\，依此类推
6. 全部 ISO 输出到用户指定目录
```

### 与旧路线的关键差异

| 项 | 旧（FirPE + Hooks） | 新（官方引导 + 分卷分盘） |
|---|---|---|
| 引导环境 | 内置 FirPE，需注入 Hooks | **完全复用源 ISO 的引导记录** |
| 自动装机 | 脚本自动分区 + DISM + 写引导 | **走微软原生 setup.exe 换盘提示** |
| UEFI 兼容 | ❌ 未通过 | **应与官方 ISO 同构，天然兼容** |
| 技术风险 | 高（PE 环境细节多） | **低**（几乎不引入新逻辑） |
| FirPE 依赖 | 强绑定 | **完全不需要** |

> 这意味着 PDR v3.0 的 D7（内置 FirPE）**被推翻**：
> 不再需要第三方 PE，也不再需要 MPL-2.0 的 FirPE 许可合规工作。

## 3. 技术要点

### 3.1 BIF 引导文件

源 ISO 的 El Torito 引导目录里有两条记录（实测 Win10 22H2）：

| 项 | Platform | 映像 LBA | 扇区数 | 字节 | SHA-256（前16） |
|---|---|---|---|---|---|
| BIOS | `0x00` | 516 | 8 | 4,096 | `F425E135AAC26B55` |
| EFI | `0xEF` | 518 | 1 | 512 | `4D75936DE2B19DF4` |

**重要实测结论**：BIOS 引导映像与源 ISO 卷内可见文件 `boot\etfsboot.com`
**逐字节相同**（哈希一致），所以可直接引用可见文件。

EFI 项虽然只声明 512 字节，但实际启动靠的是 ISO9660 里的
`\EFI\BOOT\BOOTX64.EFI`（1.47 MB）——固件通过文件系统找它，
不依赖 El Torito 的 EFI 记录去"加载整个映像"。

**新路线做法**：直接**原样复制源 ISO 的 El Torito 引导目录 + 两个引导映像**，
不做任何重建。这与官方 ISO 完全一致，杜绝固件兼容问题。

### 3.2 分卷命名

`DISM /Split-Image` 产出：
- 第 1 卷：`install.swm`（**注意不是 install1.swm**）
- 第 2 卷起：`install2.swm`、`install3.swm`……

每张盘放入的卷：
- disc1 → `sources\install.swm`
- disc2 → `sources\install2.swm`
- discN → `sources\installN.swm`

### 3.3 体积约束

- **单文件 4.00 GiB**（ISO9660 extent 32 位）：每个 swm 不得超过
- **单盘 4.38 GiB**（DVD-R 实际容量）：每张 ISO 总大小不得超过

分卷大小需满足：`swm ≤ min(4GiB, x − 引导环境体积 − 开销)`

Win10 22H2 引导环境（除 install.wim 外）实测约 900 MiB，
故 x=4.38 GiB 时单卷上限约 3.3 GiB。

## 4. 待验证

- [ ] 第 1 张盘 UEFI 能否引导（OVMF）
- [ ] 第 1 张盘 BIOS 能否引导（VMware）
- [ ] 经典 setup 是否按提示换盘完成安装（这决定 D2 是否成立）
- [ ] 若 D2 不成立，回退到「逐盘读分卷到硬盘同目录 → setup /installfrom」

## 5. 对既有工作的影响

| 保留 | 废弃 |
|---|---|
| `Iso9660Writer`（自研写入器，已验证） | FirPE 注入相关（`HookGen`、`\FirPE\` 接口目录） |
| `ElToritoExtractor`（原样提取） | FirPE 双内核选型（D11） |
| `DiscLayoutPlanner`（体积规划） | MPL-2.0 / FirPE 许可合规（`NOTICE`、`AUTHORIZATION.md`） |
| `DiscProbe`（构建与验证工具） | |
