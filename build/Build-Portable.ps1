# 构建便携版发布包
#
# 产出：
#   dist/CoolIso/            GUI 版（CoolIso.exe + 自带运行时 + tools）
#   dist/CoolIso-<版本>.zip  压缩包
#   dist/CoolIso-Scripts/    脚本版（无 UI，纯 PowerShell，备用/调试）
#
# 两种分发形态共用同一套 tools/ 脚本：
#   GUI 版：CoolIso.exe 收集参数、显示进度，实际执行仍调用 tools\Build-SplitDiscs.ps1
#   脚本版：直接 powershell -File tools\Build-SplitDiscs.ps1
#
# GUI 版不要求目标机安装 .NET 或 Windows App SDK：
#   SelfContained + WindowsAppSDKSelfContained，运行时全部随包携带。
#
# 用法：
#   .\build\Build-Portable.ps1 [-Version 1.1.1] [-SkipGui]

param(
    [string]$Version = '1.1.1',
    [switch]$SkipGui
)

$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$distRoot = Join-Path $root 'dist'
$pkgName = 'CoolIso'
$pkgDir = Join-Path $distRoot $pkgName
$scriptDir = Join-Path $distRoot 'CoolIso-Scripts'

Write-Host "=== 构建便携版 $Version ==="
Write-Host "  源目录: $root"
Write-Host "  输出  : $pkgDir"

if (Test-Path $distRoot) { Remove-Item -Recurse -Force $distRoot }
New-Item -ItemType Directory -Force $pkgDir | Out-Null

