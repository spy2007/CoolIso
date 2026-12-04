# 构建便携版发布包
#
# 产出：
#   dist/CoolIso/            可直接运行的目录（便携版）
#   dist/CoolIso-<版本>.zip  压缩包
#
# 便携版不含任何需要安装的运行库：
#   - 全部逻辑由 PowerShell 脚本实现，用 Windows 自带的 PowerShell 5.1 执行
#   - ISO 生成走 Windows 内置的 IMAPI2（COM 组件），无需第三方工具
#   - 分卷拆分调用 Windows 自带的 Dism.exe
#   - ComStreamHelper.cs 由脚本运行时用 Add-Type 编译，不预先生成 DLL
#
# 用法：
#   .\build\Build-Portable.ps1 [-Version 1.0.0]

param(
    [string]$Version = '1.0.0'
)

$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$distRoot = Join-Path $root 'dist'
$pkgName = 'CoolIso'
$pkgDir = Join-Path $distRoot $pkgName

Write-Host "=== 构建便携版 $Version ==="
Write-Host "  源目录: $root"
Write-Host "  输出  : $pkgDir"

if (Test-Path $distRoot) { Remove-Item -Recurse -Force $distRoot }
New-Item -ItemType Directory -Force $pkgDir | Out-Null

# ── 复制运行时文件 ──
# 注意：.cmd 必须用 GBK(936) 编码，否则 cmd.exe 下中文乱码。
$gbk = [System.Text.Encoding]::GetEncoding(936)
$utf8 = New-Object System.Text.UTF8Encoding($true)

$copies = @(
    @{ src = 'tools\Build-SplitDiscs.ps1';  dst = 'Build-SplitDiscs.ps1';  enc = $utf8 },
    @{ src = 'tools\Build-UdfDualBoot.ps1'; dst = 'Build-UdfDualBoot.ps1'; enc = $utf8 },
    @{ src = 'tools\New-UdfIso.ps1';        dst = 'New-UdfIso.ps1';        enc = $utf8 },
    @{ src = 'tools\ComStreamHelper.cs';    dst = 'ComStreamHelper.cs';    enc = $null },
    @{ src = 'LICENSE';                     dst = 'LICENSE';               enc = $null },
    @{ src = 'docs\PDR.md';                 dst = 'docs\PDR.md';           enc = $null }
)

foreach ($c in $copies) {
    $s = Join-Path $root $c.src
    $d = Join-Path $pkgDir $c.dst
    if (-not (Test-Path -LiteralPath $s)) { Write-Warning "跳过（缺失）: $($c.src)"; continue }
    $dd = Split-Path -Parent $d
    if (-not (Test-Path -LiteralPath $dd)) { New-Item -ItemType Directory -Force -Path $dd | Out-Null }
    Copy-Item -LiteralPath $s -Destination $d -Force
    Write-Host "  + $($c.dst)"
}

# 收集脚本：源是 UTF-8，发布包要 GBK
$helperSrc = Join-Path $root 'tools\收集分卷.cmd'
if (Test-Path -LiteralPath $helperSrc) {
    $txt = [System.IO.File]::ReadAllText($helperSrc, (New-Object System.Text.UTF8Encoding($false)))
    $txt = $txt -replace "`r`n", "`n" -replace "`n", "`r`n"
    [System.IO.File]::WriteAllText((Join-Path $pkgDir '收集分卷.cmd'), $txt, $gbk)
    Write-Host "  + 收集分卷.cmd (GBK)"
}

# ── 使用说明 ──
$readme = @"
CoolIso 便携版 $Version
========================

把装不进单张 DVD 的 Windows 10 / 11 官方 ISO，拆成多张可启动光盘。

------------------------------------------------------------------------
快速开始
------------------------------------------------------------------------
1. 双击「开始.cmd」
2. 按提示把 Windows 官方 ISO 拖进窗口（或输入完整路径）
3. 确认输出目录
4. 等待完成

也可以直接用 PowerShell：
    .\Build-SplitDiscs.ps1 -SourceIso "D:\win10.iso" -OutputDir "D:\out"

------------------------------------------------------------------------
环境要求
------------------------------------------------------------------------
- Windows 10 / 11 x64
- 管理员权限（需要挂载 ISO、调用 DISM）
- 无需安装 .NET、无需第三方工具
- 需要 PowerShell 5.1（Windows 自带）

------------------------------------------------------------------------
产出
------------------------------------------------------------------------
输出目录里会得到 disc1.iso / disc2.iso / ...

每张盘都带有完整引导环境，且都小于 4.38 GiB（DVD-R 可用容量）。
BIOS 与 UEFI 双固件均可引导。

------------------------------------------------------------------------
安装流程
------------------------------------------------------------------------
1. 用 disc1 启动，进入 Windows 安装程序的语言选择页
2. 按 Shift+F10 打开命令行
3. 运行光盘根目录的「收集分卷.cmd」
4. 按提示逐张换盘，每张盘按 R 继续扫描
5. 收齐后脚本自动执行 setup /InstallFrom 开始安装

若 X: 内存盘空间不足，可先退出，用下列方式指定硬盘目录：
    收集分卷.cmd /W:D:\_swm

