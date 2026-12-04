<#
.SYNOPSIS
    解析 ISO 的 El Torito 引导目录，导出引导映像的 LBA / 扇区数 / SHA-256。

.DESCRIPTION
    背景（PDR v3.0 §7.4 / R24）：
      v1.0 曾证明"官方 Windows ISO 的隐藏引导映像与卷内 boot\etfsboot.com、efisys_noprompt.bin
      逐字节相同"，据此得出的结论是"直接引用可见文件即可，无需提取隐藏区"。
      但 FirPE 使用 GRUB4 引导链，其 El Torito 引导映像**未必存在对应的可见文件**。
      若沿用旧结论，会产出**静默不可引导**的 ISO（症状：固件完全不读盘）。

    因此 disc1 组装必须走"解析引导目录 → 按 LBA 原样复制 → 逐字段重建"的路线。
    本脚本负责第一步：把原 PE ISO 的引导参数如实读出来，供写入器重建与回归断言。

    解析链路：ISO9660 PVD(LBA16) → Boot Record(type=0,"EL TORITO SPECIFICATION")
              → 引导目录指针(offset 0x47) → 引导目录(Validation/Initial/Section)。

.PARAMETER IsoPath
    PE 源 ISO 路径。

.PARAMETER Markdown
    以 Markdown 表格输出，可直接粘贴进 third_party/FirPE/SOURCE.md §2.3。

.PARAMETER Extract
    把每个引导映像按 LBA 原样导出到 -OutDir（用于逐字节比对与哈希留档）。

.PARAMETER OutDir
    -Extract 的输出目录，默认在 ISO 同级的 <ISO名>.eltorito\。

.EXAMPLE
    .\tools\Read-IsoElTorito.ps1 -IsoPath .\assets\FirPE-V1.9.3.iso

.EXAMPLE
    .\tools\Read-IsoElTorito.ps1 -IsoPath .\assets\FirPE-V1.9.3.iso -Markdown -Extract

.NOTES
    依赖 PowerShell 5.1+ 内置 .NET 功能，无需第三方库。
    校验要点：Validation Entry 的 16 位小端字累加必须 ≡ 0x0000（PDR R15 教训）。
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true, Position = 0)]
    [string]$IsoPath,

    [switch]$Markdown,

    [switch]$Extract,

    [string]$OutDir
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$SECTOR = 2048          # ISO9660 逻辑扇区
$VBOOT_SECTOR = 512     # El Torito 虚拟扇区

# ---------------- 基础读取助手 ----------------
# 注意：PowerShell 中对 [byte] 做 -shl 会截断回 byte（例如 0xAA -shl 8 得 0），
# 必须先把每个字节转成 [int] 才能正确拼出 16/32 位值。这个坑正是 PDR R15 的同类错误，务必保留 int 强转。
function Read-LeUInt16([byte[]]$Buf, [int]$Off) {
    return ([int]$Buf[$Off]) + ([int]$Buf[$Off + 1] * 256)
}
function Read-LeUInt32([byte[]]$Buf, [int]$Off) {
    return ([long]$Buf[$Off]) +
           ([long]$Buf[$Off + 1] * 256) +
           ([long]$Buf[$Off + 2] * 65536) +
           ([long]$Buf[$Off + 3] * 16777216)
}

function Read-Sector([System.IO.FileStream]$Fs, [long]$Lba, [int]$Count = 1) {
    $buf = New-Object byte[] ($SECTOR * $Count)
    $pos = $Lba * $SECTOR
    if ($pos + $buf.Length -gt $Fs.Length) {
        throw "读取越界：LBA $Lba（偏移 $pos）超出文件长度 $($Fs.Length)"
    }
    $Fs.Seek($pos, [System.IO.SeekOrigin]::Begin) | Out-Null
    $read = 0
    while ($read -lt $buf.Length) {
        $n = $Fs.Read($buf, $read, $buf.Length - $read)
        if ($n -le 0) { throw "文件读取提前结束（LBA $Lba）" }
        $read += $n
    }
    return $buf
}

