# ISO Splitter - Windows 镜像分卷分盘工具
# Copyright (c) 2026 ISO Splitter contributors
# SPDX-License-Identifier: MIT
## 按用户指定的 6 步流程，把官方 Windows ISO 拆成多张可引导盘（UEFI 兼容）
#
# 流程：
#   1. 挂载/解压官方 ISO 到工作目录 A
#   2. DISM /Split-Image 拆分 sources\install.wim -> install.swm, install2.swm, ...
#   3. 每张盘用**源 ISO 的 El Torito 引导映像**（BIOS 用 boot\etfsboot.com）
#   4. 复制 A 内除 install.wim 外的全部文件到每个暂存目录
#   5. install.swm -> disc1\sources\，install2.swm -> disc2\sources\，依此类推
#   6. IMAPI2 生成 UDF ISO（UEFI 必需），输出到用户目录
#
# 为什么必须 UDF：
#   官方 ISO 是 ISO9660 + UDF 双文件系统。实测其 ISO9660 主卷里**没有 EFI 目录**
#   （EFI 只存在于 UDF 树）。UEFI 固件（OVMF/VMware EFI/Hyper-V Gen2）优先从 UDF
#   读 \EFI\BOOT\BOOTX64.EFI。只有 ISO9660 的盘会报 "boot loader failed / Not Found"。
#
# 用法：
#   .\Build-SplitDiscs.ps1 -SourceIso <官方ISO> -OutputDir <输出目录> [-DiscSizeGiB 4.38]

param(
    [Parameter(Mandatory = $true)][string]$SourceIso,
    [Parameter(Mandatory = $true)][string]$OutputDir,
    [double]$DiscSizeGiB = 4.38,
    [long]$FileSizeMiB = 0,
    [string]$WorkDir,
    [switch]$KeepWork
)

$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path

# ───────────────────── 控制台编码 ─────────────────────
# 系统默认代码页是 936（GBK）。界面按 UTF-8 读取 stdout/stderr，
# 不先切过来的话，中文错误信息在界面上会变成乱码。
# 直接跑脚本时切到 UTF-8 也不影响功能（现代控制台都支持）。
try {
    [Console]::OutputEncoding = [System.Text.Encoding]::UTF8
    $OutputEncoding = [System.Text.Encoding]::UTF8
} catch { }

# ───────────────────── UI 事件通道 ─────────────────────
# 设置 COOLISO_EVENT_STREAM=1 时，额外向 stdout 输出结构化事件行：
#     ##COOLISO##{"kind":"stage","id":"split","status":"running"}
# WinUI3 界面据此精确显示进度；直接跑脚本时（控制台用法）完全不受影响。
$script:UiEvents = ($env:COOLISO_EVENT_STREAM -eq '1')



function Emit {
    param([hashtable]$Payload)
    if (-not $script:UiEvents) { return }
    $line = '##COOLISO##' + ($Payload | ConvertTo-Json -Compress -Depth 4)
    [Console]::Out.WriteLine($line)
    [Console]::Out.Flush()
}

function Stage {
    param([string]$Id, [string]$Status, [string]$Text)
    $p = @{ kind = 'stage'; id = $Id; status = $Status }
    if ($Text) { $p.text = $Text }
    Emit $p
}

function Progress {
    param([double]$Percent, [string]$Text)
    $p = @{ kind = 'progress'; percent = [Math]::Round($Percent, 1) }
    if ($Text) { $p.text = $Text }
    Emit $p
}

function Step($n, $msg) {
    Write-Host ""
    Write-Host "=== [$n] $msg ===" -ForegroundColor Cyan
}

# 参数校验失败也要走同一条错误通道，否则界面只能看到「退出码 1」
function Stop-WithError {
    param([string]$Message, [string]$Code = '')
    Emit @{ kind = 'error'; text = $Message; code = $Code }
    Write-Host ""
    Write-Host "[失败] $Message" -ForegroundColor Red
    exit 1
}

