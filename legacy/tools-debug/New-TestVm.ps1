# 创建一台用于验证 disc1 的 VMware 虚拟机（BIOS 引导 + 光驱启动）
# 用法: .\New-TestVm.ps1 -VmDir <目录> -IsoPath <disc1.iso> [-Uefi]

param(
    [Parameter(Mandatory = $true)][string]$VmDir,
    [Parameter(Mandatory = $true)][string]$IsoPath,
    [switch]$Uefi,
    [int]$MemMb = 3072,
    [int]$CpuCount = 2,
    [int]$DiskGb = 40
)

$ErrorActionPreference = 'Stop'

if (-not (Test-Path $IsoPath)) { throw "ISO 不存在: $IsoPath" }
$IsoPath = (Resolve-Path $IsoPath).Path

# 目录必须为空或不存在 —— 避免误用已有 VM
if (Test-Path $VmDir) {
    $existing = Get-ChildItem $VmDir -Force -ErrorAction SilentlyContinue
    if ($existing) { throw "目录非空，拒绝创建: $VmDir" }
} else {
    New-Item -ItemType Directory -Force -Path $VmDir | Out-Null
}

$vmxPath = Join-Path $VmDir 't.vmx'
$vmdkPath = Join-Path $VmDir 'disk.vmdk'

$fw = if ($Uefi) { 'efi' } else { 'bios' }

$lines = @(
    '.encoding = "windows-1252"',
    'config.version = "8"',
    'virtualHW.version = "20"',
    'displayName = "disc1-probe"',
    'guestOS = "windows9-64"',
    "memsize = `"$MemMb`"",
    "numvcpus = `"$CpuCount`"",
    'cpuid.coresPerSocket = "2"',
    '',
    '# ---- 固件 ----',
    "firmware = `"$fw`"",
    '',
    '# ---- 虚拟磁盘（空白，待分区）----',
    "scsi0.present = `"TRUE`"",
    'scsi0.virtualDev = "lsilogic"',
    "scsi0:0.present = `"TRUE`"",
    "scsi0:0.fileName = `"$vmdkPath`"",
    'scsi0:0.deviceType = "disk"',
    '',
    '# ---- 光驱：disc1 ----',
    "ide1:0.present = `"TRUE`"",
    'ide1:0.deviceType = "cdrom-image"',
    "ide1:0.fileName = `"$IsoPath`"",
    "ide1:0.startConnected = `"TRUE`"",
    '',
    '# ---- 从光驱优先启动 ----',
    'bios.bootOrder = "cdrom,hdd"',
    'bios.forceSetupOnce = "FALSE"',
    'bios.hddOrder = "scsi0:0"',
    '',
    '# ---- 让出 CPU/内存，避免主机卡死 ----',
    'powerType.powerOff = "soft"',
    'powerType.reset = "soft"',
    '',
    '# ---- 关掉不必要的设备 ----',
    'usb.present = "TRUE"',
    'sound.present = "FALSE"',
    'ethernet0.present = "FALSE"',
    '',
    '# ---- 显示：SVGA，便于截屏 ----',
    'svga.autodetect = "TRUE"',
    'mks.enable3d = "FALSE"',
    '',
    '# ---- 工具 ----',
    'tools.syncTime = "FALSE"',
    'isolation.tools.hgfs.disable = "TRUE"'
)

[System.IO.File]::WriteAllLines($vmxPath, $lines, (New-Object System.Text.UTF8Encoding($false)))

# 创建空白虚拟磁盘
$vdisk = 'C:\Program Files (x86)\VMware\VMware Workstation\vmware-vdiskmanager.exe'
if (-not (Test-Path $vdisk)) { throw "找不到 vmware-vdiskmanager.exe" }
$prev = $ErrorActionPreference
$ErrorActionPreference = 'Continue'
& $vdisk -c -s "${DiskGb}GB" -a lsilogic -t 0 $vmdkPath 2>&1 | Out-Null
$ErrorActionPreference = $prev
if (-not (Test-Path $vmdkPath)) { throw "虚拟磁盘创建失败: $vmdkPath" }

Write-Host ""
Write-Host "已创建: $vmxPath"
Write-Host "  固件   : $fw"
Write-Host "  内存   : $MemMb MB   CPU: $CpuCount"
Write-Host "  磁盘   : $DiskGb GB (空白)"
Write-Host "  光驱   : $IsoPath"
Write-Host "  启动序 : 光驱优先"
