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

# 定位分区与 FSD
$avdp = ReadSector 256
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
Write-Output "partStart=$partStart fsdLoc=$fsdLoc"

$fsd = ReadSector ($partStart + $fsdLoc)
$rootBlock = [BitConverter]::ToUInt32($fsd, 404)
Write-Output "rootBlock=$rootBlock"

$fe = ReadSector ($partStart + $rootBlock)

Write-Output ''
Write-Output '=== Root File Entry 前 200 字节（每行 16 字节） ==='
for ($i = 0; $i -lt 200; $i += 16) {
  $hex = ($fe[$i..($i + 15)] | ForEach-Object { '{0:X2}' -f $_ }) -join ' '
  $asc = ($fe[$i..($i + 15)] | ForEach-Object { if ($_ -ge 32 -and $_ -lt 127) { [char]$_ } else { '.' } }) -join ''
  Write-Output ("  {0,4}  {1}  {2}" -f $i, $hex, $asc)
}

Write-Output ''
Write-Output '=== 关键字段 ==='
Write-Output ("  tagId            @0   = 0x{0:X4}" -f [BitConverter]::ToUInt16($fe, 0))
Write-Output ("  ICB FileType     @27  = {0}" -f $fe[27])
$infoLen = [BitConverter]::ToUInt64($fe, 56)
Write-Output ("  infoLength       @56  = {0}" -f $infoLen)
$extAttrLen = [BitConverter]::ToUInt32($fe, 168)
$adLen = [BitConverter]::ToUInt32($fe, 172)
Write-Output ("  extAttrLen       @168 = {0}" -f $extAttrLen)
Write-Output ("  allocDescLen     @172 = {0}" -f $adLen)

# 关键：分配描述符从 176 + extAttrLen 开始
$adStart = 176 + $extAttrLen
$adRaw = [BitConverter]::ToUInt32($fe, $adStart)
$adType = ($adRaw -shr 30) -band 3
$adExtentLen = $adRaw -band 0x3FFFFFFF
$adPos = [BitConverter]::ToUInt32($fe, $adStart + 4)
Write-Output ("  AD[0]            @{0} = raw=0x{1:X8} type={2} len={3} pos={4}" -f $adStart, $adRaw, $adType, $adExtentLen, $adPos)

# 目录数据长度以 infoLength 为准
$dirLen = [int][math]::Min($infoLen, 1MB)
$dirData = ReadSector ($partStart + $adPos) ([math]::Ceiling($dirLen / $SS))

Write-Output ''
Write-Output '=== 根目录 File Identifier Descriptors ==='
$pos = 0
$guard = 0
while ($pos -lt $dirLen -and $guard -lt 400) {
  $guard++
  $tag = [BitConverter]::ToUInt16($dirData, $pos)
  if ($tag -ne 257) {
    $next = [int]([math]::Floor($pos / $SS) + 1) * $SS
    if ($next -le $pos) { break }
    $pos = $next
    continue
  }

  $fileChar = $dirData[$pos + 18]
  $nameLenBytes = $dirData[$pos + 19]
  $implUseLen = [BitConverter]::ToUInt16($dirData, $pos + 36)
  $nameOff = $pos + 38 + $implUseLen

  # FID 记录长度 = 38 + L_IU + L_FI，按 4 字节对齐（不是 L_FI！）
  $recLen = $pos + 38 + $implUseLen + $nameLenBytes
  $recLen = (($recLen + 3) -shr 2) -shl 2
  $advance = $recLen - $pos

  $name = ''
  if ($nameLenBytes -gt 1) {
    # d-characters: 第 1 字节是压缩 ID（8 = Latin-1，16 = UCS-2 BE），其后是名称
    $cid = $dirData[$nameOff]
    $len = $nameLenBytes - 1
    if ($len -gt 0) {
      $raw = New-Object byte[] $len
      [Array]::Copy($dirData, $nameOff + 1, $raw, 0, $len)
      if ($cid -eq 8) { $name = [System.Text.Encoding]::UTF8.GetString($raw) }
      elseif ($cid -eq 16) { $name = [System.Text.Encoding]::BigEndianUnicode.GetString($raw) }
      else { $name = [System.Text.Encoding]::ASCII.GetString($raw) }
    }
  }

  $isParent = ($fileChar -band 8) -ne 0
  $isDir = ($fileChar -band 2) -ne 0
  Write-Output ("  pos={0,5} advance={1,3} fileChar=0x{2:X2} dir={3,-5} name='{4}'" -f $pos, $advance, $fileChar, $isDir, $name)

  if ($advance -le 0) { break }
  $pos += $advance
}

$fs.Close()