# 源镜像：先校验存在性。
# Resolve-Path 对不存在的路径不抛异常而是返回空，
# 直接取 .Path 会得到空字符串，后面挂载时报错信息会莫名其妙。
if (-not (Test-Path -LiteralPath $SourceIso -PathType Leaf)) {
    Stop-WithError "源镜像不存在或不是文件：$SourceIso"
}
$SourceIso = (Resolve-Path -LiteralPath $SourceIso).Path
if ([string]::IsNullOrWhiteSpace($SourceIso)) {
    Stop-WithError "无法解析源镜像路径"
}

# 输出目录：创建失败要明确报错。
# 注意 Resolve-Path 在路径不存在时不会抛异常而是返回空，
# 用它拿规范化路径前必须先确认目录真的存在，否则会静默得到空字符串，
# 后续 Join-Path 全部落到当前工作目录。
if (-not (Test-Path -LiteralPath $OutputDir)) {
    New-Item -ItemType Directory -Force -Path $OutputDir -ErrorAction SilentlyContinue | Out-Null
}
if (-not (Test-Path -LiteralPath $OutputDir)) {
    Stop-WithError "无法创建输出目录：$OutputDir"
}
$OutputDir = (Resolve-Path -LiteralPath $OutputDir).Path
if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    Stop-WithError "无法解析输出目录路径"
}

if (-not $WorkDir) { $WorkDir = Join-Path $OutputDir '_work' }
if (-not (Test-Path -LiteralPath $WorkDir)) {
    New-Item -ItemType Directory -Force -Path $WorkDir -ErrorAction SilentlyContinue | Out-Null
}
if (-not (Test-Path -LiteralPath $WorkDir)) {
    Stop-WithError "无法创建工作目录：$WorkDir"
}
$WorkDir = (Resolve-Path -LiteralPath $WorkDir).Path
if ([string]::IsNullOrWhiteSpace($WorkDir)) {
    Stop-WithError "无法解析工作目录路径"
}

Write-Host "=== 官方引导环境分卷分盘（UDF） ==="
Write-Host "  源 ISO   : $SourceIso"
Write-Host "  输出目录 : $OutputDir"
Write-Host "  工作目录 : $WorkDir"
Write-Host "  单盘上限 : $DiscSizeGiB GiB"

if ($script:UiEvents) {

    Progress 1 '准备中'
}

