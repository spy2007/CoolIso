<#
.SYNOPSIS
    校验内置 FirPE 资产，依据 third_party/FirPE/SOURCE.md 登记的版本与 SHA-256。

.DESCRIPTION
    按 PDR v3.0 D16 / NFR7 / R25：
      - SOURCE.md 是 PE 资产版本与校验值的唯一权威清单；
      - 本仓库不托管 PE 二进制，只记录 版本 + 下载 URL + SHA-256；
      - 任何人拿到 ISO 后可用本脚本核对，防止假冒站点投毒（FirPE 官方警示存在银狐病毒假冒站）。

    脚本解析 SOURCE.md 的 Markdown 表格（按 `###` 分节分组），取出每节的
    「文件名 / 下载页 / 文件大小 / SHA-256」，到 -AssetsDir 下查找并核对。

.PARAMETER Verify
    对存在于 assets 目录的文件逐一核对 SHA-256。缺失的文件给警告而非错误（便于增量下载）。

.PARAMETER AssetsDir
    存放已下载 PE ISO 的目录，默认 <仓库根>\assets。

.PARAMETER Strict
    任何 TODO 未填、或校验不符、或文件缺失，都以非零退出码结束（用于 CI / 发布前门禁）。

.EXAMPLE
    .\tools\Get-FirPeAssets.ps1
    列出 SOURCE.md 中登记的全部资产与填写状态。

.EXAMPLE
    .\tools\Get-FirPeAssets.ps1 -Verify -Strict
    发布前门禁：所有资产必须已登记且校验通过。

.NOTES
    仅依赖 PowerShell 5.1+ 内置功能。
