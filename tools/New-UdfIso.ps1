# ISO Splitter - Windows 镜像分卷分盘工具
# Copyright (c) 2026 ISO Splitter contributors
# SPDX-License-Identifier: MIT
## 用 Windows 内置 IMAPI2 生成 UDF 可引导 ISO（UEFI 必需）
#
# 为什么必须 UDF：
#   官方 Windows ISO 是 ISO9660 + UDF 双文件系统。实测其 ISO9660 主卷里
#   **没有 EFI 目录**（EFI 只存在于 UDF 树），而 UEFI 固件（OVMF / VMware EFI /
#   Hyper-V Gen2）优先从 UDF 读 \EFI\BOOT\BOOTX64.EFI。
#   若产物只有 ISO9660，固件报 "failed to load ... Not Found"，无法 UEFI 引导。
#
# 已踩的坑：
#   1) .NET 8 的 Activator.CreateInstance 创建 IMAPI2FS 抛 C0AAB138
#      → 用 PowerShell 的 New-Object -ComObject 可以成功
#   2) PowerShell 对 ImageStream 调 .Read() 报"不存在该方法"
#      → ImageStream 是纯 vtable 的 IStream，不走 IDispatch
#   3) PowerShell 也无法直接强转 ComTypes.IStream
#      → 用 tools\ComStreamHelper.cs 经 QueryInterface 读取（本脚本自动加载）

param(
    [Parameter(Mandatory = $true)][string]$SourceDir,
    [Parameter(Mandatory = $true)][string]$OutputIso,
    [Parameter(Mandatory = $true)][string]$BiosBootImage,
    [int]$UdfRevision = 0x201,
    [string]$VolumeName = 'WIN_DISC',
    [switch]$Iso9660PlusUdf
)

$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path

# 加载 IStream 读取辅助类
$helperCs = Join-Path $here 'ComStreamHelper.cs'
if (-not ('ComStreamHelper' -as [type])) {
    if (-not (Test-Path -LiteralPath $helperCs)) { throw "缺少 $helperCs" }
    Add-Type -Path $helperCs
}

Write-Host "=== IMAPI2 生成 UDF 可引导 ISO ==="
Write-Host "  源目录 : $SourceDir"
Write-Host "  输出   : $OutputIso"
Write-Host "  BIOS   : $BiosBootImage"
Write-Host ("  UDF    : 0x{0:X}" -f $UdfRevision)

if (-not (Test-Path -LiteralPath $SourceDir)) { throw "源目录不存在: $SourceDir" }
if (-not (Test-Path -LiteralPath $BiosBootImage)) { throw "BIOS 引导映像不存在: $BiosBootImage" }

$fsi = $null; $bootOpts = $null; $biosStream = $null; $result = $null

try {
    $fsi = New-Object -ComObject IMAPI2FS.MsftFileSystemImage

    # FileSystemsToCreate: 1=ISO9660, 2=Joliet, 4=UDF
    if ($Iso9660PlusUdf) { $fsi.FileSystemsToCreate = 5 } else { $fsi.FileSystemsToCreate = 4 }
    $fsi.UdfRevision = $UdfRevision
    $fsi.VolumeName = $VolumeName
    # IMAPI2 默认把整盘容量限制在约 2 GiB，装不下 install.swm。
    # 0 = 不限制（按实际内容大小生成）。
    $fsi.FreeMediaBlocks = 0
    Write-Host ("  文件系统 : {0}" -f $fsi.FileSystemsToCreate)

    $fsi.Root.AddTree($SourceDir, $false)
    Write-Host "  目录树已加入"

    $bootOpts = New-Object -ComObject IMAPI2FS.BootOptions
    $biosStream = New-Object -ComObject ADODB.Stream
    $biosStream.Type = 1
    $biosStream.Open()
    $biosStream.LoadFromFile($BiosBootImage)
    $bootOpts.AssignBootImage($biosStream)
    $fsi.BootImageOptions = $bootOpts
    Write-Host "  引导映像已设置"

    Write-Host "  生成镜像中（大镜像需数分钟）..."
    $result = $fsi.CreateResultImage()
    $blocks = [int]$result.TotalBlocks
    Write-Host ("  镜像大小: {0:N1} MiB ({1} 块)" -f ($blocks * 2048 / 1MB), $blocks)

    $progress = [Action[long]] {
        param($written)
        Write-Host ("    ... {0:N1} MiB" -f ($written / 1MB))
    }
    $n = [ComStreamHelper]::SaveToFile($result.ImageStream, $OutputIso, $progress)
    Write-Host ("  已写入: {0:N0} 字节" -f $n)
}
finally {
    foreach ($o in @($biosStream, $bootOpts, $result, $fsi)) {
        if ($null -ne $o) { try { [void][System.Runtime.InteropServices.Marshal]::ReleaseComObject($o) } catch { } }
    }
    [GC]::Collect(); [GC]::WaitForPendingFinalizers()
}