# 贡献指南

## 环境

- Windows 10 / 11 x64
- PowerShell 5.1（Windows 自带）
- 无需 .NET SDK（脚本运行时用 `Add-Type` 编译 C#）

## 本地验证

```powershell
# 1. 语法检查
Get-ChildItem tools -Filter *.ps1 | ForEach-Object {
    $err = $null
    [void][System.Management.Automation.Language.Parser]::ParseFile($_.FullName, [ref]$null, [ref]$err)
    if ($err.Count) { Write-Host "FAIL: $($_.Name) - $($err[0].Message)" }
    else { Write-Host "OK: $($_.Name)" }
}

# 2. C# 辅助类能否编译
Add-Type -Path tools/ComStreamHelper.cs

# 3. 构建便携版
.\build\Build-Portable.ps1 -Version dev

# 4. 端到端验证（需自备 Windows 官方 ISO，管理员权限）
.\tools\Build-SplitDiscs.ps1 -SourceIso <官方ISO> -OutputDir .\_test
```

## 代码约定

### PowerShell 脚本

- 文件必须 **UTF-8 带 BOM**，否则 PowerShell 5.1 会按 GBK 解析中文
- 开头带 SPDX 头：

```powershell
# ISO Splitter - Windows 镜像分卷分盘工具
# Copyright (c) 2026 ISO Splitter contributors
# SPDX-License-Identifier: MIT
#
```

### .cmd 脚本

- 必须 **GBK（代码页 936）** 编码，否则 `cmd.exe` 下中文乱码
- 仓库里 `收集分卷.cmd` 是 UTF-8 源，`收集分卷_GBK.cmd` 是转换后的发布用版本
- 修改 UTF-8 源后要同步重新生成 GBK 版

### C# 辅助类

`ComStreamHelper.cs` 由 PowerShell 的 `Add-Type` 在运行时编译，
因此**不能用新版 C# 语法**（不支持 `using var`、可空引用类型、`?.` 等）。
必须显式写 `using System;` 等完整命名空间导入。

## 修改 `收集分卷.cmd` 时注意

这个批处理踩过不少坑，改动前请先看 [docs/PDR.md](../docs/PDR.md) §7.2：

| 坑 | 说明 |
|---|---|
| `=` 是参数分隔符 | `/W=C:\dir` 会被拆成两个参数，要用 `/W:C:\dir` |
| 标签不能写在 `()` 块内 | 会报「此时不应有 )」 |
| `echo` 里的 `<-` | 会被当重定向符 |
| `[!]` 在延迟展开下 | `!` 被当变量，用 `[注意]` |
| `set /p` 在 stdin 关闭时 | 立即返回，造成死循环；用 `choice` |
| `pause` 无人值守时 | 永久阻塞；静默模式下要跳过 |

## 提交信息

用中文写清楚「改了什么、为什么」。涉及实测结论的，附上验证方式。

## 不要提交

- 任何 `.iso` / `.wim` / `.swm` 镜像文件
- `dist/`、`_build/`、`out-*/` 构建产物
- 个人素材目录

见 [.gitignore](../.gitignore)。

## 许可

提交的代码默认以 [MIT](../LICENSE) 授权。
