param(
  [string]$Exe = '',
  [int]$WaitSec = 7
)

if ($Exe -eq '') {
  $Exe = Join-Path $PSScriptRoot '..\..\src\CoolIso.App\bin\Release\net8.0-windows10.0.19041.0\win-x64\CoolIso.exe'
}
$Exe = (Resolve-Path $Exe).Path
$verify = Join-Path $PSScriptRoot 'verify-text-live.ps1'
$dump = Join-Path $PSScriptRoot 'uia-dump.ps1'

$states = @('idle', 'running', 'done', 'failed')
$themes = @('light', 'dark')

$fail = 0
$totalChecked = 0

foreach ($theme in $themes) {
  foreach ($state in $states) {
    $args = "--demo=$state --theme=$theme"
    $out = & powershell -NoProfile -ExecutionPolicy Bypass -File $verify -Exe $Exe -AppArgs $args -WaitSec $WaitSec 2>&1

    $head = $out | Where-Object { $_ -match '^args=' } | Select-Object -First 1
    $noInk = 0
    if ($head -match 'checked=(\d+) noInk=(\d+)') {
      $totalChecked += [int]$Matches[1]
      $noInk = [int]$Matches[2]
    } else {
      $noInk = -1
    }

    $status = if ($noInk -eq 0) { 'PASS' } else { 'FAIL'; }
    if ($noInk -ne 0) { $fail++ }

    Write-Output ("{0,-6} {1,-8} {2}" -f $theme, $state, $status)
    $out | Where-Object { $_ -match 'NO INK' } | ForEach-Object { Write-Output ("        " + $_.Trim()) }

    Start-Sleep -Milliseconds 500
  }
}

Write-Output ""
Write-Output "---- text controls checked: $totalChecked, failing cases: $fail"
if ($fail -eq 0) { Write-Output 'RESULT: ALL PASS' } else { Write-Output 'RESULT: FAILURES' }
