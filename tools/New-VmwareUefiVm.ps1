# 创建 VMware UEFI (EFI) + SATA 光驱的测试虚拟机
# 用于验证 VMware 的 UEFI 固件能否从 SATA 光驱引导
# （v1.0 R16 曾记录：VMware UEFI + IDE 光驱无法引导）

param(
    [Parameter(Mandatory = $true)][string]$IsoPath,
    [Parameter(Mandatory = $true)][string]$VmDir,
    [string]$VmName = 'uefi-sata',
    [int]$MemMb = 4096,
    [int]$Cpu = 2,
    [int]$DiskGb = 40
)

$ErrorActionPreference = 'Stop'

if (-not (Test-Path $IsoPath)) { throw "ISO 不存在: $IsoPath" }
$IsoPath = (Resolve-Path $IsoPath).Path

# 拒绝非空目录，避免误用
if (Test-Path $VmDir) {
    if (Get-ChildItem $VmDir -Force -ErrorAction SilentlyContinue) { throw "目录非空: $VmDir" }
} else {
    New-Item -ItemType Directory -Force $VmDir | Out-Null
}

$vmdk = Join-Path $VmDir 'disk.vmdk'
$vdm = 'C:\Program Files (x86)\VMware\VMware Workstation\vmware-vdiskmanager.exe'
$prev = $ErrorActionPreference
$ErrorActionPreference = 'Continue'
& $vdm -c -s "${DiskGb}GB" -a lsilogic -t 0 $vmdk 2>&1 | Out-Null
$ErrorActionPreference = $prev
if (-not (Test-Path $vmdk)) { throw "虚拟磁盘创建失败" }

# 关键：
#   firmware = "efi"        → 纯 UEFI
#   光驱挂 SATA（不是 IDE）  → 这是与 v1.0 失败案例的唯一差异
#   sata0:0 = 硬盘, sata0:1 = 光驱
$lines = @(
    '.encoding = "windows-1252"',
    'config.version = "8"',
    'virtualHW.version = "20"',
    "displayName = `"$VmName`"",
    'guestOS = "windows9-64"',
    "memsize = `"$MemMb`"",
    "numvcpus = `"$Cpu`"",
    'cpuid.coresPerSocket = "2"',
    '',
    'firmware = "efi"',
    'uefi.secureBoot.enabled = "FALSE"',
    '',
    'sata0.present = "TRUE"',
    'sata0:0.present = "TRUE"',
    "sata0:0.fileName = `"$vmdk`"",
    'sata0:0.deviceType = "disk"',
    'sata0:1.present = "TRUE"',
    'sata0:1.deviceType = "cdrom-image"',
    "sata0:1.fileName = `"$IsoPath`"",
    'sata0:1.startConnected = "TRUE"',
    '',
    'bios.bootOrder = "cdrom,hdd"',
    '',
    'sound.present = "FALSE"',
    'ethernet0.present = "FALSE"',
    'usb.present = "TRUE"',
    'svga.autodetect = "TRUE"',
    'mks.enable3d = "FALSE"',
    'tools.syncTime = "FALSE"'
)
[System.IO.File]::WriteAllLines((Join-Path $VmDir 't.vmx'), $lines, (New-Object System.Text.UTF8Encoding($false)))

# 清掉旧 nvram，让固件重新枚举启动项
Remove-Item (Join-Path $VmDir 'nvram') -Force -ErrorAction SilentlyContinue

Write-Host "已创建: $VmDir\t.vmx"
Write-Host "  固件 : EFI (UEFI)"
Write-Host "  光驱 : SATA (0,1)  <- 与 IDE 的区别在此"
Write-Host "  硬盘 : SATA (0,0)  $DiskGb GB"
Write-Host "  ISO  : $IsoPath"
Write-Host "  启动 : 光驱优先"
