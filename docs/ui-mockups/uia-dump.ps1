param(
  [Parameter(Mandatory)][string]$Exe,
  [string]$AppArgs = '',
  [int]$WaitSec = 8,
  [string]$OutTxt = ''
)

Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

$proc = if ($AppArgs -ne '') {
  Start-Process $Exe -ArgumentList $AppArgs -PassThru
} else {
  Start-Process $Exe -PassThru
}
Start-Sleep -Seconds $WaitSec

if ($proc.HasExited) {
  Write-Output "EXITED code=$($proc.ExitCode)"
  exit 1
}

$root = [System.Windows.Automation.AutomationElement]::RootElement
$cond = New-Object System.Windows.Automation.PropertyCondition(
  [System.Windows.Automation.AutomationElement]::ProcessIdProperty, $proc.Id)

$win = $null
for ($i = 0; $i -lt 20 -and $null -eq $win; $i++) {
  $win = $root.FindFirst([System.Windows.Automation.TreeScope]::Children, $cond)
  if ($null -eq $win) { Start-Sleep -Milliseconds 500 }
}

if ($null -eq $win) {
  Write-Output "NO UIA WINDOW"
  $proc.Kill()
  exit 2
}

$lines = New-Object System.Collections.Generic.List[string]
$lines.Add("WINDOW name='$($win.Current.Name)'")

# 收集所有带文本的元素
$all = $win.FindAll([System.Windows.Automation.TreeScope]::Descendants,
  [System.Windows.Automation.Condition]::TrueCondition)

$texts = @()
foreach ($el in $all) {
  try {
    $name = $el.Current.Name
    if ([string]::IsNullOrWhiteSpace($name)) { continue }
    $ct = $el.Current.ControlType.ProgrammaticName -replace 'ControlType\.', ''
    $r = $el.Current.BoundingRectangle
    if ($r.Width -le 0 -or $r.Height -le 0) { continue }
    $texts += [pscustomobject]@{
      Type = $ct
      Name = $name
      X = [int]$r.X; Y = [int]$r.Y; W = [int]$r.Width; H = [int]$r.Height
    }
  } catch { }
}

foreach ($t in ($texts | Sort-Object Y, X)) {
  $lines.Add(("  {0,-12} {1,4},{2,-4} {3,4}x{4,-3} | {5}" -f $t.Type, $t.X, $t.Y, $t.W, $t.H, $t.Name))
}

$lines.Add("---- text elements: $($texts.Count)")

if ($OutTxt -ne '') {
  $lines | Set-Content -Path $OutTxt -Encoding UTF8
}

$lines | ForEach-Object { Write-Output $_ }

$proc.Kill()
Write-Output "DONE"
