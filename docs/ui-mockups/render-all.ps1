<#
  render-all.ps1 - 批量渲染所有设计稿（浅色 + 深色）
#>
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot

$jobs = @(
  @{ Name = 'draft-a'; W = 1180; H = 620 },
  @{ Name = 'draft-b'; W = 1080; H = 660 },
  @{ Name = 'draft-c'; W = 1120; H = 640 },
  @{ Name = 'draft-d'; W = 1200; H = 700 },
  @{ Name = 'draft-e'; W = 1080; H = 680 },
  @{ Name = 'draft-f'; W = 1200; H = 700 },
  @{ Name = 'draft-g'; W = 1200; H = 700 }
)

foreach ($j in $jobs) {
  foreach ($t in @('light','dark')) {
    $out = Join-Path $root ("{0}-{1}.png" -f $j.Name, $t)
    & powershell -NoProfile -STA -ExecutionPolicy Bypass -File (Join-Path $root 'render.ps1') `
      -DraftFile (Join-Path $root ($j.Name + '.xaml')) -Output $out -Theme $t `
      -WinWidth $j.W -WinHeight $j.H | Out-Null
    Write-Output ("rendered {0}-{1}.png" -f $j.Name, $t)
  }
}