------------------------------------------------------------------------
为什么需要手动收集分卷
------------------------------------------------------------------------
微软官方文档明确说明，Win10/11 的安装程序不会像 Win7 那样提示
「插入下一张盘」——所有 .swm 必须在同一目录。因此必须先把各盘分卷
复制到硬盘，再用 setup /InstallFrom 指定。

参考：https://learn.microsoft.com/windows-hardware/manufacture/desktop/split-a-windows-image--wim--file-to-span-across-multiple-dvds

------------------------------------------------------------------------
体积约束
------------------------------------------------------------------------
- 单文件硬上限 4.00 GiB：ISO9660 的 extent 长度是 32 位
- 单盘上限 4.38 GiB：DVD-R 实际可用容量
默认按 4.38 GiB 规划。

------------------------------------------------------------------------
许可
------------------------------------------------------------------------
MIT License，见 LICENSE 文件。
"@
[System.IO.File]::WriteAllText((Join-Path $pkgDir '使用说明.txt'), $readme, $utf8)
Write-Host "  + 使用说明.txt"

# ── 启动器（GBK，因为 cmd 需要） ──
$launcher = @'
@echo off
rem CoolIso 便携版启动器
setlocal enabledelayedexpansion
chcp 936 >nul 2>&1
cd /d "%~dp0"

echo ============================================================
echo   CoolIso - Windows 镜像分卷分盘工具
echo ============================================================
echo.

set "SOURCE="
set /p "SOURCE=请输入 Windows 官方 ISO 的完整路径（可直接把文件拖进本窗口）: "
if not defined SOURCE goto :end

rem 去掉拖放带来的引号和首尾空格
set "SOURCE=%SOURCE:"=%"
for /f "tokens=* delims= " %%a in ("%SOURCE%") do set "SOURCE=%%a"

if not exist "%SOURCE%" (
  echo.
  echo [错误] 文件不存在: %SOURCE%
  goto :end
)

rem 默认输出目录 = ISO 所在目录下的 CoolIso-输出
for %%f in ("%SOURCE%") do set "DEFOUT=%%~dpfCoolIso-输出"
set "OUTDIR="
set /p "OUTDIR=请输入输出目录（直接回车用 %DEFOUT%）: "
if not defined OUTDIR set "OUTDIR=%DEFOUT%"

echo.
echo   源镜像 : %SOURCE%
echo   输出   : %OUTDIR%
echo.
echo 将以管理员权限启动（需要挂载镜像并调用 DISM）。
echo.

powershell -NoProfile -ExecutionPolicy Bypass -Command "Start-Process powershell -Verb RunAs -ArgumentList @('-NoProfile','-ExecutionPolicy','Bypass','-NoExit','-File','%~dp0Build-SplitDiscs.ps1','-SourceIso','%SOURCE%','-OutputDir','%OUTDIR%')"

:end
echo.
pause
'@
$launcherNorm = ($launcher -replace "`r`n", "`n") -replace "`n", "`r`n"
[System.IO.File]::WriteAllText((Join-Path $pkgDir '开始.cmd'), $launcherNorm, $gbk)
Write-Host "  + 开始.cmd (GBK)"

# ── 打包 zip ──
$zipPath = Join-Path $distRoot ("CoolIso-{0}.zip" -f $Version)
Write-Host "`n=== 打包 ==="
Compress-Archive -Path (Join-Path $pkgDir '*') -DestinationPath $zipPath -Force
Write-Host ("  {0}  ({1:N2} MiB)" -f (Split-Path $zipPath -Leaf), ((Get-Item $zipPath).Length / 1MB))

# ── 校验 ──
Write-Host "`n=== 校验 ==="
$bad = 0
foreach ($ps1 in @('Build-SplitDiscs.ps1', 'Build-UdfDualBoot.ps1', 'New-UdfIso.ps1')) {
    $fp = Join-Path $pkgDir $ps1
    $err = $null
    [void][System.Management.Automation.Language.Parser]::ParseFile($fp, [ref]$null, [ref]$err)
    if ($err.Count -eq 0) { Write-Host "  $ps1 : 语法 OK" }
    else { Write-Host "  $ps1 : 错误 $($err.Count)" -ForegroundColor Red; $bad++ }
}

# cmd 文件必须是 GBK 且能被 cmd 解析
$cmdFile = Join-Path $pkgDir '收集分卷.cmd'
$cmdTxt = [System.IO.File]::ReadAllText($cmdFile, $gbk)
if ($cmdTxt -match 'SPDX-License-Identifier: MIT' -and $cmdTxt -match 'set "TOTAL=SCAN"') {
    Write-Host "  收集分卷.cmd : GBK 编码 + 占位符 OK"
} else {
    Write-Host "  收集分卷.cmd : 编码或内容异常" -ForegroundColor Red; $bad++
}

Write-Host "`n=== 便携版内容 ==="
Get-ChildItem $pkgDir -Recurse -File | ForEach-Object {
    Write-Host ("  {0,-28} {1,8:N1} KB" -f $_.FullName.Replace("$pkgDir\", ''), ($_.Length / 1KB))
}
Write-Host "`n便携版目录: $pkgDir"
Write-Host "压缩包    : $zipPath"
if ($bad -gt 0) { exit 1 }
