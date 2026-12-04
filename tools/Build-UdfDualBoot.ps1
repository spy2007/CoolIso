# ISO Splitter - Windows 镜像分卷分盘工具
# Copyright (c) 2026 ISO Splitter contributors
# SPDX-License-Identifier: MIT
## 用 IMAPI2 生成 UDF 内容，再手动补写 El Torito 的 EFI 引导项
#
# 背景（本轮实测结论）：
#   官方 Windows ISO 的 ISO9660 主卷根目录是**空的**（112 字节，只有 . 和 ..），
#   所有文件都在 UDF 树里。BIOS 引导靠 El Torito 的 platform=0x00 项
#   （boot\etfsboot.com），UEFI 引导靠 platform=0xEF 项（512 字节的小映像，
#   固件据此定位 UDF 里的 \EFI\BOOT\BOOTX64.EFI）。
#
#   IMAPI2 的 BootOptions 只能设置**一个**引导映像，无法同时写 BIOS + EFI 两项。
#   实测 PlatformId 可设为 0xEF，但其生成的引导目录只有 1 条记录。
#
#   因此本脚本分两步：
#     1) IMAPI2 生成完整的 UDF 镜像（含 BIOS 引导项）
#     2) 后处理：解析引导目录，追加 EFI 段头 + EFI 引导条目，并重算校验和
#
# 用法：
#   .\Build-UdfDualBoot.ps1 -SourceDir <暂存目录> -OutputIso <输出ISO> `
#       -BiosBootImage <etfsboot.com> -EfiBootImage <efisys_noprompt.bin>

param(
    [Parameter(Mandatory = $true)][string]$SourceDir,
    [Parameter(Mandatory = $true)][string]$OutputIso,
    [Parameter(Mandatory = $true)][string]$BiosBootImage,
    [Parameter(Mandatory = $true)][string]$EfiBootImage,
    [string]$VolumeName = 'WIN_DISC',
    [int]$UdfRevision = 0x201
)

$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path

# ── 1) IMAPI2 生成基础 UDF 镜像（带 BIOS 引导项）──
$tmpIso = $OutputIso + '.tmp'
Remove-Item -LiteralPath $tmpIso -Force -ErrorAction SilentlyContinue

Write-Host "  步骤1: IMAPI2 生成 UDF 镜像（BIOS 引导）"
& powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $here 'New-UdfIso.ps1') `
    -SourceDir $SourceDir -OutputIso $tmpIso -BiosBootImage $BiosBootImage `
    -VolumeName $VolumeName -UdfRevision $UdfRevision 2>&1 |
    Where-Object { $_ -match '文件系统|镜像大小|已写入|ERROR|完成' } | ForEach-Object { "    $_" }

if (-not (Test-Path -LiteralPath $tmpIso)) { throw "IMAPI2 未生成镜像" }

# ── 2) 后处理：追加 EFI 引导项 ──
Write-Host "  步骤2: 追加 El Torito EFI 引导项"

# 2a. 读 EFI 引导映像
$efiBytes = [System.IO.File]::ReadAllBytes($EfiBootImage)
# El Torito 的 EFI 项通常只声明加载 1 个扇区（512B），但整份映像要连续放在盘上
$efiSectors = [int][Math]::Ceiling($efiBytes.Length / 512.0)

