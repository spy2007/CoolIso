<#
.SYNOPSIS
    Hyper-V 上的 disc1 UEFI 端到端验证（一键执行）。

.DESCRIPTION
    在启用 Hyper-V 并**重启**之后运行本脚本，完成：
      1. 检查 Hyper-V 就绪（vmms 服务、模块）
      2. 构建支持 UEFI 的 disc1（GPT + ESP 分支）
      3. 创建 Gen2 纯 UEFI 虚拟机（关闭 Secure Boot，FirPE 引导器未签名）
      4. 启动并轮询客户机画面，用 OCR 判断进度
      5. 从硬盘重启，确认进入 Windows OOBE

    为什么必须 Hyper-V：
      VMware Workstation 的 UEFI 固件读不到 IDE 光驱（v1.0 R16），
      而 Hyper-V Gen2 是纯 UEFI 且光驱走 SCSI，正好能验证 UEFI 路径。

    与 BIOS 路径的差异（脚本已自动处理）：
      BIOS → MBR + 活动主分区 + bcdboot /f BIOS + bootsect /mbr
      UEFI → GPT + ESP(FAT32)  + bcdboot /f UEFI（无 bootsect/active）

.PARAMETER IsoPath
    已有的 disc1 ISO；不传则自动构建。

.PARAMETER SwmDir
    分卷目录（默认 _build\e2e2\swm，4 个卷共 5600 MiB）。

.PARAMETER SkipBuild
    跳过构建，直接用 -IsoPath。

.PARAMETER PollMinutes
    轮询客户机画面的最长时间（默认 25 分钟）。

.EXAMPLE
    .\hv-verify.ps1
    .\hv-verify.ps1 -SkipBuild -IsoPath C:\vmiso\disc1-uefi.iso
