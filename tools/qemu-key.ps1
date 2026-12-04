# 通过 QEMU monitor 的 sendkey 发送组合键 / 输入文本 / 抓屏
#
# 为什么用 sendkey：
#   QEMU monitor 的 sendkey 直接把按键注入 PS/2 或 USB HID 层，
#   客户机（Windows PE）能可靠接收，不受宿主窗口焦点、虚拟机缩放影响。
#   相比之下合成鼠标事件（mouse_event/SendInput）在 VMware/QEMU 里都不可靠。
#
# 用法：
#   .\qemu-key.ps1 -Port 4449 -Keys "shift-f10"          # 发送组合键
#   .\qemu-key.ps1 -Port 4449 -TypeText "dir /b"         # 逐字符输入文本
#   .\qemu-key.ps1 -Port 4449 -Keys "ret"                # 回车
#   .\qemu-key.ps1 -Port 4449 -Screenshot C:\shot.ppm    # 抓屏

param(
    [int]$Port = 4449,
    [string]$Keys,
    [string]$Screenshot,
    [string]$TypeText,
    [int]$WaitMs = 0,
    [int]$CharDelayMs = 90
)

$ErrorActionPreference = 'Stop'

# QEMU sendkey 支持的键名映射（覆盖 cmd 常用字符）
$keyMap = @{
    'a'='a';'b'='b';'c'='c';'d'='d';'e'='e';'f'='f';'g'='g';'h'='h';'i'='i';'j'='j'
    'k'='k';'l'='l';'m'='m';'n'='n';'o'='o';'p'='p';'q'='q';'r'='r';'s'='s';'t'='t'
    'u'='u';'v'='v';'w'='w';'x'='x';'y'='y';'z'='z'
    '0'='0';'1'='1';'2'='2';'3'='3';'4'='4';'5'='5';'6'='6';'7'='7';'8'='8';'9'='9'
    ' '='spc'
    '.'='dot'
    ','='comma'
    '/'='slash'
    '\'='backslash'
    '-'='minus'
    '='='equal'
    ';'='semicolon'
    "'"='apostrophe'
    '['='bracket_left'
    ']'='bracket_right'
    # 需要 Shift 的符号
    '%'='shift-5'
    '('='shift-9'
    ')'='shift-0'
    '"'='shift-apostrophe'
    '*'='shift-8'
    '@'='shift-2'
    '#'='shift-3'
    '!'='shift-1'
    '$'='shift-4'
    '&'='shift-7'
    '+'='shift-equal'
    ':'='shift-semicolon'
    '<'='shift-comma'
    '>'='shift-dot'
    '?'='shift-slash'
    '_'='shift-minus'
    '^'='shift-6'
    '~'='shift-grave_accent'
    '`'='grave_accent'
    '|'='shift-backslash'
}

# 大写字母
$upperMap = @{}
foreach ($ch in 'ABCDEFGHIJKLMNOPQRSTUVWXYZ'.ToCharArray()) {
    $upperMap[[string]$ch] = 'shift-' + $ch.ToString().ToLower()
}

function Open-Monitor([int]$p) {
    $c = New-Object System.Net.Sockets.TcpClient
    $c.Connect('127.0.0.1', $p)
    $c.ReceiveTimeout = 5000
    $s = $c.GetStream()
    Start-Sleep -Milliseconds 400
    # 清空欢迎信息
    $buf = New-Object byte[] 16384
    $deadline = (Get-Date).AddMilliseconds(600)
    while ((Get-Date) -lt $deadline) {
        if ($s.DataAvailable) { $s.Read($buf, 0, $buf.Length) | Out-Null }
        else { Start-Sleep -Milliseconds 60 }
    }
    return [pscustomobject]@{ Client = $c; Stream = $s }
}

function Send-Line($mon, [string]$cmd) {
    $bytes = [System.Text.Encoding]::ASCII.GetBytes("$cmd`n")
    $mon.Stream.Write($bytes, 0, $bytes.Length)
    $mon.Stream.Flush()
    Start-Sleep -Milliseconds 120
}

if ($Keys) {
    $mon = Open-Monitor $Port
    try { Send-Line $mon "sendkey $Keys" }
    finally { $mon.Stream.Close(); $mon.Client.Close() }
    Write-Host "sendkey $Keys"
    if ($WaitMs -gt 0) { Start-Sleep -Milliseconds $WaitMs }
}

if ($TypeText) {
    $mon = Open-Monitor $Port
    try {
        $failed = @()
        foreach ($ch in $TypeText.ToCharArray()) {
            $str = [string]$ch
            $key = $null
            if ($upperMap.ContainsKey($str)) { $key = $upperMap[$str] }
            elseif ($keyMap.ContainsKey($str)) { $key = $keyMap[$str] }
            if ($null -eq $key) { $failed += $str; continue }
            Send-Line $mon "sendkey $key"
            Start-Sleep -Milliseconds $CharDelayMs
        }
        Write-Host ("已输入 {0} 字符" -f $TypeText.Length)
        if ($failed.Count -gt 0) {
            Write-Warning ("无法映射的字符: {0}" -f (($failed | Select-Object -Unique) -join ' '))
        }
    }
    finally { $mon.Stream.Close(); $mon.Client.Close() }
}

if ($Screenshot) {
    $mon = Open-Monitor $Port
    try { Send-Line $mon ("screendump " + ($Screenshot -replace '\\', '/')) }
    finally { $mon.Stream.Close(); $mon.Client.Close() }
    Start-Sleep -Seconds 2
    if (Test-Path $Screenshot) { Write-Host "截图: $Screenshot" } else { Write-Warning "截图未生成" }
}