function Get-Sha256OfRange([System.IO.FileStream]$Fs, [long]$Lba, [int]$ByteCount) {
    $pos = $Lba * $SECTOR
    $Fs.Seek($pos, [System.IO.SeekOrigin]::Begin) | Out-Null
    $buf = New-Object byte[] $ByteCount
    $read = 0
    while ($read -lt $buf.Length) {
        $n = $Fs.Read($buf, $read, $buf.Length - $read)
        if ($n -le 0) { break }
        $read += $n
    }
    if ($read -ne $ByteCount) {
        $buf = $buf[0..([Math]::Max(0, $read - 1))]
    }
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try {
        return ([System.BitConverter]::ToString($sha.ComputeHash($buf)) -replace '-', '')
    }
    finally { $sha.Dispose() }
}

function Get-Ascii([byte[]]$Buf, [int]$Off, [int]$Len) {
    $s = [System.Text.Encoding]::ASCII.GetString($Buf, $Off, $Len)
    return $s.TrimEnd([char]0, [char]0x20)
}

# ---------------- 打开 ISO ----------------
$IsoPath = (Resolve-Path -LiteralPath $IsoPath).Path
$fileInfo = Get-Item -LiteralPath $IsoPath
Write-Host ''
Write-Host '=== El Torito 引导目录解析 ===' -ForegroundColor Cyan
Write-Host "ISO：$IsoPath"
Write-Host ('大小：{0:N0} 字节（{1:N1} MiB）' -f $fileInfo.Length, ($fileInfo.Length / 1MB))

$fs = [System.IO.File]::Open($IsoPath, [System.IO.FileMode]::Open,
        [System.IO.FileAccess]::Read, [System.IO.FileShare]::Read)