# ── 1. GUI 版 ────────────────────────────────────────────────
if (-not $SkipGui) {
    Write-Host "`n--- 发布 GUI（自包含） ---"

    $proj = Join-Path $root 'src\CoolIso.App\CoolIso.App.csproj'
    if (-not (Test-Path $proj)) { throw "缺少 GUI 项目：$proj" }

    $publishDir = Join-Path $root 'src\CoolIso.App\bin\publish'
    if (Test-Path $publishDir) { Remove-Item -Recurse -Force $publishDir }

    & dotnet publish $proj -c Release -r win-x64 --self-contained true `
        -p:PublishDir="$publishDir\" -p:WindowsAppSDKSelfContained=true `
        -p:DebugType=None -p:DebugSymbols=false 2>&1 |
        Select-String -Pattern 'error|warning MSB|->|已成功' | ForEach-Object { "    $_" }

    $exe = Join-Path $publishDir 'CoolIso.exe'
    if (-not (Test-Path $exe)) { throw "发布失败，未生成 $exe" }

    Copy-Item -Path (Join-Path $publishDir '*') -Destination $pkgDir -Recurse -Force
    Write-Host ("  + CoolIso.exe 与运行时（{0:N1} MiB）" -f `
        ((Get-ChildItem $pkgDir -Recurse -File | Measure-Object Length -Sum).Sum / 1MB))
}

# ── 2. 运行时脚本 ────────────────────────────────────────────
# GUI 与脚本版都需要：exe 同级的 tools\ 目录
$toolsDir = Join-Path $pkgDir 'tools'
New-Item -ItemType Directory -Force $toolsDir | Out-Null

$gbk = [System.Text.Encoding]::GetEncoding(936)
$utf8 = New-Object System.Text.UTF8Encoding($true)

$scripts = @(
    'Build-SplitDiscs.ps1',
    'Build-UdfDualBoot.ps1',
    'New-UdfIso.ps1',
    'ComStreamHelper.cs',
    '收集分卷_GBK.cmd'
)
foreach ($s in $scripts) {
    $src = Join-Path $root "tools\$s"
    if (-not (Test-Path -LiteralPath $src)) { Write-Warning "跳过（缺失）: tools\$s"; continue }
    Copy-Item -LiteralPath $src -Destination (Join-Path $toolsDir $s) -Force
    Write-Host "  + tools\$s"
}

# 收集分卷.cmd：源 UTF-8 → 发布包 GBK
$helperSrc = Join-Path $root 'tools\收集分卷.cmd'
if (Test-Path -LiteralPath $helperSrc) {
    $txt = [System.IO.File]::ReadAllText($helperSrc, (New-Object System.Text.UTF8Encoding($false)))
    $txt = $txt -replace "`r`n", "`n" -replace "`n", "`r`n"
    [System.IO.File]::WriteAllText((Join-Path $toolsDir '收集分卷.cmd'), $txt, $gbk)
    Write-Host "  + tools\收集分卷.cmd (GBK)"
}

Copy-Item -LiteralPath (Join-Path $root 'LICENSE') -Destination (Join-Path $pkgDir 'LICENSE') -Force

# ── 3. 使用说明 ──────────────────────────────────────────────
$readme = @"
CoolIso 便携版 $Version
========================

把装不进单张 DVD 的 Windows 10 / 11 官方 ISO，拆成多张可启动光盘。

------------------------------------------------------------------------
快速开始
------------------------------------------------------------------------
双击 CoolIso.exe，然后：
  1. 「Windows 官方镜像」→ 浏览… 选择 .iso
  2. 「输出位置」→ 浏览… 选择输出目录
  3. 确认「单盘上限」（默认 4.38 GiB = 单层 DVD-R）
  4. 点「开始拆分」

首次运行会请求管理员权限：挂载镜像与调用 DISM 都需要。

------------------------------------------------------------------------
环境要求
------------------------------------------------------------------------
- Windows 10 / 11 x64
- 管理员权限（挂载 ISO、调用 DISM）
- 无需安装 .NET：运行时随包携带
- 无需安装 Windows App SDK：同样随包携带
- 无需第三方工具：只用 Windows 自带的 Dism.exe 与 IMAPI2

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
命令行 / 脚本用法
------------------------------------------------------------------------
不用界面也可以直接跑：

    powershell -ExecutionPolicy Bypass -File tools\Build-SplitDiscs.ps1 ^
        -SourceIso "D:\win10.iso" -OutputDir "D:\out"

------------------------------------------------------------------------
许可
------------------------------------------------------------------------
MIT License，见 LICENSE 文件。
"@
[System.IO.File]::WriteAllText((Join-Path $pkgDir '使用说明.txt'), $readme, $utf8)
Write-Host "  + 使用说明.txt"

# ── 4. 脚本版（备用） ────────────────────────────────────────
Write-Host "`n--- 脚本版 ---"
New-Item -ItemType Directory -Force $scriptDir | Out-Null
foreach ($s in $scripts) {
    $src = Join-Path $root "tools\$s"
    if (Test-Path -LiteralPath $src) { Copy-Item -LiteralPath $src -Destination (Join-Path $scriptDir $s) -Force }
}
if (Test-Path -LiteralPath $helperSrc) {
    $txt = [System.IO.File]::ReadAllText($helperSrc, (New-Object System.Text.UTF8Encoding($false)))
    $txt = $txt -replace "`r`n", "`n" -replace "`n", "`r`n"
    [System.IO.File]::WriteAllText((Join-Path $scriptDir '收集分卷.cmd'), $txt, $gbk)
}

$launcher = @'
@echo off
rem CoolIso 脚本版启动器（无 GUI）
setlocal enabledelayedexpansion
chcp 936 >nul 2>&1
cd /d "%~dp0"

echo ============================================================
echo   CoolIso - Windows 镜像分卷分盘工具（脚本版）
echo ============================================================
echo.

set "SOURCE="
set /p "SOURCE=请输入 Windows 官方 ISO 的完整路径（可直接把文件拖进本窗口）: "
if not defined SOURCE goto :end

set "SOURCE=%SOURCE:"=%"
for /f "tokens=* delims= " %%a in ("%SOURCE%") do set "SOURCE=%%a"

if not exist "%SOURCE%" (
  echo.
  echo [错误] 文件不存在: %SOURCE%
  goto :end
)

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
[System.IO.File]::WriteAllText((Join-Path $scriptDir '开始.cmd'), $launcherNorm, $gbk)
Copy-Item -LiteralPath (Join-Path $root 'LICENSE') -Destination (Join-Path $scriptDir 'LICENSE') -Force
Write-Host "  + CoolIso-Scripts（脚本版）"

# ── 5. 打包 ─────────────────────────────────────────────────
$zipPath = Join-Path $distRoot ("CoolIso-{0}.zip" -f $Version)
Write-Host "`n=== 打包 ==="
Compress-Archive -Path (Join-Path $pkgDir '*') -DestinationPath $zipPath -Force
Write-Host ("  {0}  ({1:N2} MiB)" -f (Split-Path $zipPath -Leaf), ((Get-Item $zipPath).Length / 1MB))

# ── 6. 校验 ─────────────────────────────────────────────────
Write-Host "`n=== 校验 ==="
$bad = 0

foreach ($ps1 in @('Build-SplitDiscs.ps1', 'Build-UdfDualBoot.ps1', 'New-UdfIso.ps1')) {
    $fp = Join-Path $toolsDir $ps1
    $err = $null
    [void][System.Management.Automation.Language.Parser]::ParseFile($fp, [ref]$null, [ref]$err)
    if ($err.Count -eq 0) { Write-Host "  tools\$ps1 : 语法 OK" }
    else { Write-Host "  tools\$ps1 : 错误 $($err.Count)" -ForegroundColor Red; $bad++ }
}

$cmdFile = Join-Path $toolsDir '收集分卷.cmd'
if (Test-Path $cmdFile) {
    $cmdTxt = [System.IO.File]::ReadAllText($cmdFile, $gbk)
    if ($cmdTxt -match 'SPDX-License-Identifier: MIT' -and $cmdTxt -match 'set "TOTAL=SCAN"') {
        Write-Host "  tools\收集分卷.cmd : GBK 编码 + 占位符 OK"
    } else {
        Write-Host "  tools\收集分卷.cmd : 编码或内容异常" -ForegroundColor Red; $bad++
    }
}

if (-not $SkipGui) {
    $exe = Join-Path $pkgDir 'CoolIso.exe'
    if (Test-Path $exe) {
        Write-Host ("  CoolIso.exe : 存在（{0:N0} KB）" -f ((Get-Item $exe).Length / 1KB))
        # 自包含校验：必须能找到运行时
        $coreclr = Join-Path $pkgDir 'coreclr.dll'
        $winui = Join-Path $pkgDir 'Microsoft.ui.xaml.dll'
        if (Test-Path $coreclr) { Write-Host "  .NET 运行时 : 随包携带 OK" }
        else { Write-Host "  .NET 运行时 : 缺失" -ForegroundColor Red; $bad++ }
        if (Test-Path $winui) { Write-Host "  WinAppSDK  : 随包携带 OK" }
        else { Write-Host "  WinAppSDK  : 缺失" -ForegroundColor Red; $bad++ }
    } else {
        Write-Host "  CoolIso.exe : 缺失" -ForegroundColor Red; $bad++
    }
}

$totalSize = (Get-ChildItem $pkgDir -Recurse -File | Measure-Object Length -Sum).Sum
Write-Host ("`n便携版总大小: {0:N1} MiB" -f ($totalSize / 1MB))
Write-Host "便携版目录: $pkgDir"
Write-Host "脚本版目录: $scriptDir"
Write-Host "压缩包    : $zipPath"
if ($bad -gt 0) { Write-Host "`n[失败] $bad 项校验未通过" -ForegroundColor Red; exit 1 }
Write-Host "`n[完成] 全部校验通过" -ForegroundColor Green
