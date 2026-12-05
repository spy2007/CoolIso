param([Parameter(Mandatory)][string]$Iso)

$fs = [System.IO.File]::Open($Iso, 'Open', 'Read', 'ReadWrite')
$SS = 2048

function ReadSector([long]$lba, [int]$count = 1) {
  $buf = New-Object byte[] ($SS * $count)
  $fs.Seek($lba * $SS, 'Begin') | Out-Null
  $read = 0
  while ($read -lt $buf.Length) {
    $n = $fs.Read($buf, $read, $buf.Length - $read)
    if ($n -le 0) { break }
    $read += $n
  }
  return ,$buf
}

Write-Output "=== $([System.IO.Path]::GetFileName($Iso))"

# ── ISO9660 主卷 ──
$pvd = ReadSector 16
$label = [System.Text.Encoding]::ASCII.GetString($pvd, 40, 32).TrimEnd(' ', [char]0)
$volSectors = [BitConverter]::ToUInt32($pvd, 80)
Write-Output ("  ISO9660 卷标: '{0}'  扇区数: {1}  ({2:N1} MiB)" -f $label, $volSectors, ($volSectors * $SS / 1MB))

# ── UDF 识别序列 ──
# 扫描 VRS：ISO9660 之后是 "BEA01" "NSR02"/"NSR03" "TEA01"
$vrsFound = $false
for ($lba = 16; $lba -lt 40; $lba++) {
  $s = ReadSector $lba
  $id = [System.Text.Encoding]::ASCII.GetString($s, 1, 5)
  if ($id -eq 'BEA01' -or $id -eq 'NSR02' -or $id -eq 'NSR03' -or $id -eq 'TEA01') {
    $seq = $s[0]
    Write-Output ("  VRS @ sector {0}: type={1} id='{2}'" -f $lba, $seq, $id)
    if ($id -eq 'NSR02') { $script:udfRev = '1.02 (NSR02)' }
    if ($id -eq 'NSR03') { $script:udfRev = '2.01 (NSR03)' }
    $vrsFound = $true
  }
  if ($vrsFound -and $id -eq 'TEA01') { break }
}
if (-not $script:udfRev) { Write-Output '  !! 未找到 UDF 识别序列' }
else { Write-Output ("  UDF 修订: {0}" -f $script:udfRev) }

# ── El Torito 引导记录（在 sector 17） ──
$brvd = ReadSector 17
$bootId = [System.Text.Encoding]::ASCII.GetString($brvd, 7, 23).TrimEnd([char]0)
Write-Output ("  Boot Record: type={0} id='{1}'" -f $brvd[0], $bootId)

if ($bootId -eq 'EL TORITO SPECIFICATION') {
  $catLba = [BitConverter]::ToUInt32($brvd, 71)
  Write-Output ("    引导目录 LBA: {0}" -f $catLba)

  $cat = ReadSector $catLba 2

  # Validation Entry：32 字节，0x01 开头，0x55 0xAA 结尾，
  # 校验和是 offset 28 的 16 位字；对 0..31 全部按 16 位求和应为 0
  $hdrId = $cat[0]
  $platform = switch ($cat[1]) { 0x00 { 'x86' } 0x01 { 'PowerPC' } 0x02 { 'Mac' } 0xEF { 'UEFI' } default { "0x{0:X2}" -f $cat[1] } }
  $storedSum = [BitConverter]::ToUInt16($cat, 28)
  $key1 = $cat[30]; $key2 = $cat[31]

  $sum = 0
  for ($i = 0; $i -lt 32; $i += 2) {
    $sum = ($sum + [BitConverter]::ToUInt16($cat, $i)) -band 0xFFFF
  }

  Write-Output ("    Validation Entry: id=0x{0:X2} platform={1} key=0x{2:X2}{3:X2}" -f $hdrId, $platform, $key1, $key2)
  Write-Output ("    校验和: 存储=0x{0:X4} 实测总和=0x{1:X4}  {2}" -f $storedSum, $sum, $(if ($sum -eq 0) { 'OK' } else { '!! 非零' }))

  # 条目：默认条目 @32，之后是 Section Header @64 与其后续条目
  function DumpEntry($buf, [int]$off, [string]$label) {
    $ind = $buf[$off]
    if ($ind -ne 0x88 -and $ind -ne 0x00) { return }
    $plat = switch ($ind) { 0x88 { 'bootable' } 0x00 { 'non-boot' } default { "0x{0:X2}" -f $ind } }
    $media = switch ($buf[$off + 1]) {
      0 { 'no emulation' }
      1 { '1.2MB floppy' }
      2 { '1.44MB floppy' }
      3 { '2.88MB floppy' }
      4 { 'hard disk' }
      default { "0x{0:X2}" -f $buf[$off + 1] }
    }
    $loadSeg = [BitConverter]::ToUInt16($buf, $off + 2)
    $sysType = $buf[$off + 4]
    $sectors = [BitConverter]::ToUInt16($buf, $off + 6)
    $loadLba = [BitConverter]::ToUInt32($buf, $off + 8)
    Write-Output ("      {0}: {1} media={2} loadSeg=0x{3:X4} sysType=0x{4:X2} sectors={5} LBA={6}" -f `
      $label, $plat, $media, $loadSeg, $sysType, $sectors, $loadLba)
  }

  DumpEntry $cat 32 '默认条目'

  # Section Header：0x90 表示后续还有条目，数量在偏移 +2
  $sectOff = 64
  $guard = 0
  while ($sectOff + 32 -le $cat.Length -and $guard -lt 8) {
    $guard++
    $sectType = $cat[$sectOff]
    if ($sectType -ne 0x90 -and $sectType -ne 0x91) { break }

    $sectCount = [BitConverter]::ToUInt16($cat, $sectOff + 2)
    $sectPlatform = switch ($cat[$sectOff + 1]) { 0x00 { 'x86' } 0xEF { 'UEFI' } default { "0x{0:X2}" -f $cat[$sectOff + 1] } }
    Write-Output ("    Section Header: type=0x{0:X2} platform={1} 条目数={2}" -f $sectType, $sectPlatform, $sectCount)

    for ($j = 0; $j -lt $sectCount; $j++) {
      DumpEntry $cat ($sectOff + 32 + $j * 32) ("section$j")
    }
    $sectOff += 32 + $sectCount * 32
  }
}
else {
  Write-Output '  !! 没有 El Torito 引导记录'
}

# ── 关键文件存在性（UDF 树） ──
$avdp = ReadSector 256
if ([BitConverter]::ToUInt16($avdp, 0) -eq 2) {
  $vdsLba = [BitConverter]::ToUInt32($avdp, 20)
  $vdsLen = [BitConverter]::ToUInt32($avdp, 16)
  $partStart = 0; $fsdLoc = 0
  for ($i = 0; $i -lt [math]::Ceiling($vdsLen / $SS); $i++) {
    $s = ReadSector ($vdsLba + $i)
    switch ([BitConverter]::ToUInt16($s, 0)) {
      5 { $partStart = [BitConverter]::ToUInt32($s, 188) }
      6 { $fsdLoc = [BitConverter]::ToUInt32($s, 252) }
    }
  }
  Write-Output ("  UDF 分区起始: {0}" -f $partStart)
}

$fs.Close()