try {
    # ---------- 1) 定位 Volume Descriptor Set，找 Boot Record ----------
    $bootRecord = $null
    for ($lba = 16; $lba -lt 16 + 32; $lba++) {
        $sec = Read-Sector $fs $lba
        $type = $sec[0]
        $id = Get-Ascii $sec 1 5
        if ($id -ne 'CD001') { throw "LBA $lba 不是有效的卷描述符（标识为 '$id'）——这可能不是 ISO9660 镜像" }
        if ($type -eq 255) { break }                       # 终止符
        if ($type -eq 0) { $bootRecord = @{ Lba = $lba; Sector = $sec }; break }
    }

    if ($null -eq $bootRecord) {
        throw '未找到 El Torito Boot Record（type=0）——该 ISO 可能不可引导，或使用非 El Torito 引导方式'
    }

    $br = $bootRecord.Sector
    $brId = Get-Ascii $br 7 23
    Write-Host ""
    Write-Host '--- Boot Record ---'
    Write-Host ("位置        : LBA {0}" -f $bootRecord.Lba)
    Write-Host ("引导系统标识: '{0}'" -f $brId)

    if ($brId -notmatch 'EL TORITO') {
        Write-Warning "Boot Record 标识不是 'EL TORITO SPECIFICATION'（实际 '$brId'）——后续解析可能不适用"
    }

    $catalogLba = Read-LeUInt32 $br 0x47
    Write-Host ("引导目录 LBA: {0}" -f $catalogLba)

    # ---------- 2) 读引导目录 ----------
    $catSectors = 1
    $cat = Read-Sector $fs $catalogLba $catSectors

    $entries = New-Object System.Collections.Generic.List[object]

    # --- Validation Entry（前 32 字节）---
    $platformNames = @{ 0x00 = 'x86 (BIOS)'; 0xEF = 'EFI (UEFI)'; 0x01 = 'PowerPC'; 0x02 = 'Mac' }
    $valPlatformId = $cat[1]
    $valPlatform = if ($platformNames.ContainsKey([int]$valPlatformId)) { $platformNames[[int]$valPlatformId] } else { ('未知 0x{0:X2}' -f $valPlatformId) }
    $valChecksum = Read-LeUInt16 $cat 28
    $valKey = '{0:X2}{1:X2}' -f $cat[30], $cat[31]

    # 小端字累加（规范做法）：32 字节全部相加后取低 16 位，必须为 0x0000
    $sum = 0
    for ($i = 0; $i -lt 32; $i += 2) { $sum += (Read-LeUInt16 $cat $i) }
    $sumLow = $sum % 65536

    Write-Host ''
    Write-Host '--- Validation Entry ---'
    Write-Host ("Platform ID : 0x{0:X2} ({1})" -f $valPlatformId, $valPlatform)
    Write-Host ("校验和字段  : 0x{0:X4}" -f $valChecksum)
    Write-Host ("Key 字节    : {0} (应为 55AA)" -f $valKey)
    Write-Host ("小端字累加  : 0x{0:X4} (必须为 0x0000)" -f $sumLow)

    if ($sumLow -ne 0) {
        Write-Warning '校验和校验失败！按 PDR R15，这会导致部分固件完全不读盘（症状：Operating System not found）'
    }
    if ($valKey -ne '55AA') {
        Write-Warning "Key 字节异常（$valKey），有效引导目录应以 55 AA 结束"
    }

    # --- 遍历 Initial/Default Entry 与 Section ---
    function Parse-BootEntry([byte[]]$Buf, [int]$Off, [string]$Kind, [int]$PlatformId) {
        $indicator = $Buf[$Off]
        $mediaType = $Buf[$Off + 1]
        $loadSeg = Read-LeUInt16 $Buf ($Off + 2)
        $sysType = $Buf[$Off + 4]
        $sectorCount = Read-LeUInt16 $Buf ($Off + 6)
        $loadRba = Read-LeUInt32 $Buf ($Off + 8)

        $mediaNames = @{
            0 = 'no emulation'; 1 = '1.2MB 软盘仿真'; 2 = '1.44MB 软盘仿真'
            3 = '2.88MB 软盘仿真'; 4 = '硬盘仿真'
        }
        $mediaName = if ($mediaNames.ContainsKey([int]$mediaType)) { $mediaNames[[int]$mediaType] } else { ('0x{0:X2}' -f $mediaType) }
        $pName = if ($platformNames.ContainsKey($PlatformId)) { $platformNames[$PlatformId] } else { ('0x{0:X2}' -f $PlatformId) }

        [pscustomobject]@{
            Kind          = $Kind
            PlatformId    = $PlatformId
            Platform      = $pName
            Bootable      = ($indicator -eq 0x88)
            Indicator     = ('0x{0:X2}' -f $indicator)
            MediaType     = $mediaName
            MediaTypeId   = $mediaType
            LoadSegment   = ('0x{0:X4}' -f $loadSeg)
            SystemType    = ('0x{0:X2}' -f $sysType)
            SectorCount   = $sectorCount
            Bytes         = ($sectorCount * $VBOOT_SECTOR)
            LoadRba       = $loadRba
        }
    }

    $defaultPlatformId = [int]$cat[1]
    $entries.Add((Parse-BootEntry $cat 32 'Initial/Default' $defaultPlatformId))

    # 之后的 32 字节块：0x90/0x91 = Section Header，其余为非零有效项 = Section Entry
    $off = 64
    $maxOff = $cat.Length - 32
    $currentSectionPlatform = $defaultPlatformId
    $sectionRemaining = 0

    while ($off -le $maxOff) {
        $b0 = $cat[$off]
        if ($b0 -eq 0 -and $cat[$off + 1] -eq 0 -and $cat[$off + 2] -eq 0 -and $cat[$off + 3] -eq 0) {
            break   # 空白填充，目录结束
        }

        if ($b0 -eq 0x90 -or $b0 -eq 0x91) {
            $secPlatformId = [int]$cat[$off + 1]
            $secCount = Read-LeUInt16 $cat ($off + 2)
            $secId = Get-Ascii $cat ($off + 4) 28
            $tag = if ($b0 -eq 0x91) { '（末尾节）' } else { '' }
            Write-Host ("  节头 @0x{0:X3}：Platform=0x{1:X2} 条目数={2} ID='{3}' {4}" -f $off, $secPlatformId, $secCount, $secId, $tag) -ForegroundColor DarkGray
            $currentSectionPlatform = $secPlatformId
            $sectionRemaining = $secCount
            $off += 32
            continue
        }

        $kind = if ($sectionRemaining -gt 0) { 'Section Entry' } else { "未知(0x{0:X2})" -f $b0 }
        $entries.Add((Parse-BootEntry $cat $off $kind $currentSectionPlatform))
        if ($sectionRemaining -gt 0) { $sectionRemaining-- }
        $off += 32
    }

    # ---------- 3) 计算每个引导映像的哈希 ----------
    Write-Host ''
    Write-Host '--- 引导条目 ---'
    $idx = 0
    foreach ($e in $entries) {
        $idx++
        $e | Add-Member -NotePropertyName Hash -NotePropertyValue '' -Force
        if ($e.LoadRba -gt 0 -and $e.Bytes -gt 0) {
            try {
                $e.Hash = Get-Sha256OfRange $fs $e.LoadRba $e.Bytes
            }
            catch {
                $e.Hash = "(读取失败: $($_.Exception.Message))"
            }
        }
        Write-Host ("[{0}] {1}  Platform={2}  Media={3}  LBA={4}  {5} 扇区({6} B)" -f `
            $idx, $e.Kind, $e.Platform, $e.MediaType, $e.LoadRba, $e.SectorCount, $e.Bytes)
        Write-Host ("     SHA-256({0} B) = {1}" -f $e.Bytes, $e.Hash)
    }

    # ---------- 4) 可选导出 ----------
    if ($Extract) {
        if (-not $OutDir) {
            $OutDir = Join-Path (Split-Path -Parent $IsoPath) `
                ((Split-Path -Leaf $IsoPath) + '.eltorito')
        }
        New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
        Write-Host ''
        Write-Host "--- 导出到 $OutDir ---"

        $i = 0
        foreach ($e in $entries) {
            $i++
            if ($e.LoadRba -le 0 -or $e.Bytes -le 0) { continue }
            $name = 'bootimg{0}-{1}-lba{2}.bin' -f $i, ($e.Platform -replace '[^\w]', ''), $e.LoadRba
            $dest = Join-Path $OutDir $name
            $buf = New-Object byte[] $e.Bytes
            $fs.Seek(($e.LoadRba * $SECTOR), [System.IO.SeekOrigin]::Begin) | Out-Null
            $read = 0
            while ($read -lt $buf.Length) {
                $n = $fs.Read($buf, $read, $buf.Length - $read)
                if ($n -le 0) { break }
                $read += $n
            }
            [System.IO.File]::WriteAllBytes($dest, $buf)
            Write-Host ("  已导出 {0}  ({1:N0} 字节)" -f $name, $buf.Length)
        }
    }

    # ---------- 5) Markdown 输出 ----------
    if ($Markdown) {
        Write-Host ''
        Write-Host '--- Markdown（可粘贴进 SOURCE.md §2.3）---'
        Write-Host ''
        Write-Host '| 引导条目 | Platform | 映像 LBA | 扇区数 | 映像 SHA-256 |'
        Write-Host '|----------|----------|----------|--------|--------------|'
        foreach ($e in $entries) {
            Write-Host ('| {0} | `0x{1:X2}` {2} | {3} | {4} | `{5}` |' -f `
                $e.Kind, $e.PlatformId, $e.Platform, $e.LoadRba, $e.SectorCount, $e.Hash)
        }
        Write-Host ''
    }
}
finally {
    $fs.Dispose()
}

Write-Host ''
Write-Host '完成。' -ForegroundColor Green