#>
[CmdletBinding()]
param(
    [string]$IsoPath,
    [string]$SwmDir,
    [switch]$SkipBuild,
    [int]$PollMinutes = 25,
    [string]$VmName = 'disc1-uefi',
    [string]$VmRoot = 'C:\hvtest'
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot

function Say($msg, $color = 'Gray') { Write-Host $msg -ForegroundColor $color }
function Step($n, $msg) { Write-Host ""; Write-Host "=== [$n] $msg ===" -ForegroundColor Cyan }

# ───────────────────────── 1. 就绪检查 ─────────────────────────
Step 1 "检查 Hyper-V 就绪状态"

try { Import-Module Hyper-V -ErrorAction Stop }
catch { Write-Error "Hyper-V 模块不可用，请确认已启用并重启：$($_.Exception.Message)"; exit 1 }

$svc = Get-Service vmms -ErrorAction SilentlyContinue
if (-not $svc) { Write-Error "vmms 服务不存在 —— Hyper-V 尚未生效，需要重启计算机。"; exit 1 }
if ($svc.Status -ne 'Running') {
    Say "vmms 未运行，尝试启动..." 'Yellow'
    Start-Service vmms -ErrorAction SilentlyContinue
    Start-Sleep -Seconds 3
    $svc.Refresh()
}
Say ("  vmms: {0}" -f $svc.Status) $(if ($svc.Status -eq 'Running') { 'Green' } else { 'Red' })
if ($svc.Status -ne 'Running') { Write-Error "vmms 无法启动，请检查事件日志。"; exit 1 }

$hv = Get-WindowsOptionalFeature -Online -FeatureName Microsoft-Hyper-V-All -ErrorAction SilentlyContinue
Say ("  Microsoft-Hyper-V-All: {0}" -f $hv.State)

# ───────────────────────── 2. 构建 disc1 ─────────────────────────
if (-not $SwmDir) { $SwmDir = Join-Path $repo '_build\e2e2\swm' }

if (-not $SkipBuild) {
    Step 2 "构建 UEFI 版 disc1"

    $peIso = Join-Path $repo '素材库\FirPE-V1.9.3.iso'
    if (-not (Test-Path $peIso)) { Write-Error "找不到 PE 源盘：$peIso"; exit 1 }
    if (-not (Test-Path $SwmDir)) { Write-Error "找不到分卷目录：$SwmDir"; exit 1 }

    # 钩子：单盘模式（分卷全在同一张盘）
    $hookGen = Join-Path $repo 'tools\HookGen\bin\Release\net8.0\HookGen.exe'
    if (-not (Test-Path $hookGen)) {
        Say "  HookGen 未编译，正在构建..." 'Yellow'
        & 'C:\Program Files\dotnet\dotnet.exe' build (Join-Path $repo 'tools\HookGen\HookGen.csproj') -c Release --nologo -v q | Out-Null
    }
    $iface = Join-Path $repo '_build\iface-uefi'
    Remove-Item -Recurse -Force $iface -ErrorAction SilentlyContinue
    & $hookGen $iface --index 1 --single | ForEach-Object { Say "  $_" }

    # 组装（挂载必须由本进程完成，子进程挂载会被沙箱阻断）
    $probe = Join-Path $repo 'tools\DiscProbe\bin\Release\net8.0\DiscProbe.exe'
    Say "  挂载 PE 源盘..."
    Dismount-DiskImage -ImagePath $peIso -ErrorAction SilentlyContinue
    $m = Mount-DiskImage -ImagePath $peIso -PassThru
    Start-Sleep -Seconds 2
    $dl = ($m | Get-Volume).DriveLetter
    try {
        $outDir = Join-Path $repo '_build\hv'
        Remove-Item -Recurse -Force $outDir -ErrorAction SilentlyContinue
        Say ("  挂载为 {0}:，开始组装..." -f $dl)
        & $probe build $peIso $outDir --mount $dl --swm-dir $SwmDir --name disc1-uefi.iso `
                --iface (Join-Path $iface 'FirPE') --no-joliet --no-udf |
            Select-String -Pattern '加入|install|完成|保真|PASS' | ForEach-Object { Say "  $($_.Line)" }
        $IsoPath = Join-Path $outDir 'disc1-uefi.iso'
    }
    finally {
        Dismount-DiskImage -ImagePath $peIso -ErrorAction SilentlyContinue
    }
}

if (-not $IsoPath -or -not (Test-Path $IsoPath)) { Write-Error "ISO 不存在：$IsoPath"; exit 1 }
$IsoPath = (Resolve-Path $IsoPath).Path
Say ("  ISO: {0} ({1:N0} MiB)" -f $IsoPath, ((Get-Item $IsoPath).Length / 1MB))

# ───────────────────────── 3. 创建 Gen2 VM ─────────────────────────
Step 3 "创建 Gen2 (纯 UEFI) 虚拟机"

$old = Get-VM -Name $VmName -ErrorAction SilentlyContinue
if ($old) {
    Say "  删除同名 VM..." 'Yellow'
    if ($old.State -ne 'Off') { Stop-VM -Name $VmName -TurnOff -Force -ErrorAction SilentlyContinue }
    Remove-VM -Name $VmName -Force
}

$vmDir = Join-Path $VmRoot $VmName
Remove-Item -Recurse -Force $vmDir -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force $vmDir | Out-Null

$vhd = Join-Path $vmDir 'disk.vhdx'
New-VHD -Path $vhd -SizeBytes 40GB -Dynamic | Out-Null
Say "  虚拟磁盘: $vhd"

New-VM -Name $VmName -Generation 2 -MemoryStartupBytes 4GB -Path $vmDir -VHDPath $vhd | Out-Null
Set-VMProcessor -VMName $VmName -Count 2
Set-VMMemory -VMName $VmName -DynamicMemoryEnabled $false

# Secure Boot 必须关闭：FirPE 的 bootmgr 未由微软 UEFI CA 签名
Set-VMFirmware -VMName $VmName -EnableSecureBoot Off
$dvd = Add-VMDvdDrive -VMName $VmName -Path $IsoPath -Passthru
Set-VMFirmware -VMName $VmName -FirstBootDevice $dvd
Set-VM -Name $VmName -AutomaticCheckpointsEnabled $false

$fw = Get-VMFirmware -VMName $VmName
Say ("  Gen: {0}   SecureBoot: {1}   第一启动: {2}" -f `
     (Get-VM $VmName).Generation, $fw.SecureBoot, $fw.BootOrder[0].ToString())

# ───────────────────────── 4. 启动并轮询 ─────────────────────────
Step 4 "启动 VM 并轮询安装进度"

Start-VM -Name $VmName
Say "  已启动，开始轮询..."

$shotDir = Join-Path $repo '_build\hvshots'
New-Item -ItemType Directory -Force $shotDir | Out-Null
$deadline = (Get-Date).AddMinutes($PollMinutes)
$lastText = ''
$done = $false
$n = 0

while ((Get-Date) -lt $deadline) {
    Start-Sleep -Seconds 20
    $n++
    $png = Join-Path $shotDir ("shot-{0:D3}.png" -f $n)

    try {
        # 用 Hyper-V 的 WMI 截图（不需要客户机登录）
        $vmObj = Get-WmiObject -Namespace root\virtualization\v2 -Class Msvm_ComputerSystem -Filter "ElementName='$VmName'" -ErrorAction Stop
        $vsms = Get-WmiObject -Namespace root\virtualization\v2 -Class Msvm_VirtualSystemManagementService -ErrorAction Stop
        $settingData = Get-WmiObject -Namespace root\virtualization\v2 -Class Msvm_VirtualSystemSettingData -Filter "ElementName='$VmName'" -ErrorAction Stop
        $video = Get-WmiObject -Namespace root\virtualization\v2 -Class Msvm_VideoHead -ErrorAction Stop |
                 Where-Object { $_.__PATH -like "*$($settingData.InstanceID)*" }
        if ($video) {
            $w = $video.CurrentHorizontalResolution
            $h = $video.CurrentVerticalResolution
            $res = $vsms.GetVirtualSystemThumbnailImage($settingData, $w, $h)
            if ($res.ReturnValue -eq 0) {
                $img = $res.ImageData
                [System.IO.File]::WriteAllBytes($png, $img)
            }
        }
    } catch { }

    if (-not (Test-Path $png)) { continue }

    $ocrScript = Join-Path $PSScriptRoot 'ocr.ps1'
    $text = ''
    if (Test-Path $ocrScript) {
        try { $text = (& powershell.exe -NoProfile -ExecutionPolicy Bypass -File $ocrScript -ImagePath $png 2>&1 | Out-String) } catch { }
    }

    if ($text -and $text -ne $lastText) {
        $lastText = $text
        $flat = ($text -replace '\s+', ' ')
        Say ("  [{0}] {1}" -f (Get-Date -Format 'HH:mm:ss'), $flat.Substring(0, [Math]::Min(160, $flat.Length)))
    }

    if ($text -match '让我们先从区域设置开始|Let.s start with region|选择语言|Windows 安装程序|安装完成') {
        $done = $true
        Say "  检测到关键界面，停止轮询" 'Green'
        break
    }
    if ((Get-VM $VmName).State -eq 'Off') { Say "  VM 已关机" 'Yellow'; break }
}

Say ("  轮询结束（{0} 次截图），状态: {1}" -f $n, (Get-VM $VmName).State) $(if ($done) { 'Green' } else { 'Yellow' })
Say "  截图目录: $shotDir"

# ───────────────────────── 5. 从硬盘启动 ─────────────────────────
if ($done) {
    Step 5 "从硬盘重启，验证 Windows 引导"
    $cur = Get-VMDvdDrive -VMName $VmName
    Set-VMDvdDrive -VMName $VmName -Path $null
    $hdd = Get-VMHardDiskDrive -VMName $VmName
    Set-VMFirmware -VMName $VmName -FirstBootDevice $hdd
    Say "  已卸载光盘，改为硬盘优先"

    if ((Get-VM $VmName).State -ne 'Off') { Stop-VM -Name $VmName -TurnOff -Force }
    Start-Sleep -Seconds 3
    Start-VM -Name $VmName
    Say "  已重启，等待 3 分钟后截图..."
    Start-Sleep -Seconds 180

    $png = Join-Path $shotDir 'after-reboot.png'
    try {
        $settingData = Get-WmiObject -Namespace root\virtualization\v2 -Class Msvm_VirtualSystemSettingData -Filter "ElementName='$VmName'" -ErrorAction Stop
        $vsms = Get-WmiObject -Namespace root\virtualization\v2 -Class Msvm_VirtualSystemManagementService -ErrorAction Stop
        $video = Get-WmiObject -Namespace root\virtualization\v2 -Class Msvm_VideoHead -ErrorAction Stop |
                 Where-Object { $_.__PATH -like "*$($settingData.InstanceID)*" }
        if ($video) {
            $res = $vsms.GetVirtualSystemThumbnailImage($settingData, $video.CurrentHorizontalResolution, $video.CurrentVerticalResolution)
            if ($res.ReturnValue -eq 0) { [System.IO.File]::WriteAllBytes($png, $res.ImageData) }
        }
    } catch { }

    if (Test-Path $png) {
        & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'ocr.ps1') -ImagePath $png
    }
}

Step 6 "完成"
Say "  VM 名称 : $VmName"
Say "  截图    : $shotDir"
Say "  如需清理: Remove-VM -Name $VmName -Force; Remove-Item -Recurse -Force '$vmDir'"