# ───────────────────────── 1. 挂载源 ISO ─────────────────────────
Step 1 "挂载源 ISO"
Stage 'mount' 'running'
$iso = $null
try {
    # Mount-DiskImage 必须在当前进程完成（子进程会被沙箱拒绝）
    Dismount-DiskImage -ImagePath $SourceIso -ErrorAction SilentlyContinue
    $iso = Mount-DiskImage -ImagePath $SourceIso -PassThru
    Start-Sleep -Seconds 3
    $vol = $iso | Get-Volume
    $drive = $vol.DriveLetter
    if (-not $drive) { throw "挂载后未获得盘符" }
    $srcRoot = "${drive}:\"
    Write-Host "  挂载为 ${drive}:  ($($vol.FileSystem))"
    Stage 'mount' 'done' "挂载为 ${drive}:"
    Progress 6 '挂载完成'

    # ───────────────────────── 2. 拆分 install.wim ─────────────────────────
    Step 2 "拆分 sources\install.wim"
    Stage 'split' 'running'
    Progress 10 '拆分 install.wim'

    $wimPath = $null
    foreach ($n in @('install.wim', 'install.esd')) {
        $p = Join-Path $srcRoot "sources\$n"
        if (Test-Path -LiteralPath $p) { $wimPath = $p; break }
    }
    if (-not $wimPath) { throw "源 ISO 内未找到 sources\install.wim 或 install.esd" }
    Write-Host "  找到: $wimPath"

    # 计算引导环境体积（除 install.wim 外）
    $envBytes = 0L
    Get-ChildItem -LiteralPath $srcRoot -Recurse -File -ErrorAction SilentlyContinue | ForEach-Object {
        if ($_.FullName -ne $wimPath) { $envBytes += $_.Length }
    }
    Write-Host ("  引导环境（除 install.wim）: {0:N1} MiB" -f ($envBytes / 1MB))

    # 分卷大小
    if ($FileSizeMiB -le 0) {
        $discBytes = [long]($DiscSizeGiB * 1GB)
        $overhead = 8MB
        $budget = $discBytes - $envBytes - $overhead
        $FileSizeMiB = [long][Math]::Floor($budget / 1MB)
        if ($FileSizeMiB -gt 4095) { $FileSizeMiB = 4095 }   # ISO9660 单文件 4GiB 上限
        Write-Host ("  自动分卷: {0} MiB（盘 {1} GiB − 环境 {2:N0} MiB − 开销 8 MiB）" -f $FileSizeMiB, $DiscSizeGiB, ($envBytes/1MB))
    }
    if ($FileSizeMiB -gt 4095) { $FileSizeMiB = 4095 }
    if ($FileSizeMiB -lt 100) { throw "分卷大小过小（$FileSizeMiB MiB），请增大 -DiscSizeGiB" }

    $swmDir = Join-Path $WorkDir 'swm'
    New-Item -ItemType Directory -Force -Path $swmDir | Out-Null
    Get-ChildItem $swmDir -Filter '*.swm' -ErrorAction SilentlyContinue | Remove-Item -Force

    # 若源为 esd，先导出为 wim（DISM 不能直接拆分 esd）
    $splitSource = $wimPath
    if ($wimPath -like '*.esd') {
        Write-Host "  源为 install.esd，先导出为 wim ..."
        $splitSource = Join-Path $WorkDir 'install.wim'
        $scratch = Join-Path $WorkDir 'dism'
        New-Item -ItemType Directory -Force -Path $scratch | Out-Null
        & "$env:SystemRoot\System32\Dism.exe" /Export-Image "/SourceImageFile:$wimPath" /SourceIndex:1 `
            "/DestinationImageFile:$splitSource" /Compress:max "/ScratchDir:$scratch" 2>&1 |
            Select-String -Pattern 'Error|错误|completed|成功|%' | ForEach-Object { "    $($_.Line.Trim())" }
        if (-not (Test-Path $splitSource)) { throw "ESD 导出失败" }
    }

    Write-Host "  拆分中（每卷 $FileSizeMiB MiB）..."
    $scratch2 = Join-Path $WorkDir 'dism'
    New-Item -ItemType Directory -Force -Path $scratch2 | Out-Null
    # 注意：DISM 参数必须用数组逐个传递。拼成单个字符串时引号会被 PowerShell 吞掉，
    # 导致 Error 87「参数错误」（R8 的同类坑）。
    $swmFirst = Join-Path $swmDir 'install.swm'
    $dismArgs = @(
        '/Split-Image'
        "/ImageFile:$splitSource"
        "/SWMFile:$swmFirst"
        "/FileSize:$FileSizeMiB"
        "/ScratchDir:$scratch2"
    )
    & "$env:SystemRoot\System32\Dism.exe" @dismArgs 2>&1 |
        Select-String -Pattern 'Error|错误|completed|成功|%' | ForEach-Object { "    $($_.Line.Trim())" }

    $swms = Get-ChildItem $swmDir -Filter 'install*.swm' | Sort-Object {
        $n = $_.BaseName -replace '^install', ''
        if ($n -eq '') { 1 } else { [int]$n }
    }
    if ($swms.Count -eq 0) { throw "DISM 未产出任何分卷" }

    Write-Host ("  产出 {0} 个分卷:" -f $swms.Count)
    $swms | ForEach-Object { Write-Host ("    {0,-16} {1,8:N1} MiB" -f $_.Name, ($_.Length / 1MB)) }

    Stage 'split' 'done' ("产出 {0} 个分卷" -f $swms.Count)
    Progress 40 '分卷拆分完成'

    # 核算
    Step 3 "体积核算"
    Stage 'verify' 'running'
    $discLimit = [long]($DiscSizeGiB * 1GB)
    $overflow = $false
    for ($i = 0; $i -lt $swms.Count; $i++) {
        $t = $envBytes + $swms[$i].Length
        $ok = if ($t -le $discLimit) { 'OK' } else { '超限' }
        if ($t -gt $discLimit) { $overflow = $true }
        Write-Host ("  disc{0}: 环境 {1,7:N1} + 卷 {2,7:N1} = {3,7:N1} MiB  [{4}]" -f `
            ($i + 1), ($envBytes / 1MB), ($swms[$i].Length / 1MB), ($t / 1MB), $ok)
    }
    if ($overflow) { throw "有盘超过单盘上限，请增大 -DiscSizeGiB 或减小 -FileSizeMiB" }

    Stage 'verify' 'done' '全部在单盘上限内'
    Progress 45 '体积核算通过'

    # ───────────────────────── 3-6. 逐盘生成 ─────────────────────────
    Step 4 "为每个分卷生成 UEFI 可引导 UDF ISO"
    Stage 'build' 'running'
    Progress 46 '生成可引导 ISO'

    # 源 ISO 的 BIOS 引导映像 = boot\etfsboot.com（实测与 El Torito 记录逐字节相同）
    $bootImg = Join-Path $srcRoot 'boot\etfsboot.com'
    if (-not (Test-Path -LiteralPath $bootImg)) { throw "源 ISO 缺少 boot\etfsboot.com" }
    Write-Host "  BIOS 引导映像: boot\etfsboot.com"

    # EFI 引导映像：官方 ISO 用 efisys_noprompt.bin。它是一份 1.47 MB 的 FAT 镜像，
    # El Torito 里只声明加载 1 个扇区，固件据此定位 UDF 中的 \EFI\BOOT\BOOTX64.EFI。
    $efiBootImg = Join-Path $srcRoot 'efi\microsoft\boot\efisys_noprompt.bin'
    if (-not (Test-Path -LiteralPath $efiBootImg)) {
        $efiBootImg = Join-Path $srcRoot 'efi\microsoft\boot\efisys.bin'
    }
    if (-not (Test-Path -LiteralPath $efiBootImg)) { throw "源 ISO 缺少 EFI 引导映像" }
    Write-Host "  EFI 引导映像: $($efiBootImg.Substring($srcRoot.Length))"

    $udfScript = Join-Path $here 'Build-UdfDualBoot.ps1'
    if (-not (Test-Path $udfScript)) { throw "缺少 $udfScript" }

    for ($i = 0; $i -lt $swms.Count; $i++) {
        $discNo = $i + 1
        $staging = Join-Path $WorkDir "staging$discNo"
        $outIso = Join-Path $OutputDir ("disc{0}.iso" -f $discNo)

        Write-Host ""
        Write-Host "  --- disc$discNo / $($swms.Count) -> $outIso ---" -ForegroundColor Yellow

        # 产物在 UI 里先以「写入中」出现，完成后补上大小
        $discPercent = 46 + [int](48 * ($i / [double]$swms.Count))
        Emit @{ kind = 'disc'; index = $discNo; name = ("disc{0}.iso" -f $discNo)
                status = 'running'; percent = $discPercent
                text = ("放入 {0}" -f $swms[$i].Name) }
        Progress $discPercent ("生成 disc{0}/{1}" -f $discNo, $swms.Count)

        # 清理暂存
        if (Test-Path $staging) { Remove-Item -Recurse -Force $staging }
        New-Item -ItemType Directory -Force -Path $staging | Out-Null

        # 4. 复制除 install.wim 外的全部文件（保持目录结构）
        Write-Host "    复制引导环境..."
        $copied = 0
        Get-ChildItem -LiteralPath $srcRoot -Recurse -File -ErrorAction SilentlyContinue | ForEach-Object {
            if ($_.FullName -eq $wimPath) { return }
            $rel = $_.FullName.Substring($srcRoot.Length)
            # 排除任何 sources\install*.wim/esd/swm（避免带入原映像或旧分卷）
            if ($rel -match '^sources\\install[^\\]*\.(wim|esd|swm)$') { return }
            $dest = Join-Path $staging $rel
            $destDir = Split-Path -Parent $dest
            if (-not (Test-Path -LiteralPath $destDir)) { New-Item -ItemType Directory -Force -Path $destDir | Out-Null }
            Copy-Item -LiteralPath $_.FullName -Destination $dest -Force
            $copied++
        }
        Write-Host ("    已复制 {0} 个文件" -f $copied)

        # 5. 放入本盘分卷
        $volDest = Join-Path $staging 'sources'
        if (-not (Test-Path -LiteralPath $volDest)) { New-Item -ItemType Directory -Force -Path $volDest | Out-Null }
        Copy-Item -LiteralPath $swms[$i].FullName -Destination (Join-Path $volDest $swms[$i].Name) -Force
        Write-Host ("    放入分卷: {0}" -f $swms[$i].Name)

        # 5b. disc1 额外放一份「分卷收集」脚本
        #     微软官方文档明确：所有 .swm 必须在同一文件夹，Win10/11 的 setup
        #     **不会**提示换盘。所以需要先把各盘分卷收到硬盘，再 /InstallFrom。
        #     该脚本用 Shift+F10 打开的命令行里运行。
        if ($discNo -eq 1) {
            # 模板查找：开发目录里是 收集分卷_GBK.cmd（GBK 预转换版），
            # 便携版发布包里则是 收集分卷.cmd（构建时已转 GBK）。
            $template = Join-Path $here '收集分卷_GBK.cmd'
            if (-not (Test-Path -LiteralPath $template)) {
                $template = Join-Path $here '收集分卷.cmd'
            }
            if (Test-Path -LiteralPath $template) {
                # 从 install.swm 头读出期望的分卷总数，注入脚本，
                # 让收集时能精确判断"是否已收齐"，而不是只看编号连续。
                # WIM 头结构：0x28 = PartNumber(2B)，0x2A = TotalParts(2B)
                $totalParts = 0
                try {
                    $fh = [System.IO.File]::OpenRead($swms[0].FullName)
                    try {
                        $hdr = New-Object byte[] 48
                        $fh.Read($hdr, 0, 48) | Out-Null
                        $totalParts = [BitConverter]::ToUInt16($hdr, 0x2A)
                    } finally { $fh.Dispose() }
                } catch { $totalParts = 0 }

                $gbk = [System.Text.Encoding]::GetEncoding(936)
                $body = [System.IO.File]::ReadAllText($template, $gbk)
                # 模板里是 set "TOTAL=SCAN"，命中时替换为实际卷数
                if ($totalParts -ge 1 -and $totalParts -le 9) {
                    $body = $body.Replace('set "TOTAL=SCAN"', "set `"TOTAL=$totalParts`"")
                    Write-Host ("    收集脚本：注入总卷数 {0}" -f $totalParts)
                } else {
                    Write-Host ("    [警告] 分卷数 {0} 超出脚本单数字支持范围，保持 SCAN（退化为编号连续判断）" -f $totalParts) -ForegroundColor Yellow
                }
                [System.IO.File]::WriteAllText((Join-Path $staging '收集分卷.cmd'), $body, $gbk)
                Write-Host '    已加入「收集分卷.cmd」（准备阶段收集各盘分卷用）'
            } else {
                Write-Host '    [警告] 缺少 收集分卷_GBK.cmd，跳过' -ForegroundColor Yellow
            }
        }

        # 6. IMAPI2 生成 UDF ISO
        Write-Host "    生成 ISO（UDF）..."
        & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $udfScript `
            -SourceDir $staging -OutputIso $outIso -BiosBootImage $bootImg `
            -EfiBootImage $efiBootImg -VolumeName ("WIN_DISC{0}" -f $discNo) `
            -UdfRevision 0x102 2>&1 |
            ForEach-Object { "      $_" }

        if (-not (Test-Path -LiteralPath $outIso)) { throw "disc$discNo 生成失败" }
        Write-Host ("    完成: {0:N1} MiB" -f ((Get-Item -LiteralPath $outIso).Length / 1MB))

        Emit @{ kind = 'disc'; index = $discNo; name = ("disc{0}.iso" -f $discNo)
                status = 'done'; percent = 100
                size = (Get-Item -LiteralPath $outIso).Length }

        if (-not $KeepWork) { Remove-Item -Recurse -Force $staging -ErrorAction SilentlyContinue }
    }

    Stage 'build' 'done' ("生成 {0} 张盘" -f $swms.Count)
}
catch {
    # 把失败原因与 HRESULT 一起抛给 UI（DISM 的空间不足等常见错误都有明确码）
    $msg = $_.Exception.Message
    $code = ''
    if ($_.Exception -is [System.ComponentModel.Win32Exception]) {
        $code = '0x{0:X8}' -f $_.Exception.NativeErrorCode
    }
    elseif ($msg -match '0x[0-9A-Fa-f]{8}') {
        $code = $Matches[0]
    }
    Emit @{ kind = 'error'; text = $msg; code = $code }
    Write-Host ""
    Write-Host "[失败] $msg" -ForegroundColor Red
    throw
}
finally {
    if ($iso) { Dismount-DiskImage -ImagePath $SourceIso -ErrorAction SilentlyContinue }
}

# ── 清理中间文件 ──────────────────────────────────────────────
# 规则：
#   -KeepWork                 → 全部保留（用户要求排查用）
#   成功且未 -KeepWork         → 删除中间文件（默认 _work 整个删掉）
#   失败且未 -KeepWork         → 保留，供续跑与排查
#
# 之前只删 staging*，swm（可达数 GB）和 dism 一直留在 _work 里，
# 与界面「已清理中间文件」的提示不符。
#
# 注意：本段在 finally 之后，失败时已经被 throw 打断，走不到这里，
# 所以「失败保留」是天然成立的，不需要再判断 BuildFailed。
if ($KeepWork) {
    Write-Host ""
    Write-Host "  已保留中间文件: $WorkDir" -ForegroundColor DarkGray
}
elseif (Test-Path -LiteralPath $WorkDir) {
    Write-Host ""
    Write-Host "  清理中间文件..."

    # 默认工作目录（<输出目录>\_work）整体删掉；
    # 用户用 -WorkDir 指定了其他位置时，只删本工具生成的内容，
    # 避免误删那个目录里原本就有的东西。
    $isDefaultWorkDir = ($WorkDir -eq (Join-Path $OutputDir '_work'))

    $targets = if ($isDefaultWorkDir) {
        @($WorkDir)
    } else {
        @(
            (Join-Path $WorkDir 'swm'),
            (Join-Path $WorkDir 'dism'),
            (Join-Path $WorkDir 'install.wim')
        ) + @(Get-ChildItem -LiteralPath $WorkDir -Filter 'staging*' -ErrorAction SilentlyContinue |
                Select-Object -ExpandProperty FullName)
    }

    $failed = @()
    foreach ($t in $targets) {
        if (-not $t) { continue }
        if (-not (Test-Path -LiteralPath $t)) { continue }
        try {
            Remove-Item -Recurse -Force -LiteralPath $t -ErrorAction Stop
        }
        catch {
            $failed += $t
        }
    }

    if ($failed.Count -eq 0) {
        Write-Host "  已清理: $WorkDir" -ForegroundColor DarkGray
    }
    else {
        # 常见原因：资源管理器或杀软占用某个文件。不能因此判定构建失败。
        Write-Host ("  [警告] 有 {0} 项未能删除（可能被占用）：" -f $failed.Count) -ForegroundColor Yellow
        $failed | ForEach-Object { Write-Host ("         {0}" -f $_) -ForegroundColor DarkGray }
        Write-Host ("         可稍后手动删除：{0}" -f $WorkDir) -ForegroundColor DarkGray
    }
}

Step 5 "完成"
Get-ChildItem $OutputDir -Filter '*.iso' | Sort-Object Name |
    ForEach-Object { Write-Host ("  {0,-14} {1,8:N1} MiB" -f $_.Name, ($_.Length / 1MB)) }
Write-Host ""
Write-Host "输出目录: $OutputDir"

Stage 'finish' 'done' '全部完成'
Progress 100 '完成'
Emit @{ kind = 'done'; percent = 100; text = $OutputDir }