$fs = [System.IO.File]::Open($tmpIso, [System.IO.FileMode]::Open, [System.IO.FileAccess]::ReadWrite, [System.IO.FileShare]::None)
try {
    $totalSectors = [long]($fs.Length / 2048)

    # 2b. 找 Boot Record（type=0）拿引导目录 LBA
    $bootRecLba = -1
    $sector = New-Object byte[] 2048
    for ($lba = 16; $lba -lt 40; $lba++) {
        $fs.Seek($lba * 2048, 'Begin') | Out-Null
        $fs.Read($sector, 0, 2048) | Out-Null
        if ($sector[0] -eq 0 -and [System.Text.Encoding]::ASCII.GetString($sector, 1, 5) -eq 'CD001') {
            $bootRecLba = $lba; break
        }
        if ($sector[0] -eq 255) { break }
    }
    if ($bootRecLba -lt 0) { throw "未找到 El Torito Boot Record" }

    $catLba = [BitConverter]::ToUInt32($sector, 0x47)
    Write-Host ("    引导目录 LBA: {0}" -f $catLba)

    # 2c. 读引导目录
    $cat = New-Object byte[] 2048
    $fs.Seek($catLba * 2048, 'Begin') | Out-Null
    $fs.Read($cat, 0, 2048) | Out-Null

    # 2d. 统计现有条目，找追加位置
    $pos = 32          # 跳过 Validation Entry
    $count = 0
    while ($pos -lt 2048) {
        $allZero = $true
        for ($i = 0; $i -lt 32; $i++) { if ($cat[$pos + $i] -ne 0) { $allZero = $false; break } }
        if ($allZero) { break }
        if ($cat[$pos] -eq 0x90 -or $cat[$pos] -eq 0x91) { $pos += 32; continue }
        if ($cat[$pos] -eq 0x88 -or $cat[$pos] -eq 0x00) { $count++; $pos += 32; continue }
        break
    }
    Write-Host ("    现有条目数: {0}，追加位置: {1}" -f $count, $pos)

    if ($pos + 64 -gt 2048) { throw "引导目录空间不足，无法追加 EFI 项" }

    # 2e. EFI 映像写到盘尾（扇区对齐）
    $efiLba = $totalSectors
    $efiSectorsIso = [int][Math]::Ceiling($efiBytes.Length / 2048.0)
    $fs.Seek($efiLba * 2048, 'Begin') | Out-Null
    $fs.Write($efiBytes, 0, $efiBytes.Length)
    $pad = $efiSectorsIso * 2048 - $efiBytes.Length
    if ($pad -gt 0) { $fs.Write((New-Object byte[] $pad), 0, $pad) }
    Write-Host ("    EFI 映像写入 LBA {0}（{1} 字节，{2} 扇区）" -f $efiLba, $efiBytes.Length, $efiSectorsIso)

    # 2f. 追加 Section Header（0x91 = 最后一段，platform=0xEF）
    $cat[$pos + 0] = 0x91
    $cat[$pos + 1] = 0xEF
    [Array]::Copy([BitConverter]::GetBytes([uint16]1), 0, $cat, $pos + 2, 2)
    $pos += 32

    # 2g. 追加 EFI 引导条目
    $cat[$pos + 0] = 0x88        # bootable
    $cat[$pos + 1] = 0x00        # no emulation
    [Array]::Copy([BitConverter]::GetBytes([uint16]0), 0, $cat, $pos + 2, 2)
    $cat[$pos + 4] = 0x00
    $cat[$pos + 5] = 0x00
    [Array]::Copy([BitConverter]::GetBytes([uint16]1), 0, $cat, $pos + 6, 2)   # sectCount = 1
    [Array]::Copy([BitConverter]::GetBytes([uint32]$efiLba), 0, $cat, $pos + 8, 4)

    # 2h. 重算 Validation Entry 校验和（32 字节按 16 位小端字累加 ≡ 0x0000）
    $cat[28] = 0; $cat[29] = 0
    $sum = 0
    for ($i = 0; $i -lt 32; $i += 2) {
        $sum += [int]$cat[$i] + ([int]$cat[$i + 1] * 256)
    }
    $chk = (65536 - ($sum % 65536)) % 65536
    $cat[28] = [byte]($chk -band 0xFF)
    $cat[29] = [byte](($chk -shr 8) -band 0xFF)

    # 2i. 写回引导目录
    $fs.Seek($catLba * 2048, 'Begin') | Out-Null
    $fs.Write($cat, 0, 2048)

    # 2j. 若 ISO9660 PVD 记录的卷大小没覆盖到 EFI 映像，需要更新
    $pvdLba = 16
    $pvd = New-Object byte[] 2048
    $fs.Seek($pvdLba * 2048, 'Begin') | Out-Null
    $fs.Read($pvd, 0, 2048) | Out-Null
    $oldSectors = [BitConverter]::ToUInt32($pvd, 80)
    $newSectors = $totalSectors + $efiSectorsIso
    if ($newSectors -gt $oldSectors) {
        [Array]::Copy([BitConverter]::GetBytes([uint32]$newSectors), 0, $pvd, 80, 4)
        # 同时写大端副本（offset 84）
        $be = [BitConverter]::GetBytes([uint32]$newSectors)
        [Array]::Reverse($be)
        [Array]::Copy($be, 0, $pvd, 84, 4)
        $fs.Seek($pvdLba * 2048, 'Begin') | Out-Null
        $fs.Write($pvd, 0, 2048)
        Write-Host ("    更新卷大小: {0} -> {1} 扇区" -f $oldSectors, $newSectors)
    }

    $fs.Flush()
}
finally {
    $fs.Dispose()
}

# 目标已存在时必须先删，Move-Item -Force 在同卷覆盖时仍可能报"已存在"
if (Test-Path -LiteralPath $OutputIso) { Remove-Item -LiteralPath $OutputIso -Force }
Move-Item -LiteralPath $tmpIso -Destination $OutputIso
Write-Host ("    完成: {0:N1} MiB" -f ((Get-Item -LiteralPath $OutputIso).Length / 1MB))