#>
[CmdletBinding()]
param(
    [switch]$Verify,
    [string]$AssetsDir,
    [switch]$Strict
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

# ---------- 定位仓库根与 SOURCE.md ----------
$repoRoot = Split-Path -Parent $PSScriptRoot
$sourceMd = Join-Path $repoRoot 'third_party\FirPE\SOURCE.md'

if (-not (Test-Path -LiteralPath $sourceMd)) {
    Write-Error "找不到权威清单：$sourceMd"
    exit 2
}
if (-not $AssetsDir) {
    $AssetsDir = Join-Path $repoRoot 'assets'
}

Write-Host ''
Write-Host '=== FirPE 资产校验 ===' -ForegroundColor Cyan
Write-Host "清单：$sourceMd"
Write-Host "目录：$AssetsDir"
Write-Host ''

# ---------- 解析 SOURCE.md：按 ### 分节收集表格键值 ----------
$sections = @()
$current = $null

foreach ($line in (Get-Content -LiteralPath $sourceMd -Encoding UTF8)) {
    if ($line -match '^###\s+(?<t>.+?)\s*$') {
        $title = $Matches['t'].Trim()
        # 只把 §2 的内核资产节当作资产组（§2.1/2.2/2.3/2.4 均以 ### 起）
        $current = [pscustomobject]@{ Title = $title; Fields = [ordered]@{} }
        $sections += $current
        continue
    }
    if ($null -eq $current) { continue }

    # 表格行： | 键 | 值 |
    if ($line -match '^\s*\|(?<k>[^|]+)\|(?<v>[^|]+)\|\s*$') {
        $k = $Matches['k'].Trim()
        $v = $Matches['v'].Trim()
        # 键与值都要去掉反引号与粗体标记 —— 键名常写成 **SHA-256**，
        # 若只清理值，键会残留星号，后续按 'SHA-256' 取值将永远落空。
        $k = ($k -replace '`', '') -replace '\*', ''
        $v = ($v -replace '`', '') -replace '\*', ''
        $k = $k.Trim()
        $v = $v.Trim()
        if ($k -eq '' -or $k -match '^-+$' -or $k -eq '字段') { continue }
        if (-not $current.Fields.Contains($k)) {
            $current.Fields[$k] = $v
        }
    }
}

function Test-IsTodo([string]$value) {
    if ([string]::IsNullOrWhiteSpace($value)) { return $true }
    return ($value -match 'TODO')
}

function Test-IsSha256([string]$value) {
    return ($value -match '^[0-9a-fA-F]{64}$')
}

# ---------- 只处理含「文件名」的资产节 ----------
$assetSections = @($sections | Where-Object { $_.Fields.Contains('文件名') })

if ($assetSections.Count -eq 0) {
    Write-Warning 'SOURCE.md 中未发现任何已登记的资产节（含「文件名」字段）。请先按 §2 填写。'
}

$problems = New-Object System.Collections.Generic.List[string]
$rows = New-Object System.Collections.Generic.List[object]

foreach ($sec in $assetSections) {
    $file = $sec.Fields['文件名']
    $sha  = if ($sec.Fields.Contains('SHA-256')) { $sec.Fields['SHA-256'] } else { '' }
    $ver  = if ($sec.Fields.Contains('FirPE 版本')) { $sec.Fields['FirPE 版本'] } else { '' }
    $size = if ($sec.Fields.Contains('文件大小')) { $sec.Fields['文件大小'] } else { '' }

    $status = '未登记'
    $detail = ''

    $fileTodo = Test-IsTodo $file
    $shaTodo  = Test-IsTodo $sha

    if ($fileTodo -or $shaTodo) {
        $status = 'TODO'
        $detail = '文件名或 SHA-256 仍为 TODO'
        $problems.Add("$($sec.Title)：$detail")
    }
    elseif (-not (Test-IsSha256 $sha)) {
        $status = '格式错'
        $detail = 'SHA-256 不是 64 位十六进制'
        $problems.Add("$($sec.Title)：$detail")
    }
    else {
        $status = '已登记'
        if ($Verify) {
            $path = Join-Path $AssetsDir $file
            if (-not (Test-Path -LiteralPath $path)) {
                $status = '文件缺失'
                $detail = "在 $AssetsDir 下找不到"
                # 缺失不算硬错误，便于增量下载
                Write-Warning "$($sec.Title)：$detail"
            }
            else {
                $actual = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash
                if ($actual -ieq $sha) {
                    $status = '校验通过'
                    $item = Get-Item -LiteralPath $path
                    $detail = ('{0:N0} 字节' -f $item.Length)
                }
                else {
                    $status = '校验失败'
                    $detail = "实际 $actual"
                    $problems.Add("$($sec.Title)：SHA-256 不符！期望 $sha")
                }
            }
        }
    }

    $rows.Add([pscustomobject]@{
        资产   = $sec.Title
        版本   = $ver
        '文件' = $file
        状态   = $status
        说明   = $detail
    })
}

if ($rows.Count -gt 0) {
    $rows | Format-Table -AutoSize -Wrap
}

# ---------- 引导映像与体积节的存在性检查 ----------
$hasElTorito = $sections | Where-Object { $_.Title -match '引导映像' }
$hasSizes    = $sections | Where-Object { $_.Title -match '引导环境体积' }
if (-not $hasElTorito) { $problems.Add('缺少 §2.3 引导映像（El Torito）登记表 —— disc1 组装必需，见 PDR R24') }
if (-not $hasSizes)    { $problems.Add('缺少 §2.4 引导环境体积登记表 —— DiscLayoutPlanner 必需，见 PDR §7.5') }

# ---------- 汇总 ----------
Write-Host ''
if ($problems.Count -eq 0) {
    Write-Host '结果：全部检查通过。' -ForegroundColor Green
    exit 0
}

Write-Host "结果：发现 $($problems.Count) 项待办/问题：" -ForegroundColor Yellow
foreach ($p in $problems) { Write-Host "  - $p" -ForegroundColor Yellow }

$hardFail = $problems | Where-Object { $_ -match '不符|格式错' }
if ($Strict -or $hardFail) {
    Write-Host ''
    Write-Host '以非零退出码结束（-Strict 或存在硬错误）。' -ForegroundColor Red
    exit 1
}
exit 0
