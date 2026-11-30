<#
.SYNOPSIS
    创建用于验证 disc1 的 Hyper-V 虚拟机（Gen2 = 纯 UEFI）。

.DESCRIPTION
    Hyper-V 的 Gen2 虚拟机是**纯 UEFI 固件**，没有 Legacy BIOS，
    正好用来验证 PDR v3.0 V3 要求里的 UEFI 启动路径
    （VMware Workstation 的 UEFI 读不到 IDE 光驱，见 v1.0 R16）。

    关键点：
      1. Gen2 只能 UEFI 启动 → 必须 GPT + ESP 分区，MBR 方案起不来。
      2. **Secure Boot 默认开启**，而 FirPE 的 bootmgr 未由微软 UEFI CA 签名，
         开启会被拒绝启动（症状：直接跳回固件界面/0x1A 安全违规）。
         因此默认关闭 Secure Boot（对应 PDR R23）。
      3. Gen2 下 IDE 控制器只能挂 DVD，硬盘必须走 SCSI；
         Win10 内置 storvsc 驱动，正常可启动。

.PARAMETER IsoPath
    要挂载的 disc1 ISO。

.PARAMETER VmName
    虚拟机名称（默认 disc1-uefi）。

.PARAMETER VmDir
    VM 存放根目录（默认 C:\hvtest）。

.PARAMETER MemoryGB
    启动内存 GB（默认 4，PE 要把分卷收到 W: 需要足够内存做缓存）。

.PARAMETER DiskGB
    虚拟硬盘容量 GB（默认 40）。

.PARAMETER SecureBoot
    是否开启 Secure Boot（默认关闭 —— FirPE 引导器未签名）。

.PARAMETER NoStart
    只创建不启动。

.EXAMPLE
    .\New-HyperVVm.ps1 -IsoPath C:\vmiso\disc1-uefi.iso

.NOTES
    需要 Hyper-V 已启用且已重启（vmms 服务运行中）。
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$IsoPath,
    [string]$VmName = 'disc1-uefi',
    [string]$VmDir = 'C:\hvtest',
    [int]$MemoryGB = 4,
    [int]$DiskGB = 40,
    [switch]$SecureBoot,
    [switch]$NoStart
)

$ErrorActionPreference = 'Stop'

# ---------- 前置检查 ----------
Import-Module Hyper-V -ErrorAction Stop

if (-not (Test-Path $IsoPath)) { throw "ISO 不存在: $IsoPath" }
$IsoPath = (Resolve-Path $IsoPath).Path

$svc = Get-Service vmms -ErrorAction SilentlyContinue
if (-not $svc -or $svc.Status -ne 'Running') {
    throw "vmms 服务未运行。Hyper-V 刚启用的话需要先重启计算机。"
}

# 已存在的同名 VM：先删除（本次是验证用的一次性 VM）
$existing = Get-VM -Name $VmName -ErrorAction SilentlyContinue
if ($existing) {
    Write-Host "发现同名 VM，正在删除: $VmName"
    if ($existing.State -ne 'Off') { Stop-VM -Name $VmName -TurnOff -Force -ErrorAction SilentlyContinue }
    Remove-VM -Name $VmName -Force
}

$vmPath = Join-Path $VmDir $VmName
New-Item -ItemType Directory -Force -Path $vmPath | Out-Null

# ---------- 创建 Gen2 VM ----------
Write-Host "创建 Gen2(UEFI) VM: $VmName"
$vm = New-VM -Name $VmName `
             -Generation 2 `
             -MemoryStartupBytes ($MemoryGB * 1GB) `
             -Path $vmPath `
             -NewVHDPath (Join-Path $vmPath 'disk.vhdx') `
             -NewVHDSizeBytes ($DiskGB * 1GB) `
             -SwitchName $null -ErrorAction SilentlyContinue

# 上一步若因无交换机失败，重试不指定交换机
if (-not $vm) {
    $vm = New-VM -Name $VmName -Generation 2 `
                 -MemoryStartupBytes ($MemoryGB * 1GB) -Path $vmPath
    New-VHD -Path (Join-Path $vmPath 'disk.vhdx') -SizeBytes ($DiskGB * 1GB) -Dynamic | Out-Null
    Add-VMHardDiskDrive -VMName $VmName -Path (Join-Path $vmPath 'disk.vhdx')
}

Set-VMProcessor -VMName $VmName -Count 2

# ---------- 关闭 Secure Boot ----------
if ($SecureBoot) {
    Set-VMFirmware -VMName $VmName -EnableSecureBoot On
    Write-Host "Secure Boot: On（注意：FirPE 引导器未签名，可能被拒绝启动）"
} else {
    Set-VMFirmware -VMName $VmName -EnableSecureBoot Off
    Write-Host "Secure Boot: Off（FirPE 引导器未由微软 UEFI CA 签名）"
}

# ---------- 挂 DVD ----------
$dvd = Add-VMDvdDrive -VMName $VmName -Path $IsoPath -Passthru
Write-Host "DVD: $IsoPath"

# 第一启动设备 = DVD
Set-VMFirmware -VMName $VmName -FirstBootDevice $dvd

# 关闭自动检查点，避免验证过程产生大量差分盘
Set-VM -Name $VmName -AutomaticCheckpointsEnabled $false -CheckpointType Disabled

# ---------- 汇总 ----------
Write-Host ""
Write-Host "=== 虚拟机配置 ==="
$f = Get-VMFirmware -VMName $VmName
$d = Get-VMHardDiskDrive -VMName $VmName
Write-Host ("  名称        : {0}" -f $VmName)
Write-Host ("  代次        : {0} (Gen2 = UEFI)" -f (Get-VM -Name $VmName).Generation)
Write-Host ("  内存        : {0} GB (启动 {1} GB / 动态 {2})" -f $MemoryGB, (Get-VMMemory -VMName $VmName).Startup, (Get-VMMemory -VMName $VmName).DynamicMemoryEnabled)
Write-Host ("  Secure Boot : {0}" -f $f.SecureBoot)
Write-Host ("  第一启动    : {0}" -f ($f.BootOrder[0].ToString()))
Write-Host ("  硬盘        : {0} ({1:N1} GB)" -f $d.Path, ((Get-VHD $d.Path).Size / 1GB))
Write-Host ("  DVD         : {0}" -f (Get-VMDvdDrive -VMName $VmName).Path)
Write-Host ("  配置文件    : {0}" -f (Get-VM -Name $VmName).Path)

if (-not $NoStart) {
    Write-Host ""
    Write-Host "启动虚拟机..."
    Start-VM -Name $VmName
    Start-Sleep -Seconds 3
    Write-Host ("  状态: {0}" -f (Get-VM -Name $VmName).State)
}
