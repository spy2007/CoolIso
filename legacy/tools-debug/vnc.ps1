# 极简 VNC 客户端：连接 VMware 的 VNC 端口，发送键鼠事件并抓帧。
#
# 为什么用 VNC 而不是合成鼠标事件：
#   VMware 的 MKS 窗口对 SendInput/mouse_event 的响应不稳定（实测点击无效），
#   而 VNC 是 VMware 官方支持的远程通道，键鼠事件能被客户机可靠接收。
#
# 只实现需要的部分：RFB 3.8 握手（无认证）+ PointerEvent + KeyEvent + FramebufferUpdateRequest。

param(
    [string]$HostName = '127.0.0.1',
    [int]$Port = 5901,
    [ValidateSet('click', 'key', 'capture', 'move')]
    [string]$Action = 'capture',
    [int]$X = 0,
    [int]$Y = 0,
    [int]$Key = 0,          # X11 keysym
    [string]$OutFile,
    [string]$Password = "test1234"
)

$ErrorActionPreference = 'Stop'

function Connect-Vnc {
    param([string]$H, [int]$P)
    $c = New-Object System.Net.Sockets.TcpClient
    $c.Connect($H, $P)
    $c.ReceiveTimeout = 15000
    $s = $c.GetStream()
    # 读服务器版本
    $buf = New-Object byte[] 12
    Read-Exact $s $buf 12
    $ver = [System.Text.Encoding]::ASCII.GetString($buf)
    Write-Verbose "服务器版本: $ver"
    # 回 3.8
    $reply = [System.Text.Encoding]::ASCII.GetBytes("RFB 003.008`n")
    $s.Write($reply, 0, $reply.Length); $s.Flush()

    # 安全类型
    $n = New-Object byte[] 1
    Read-Exact $s $n 1
    $count = [int]$n[0]
    $types = New-Object byte[] $count
    Read-Exact $s $types $count
    Write-Verbose ("安全类型: " + (($types | ForEach-Object { $_.ToString() }) -join ','))

    if ($types -contains 1) {
        $sel = [byte[]]@(1)
        $s.Write($sel, 0, 1); $s.Flush()
        $code = [BitConverter]::ToUInt32((Read-ExactBytes $s 4),0)
        if ($code -ne 0) { throw "认证失败: $code" }
        return
    } elseif ($types -contains 2) {
        # VNC 认证：DES 挑战-应答
        $sel = [byte[]]@(2)
        $s.Write($sel, 0, 1); $s.Flush()

        $challenge = New-Object byte[] 16
        Read-Exact $s $challenge 16

        # 密钥：密码按 bit-reverse，取 8 字节，不足补 0
        $key = New-Object byte[] 8
        $pw = [System.Text.Encoding]::ASCII.GetBytes($Password)
        for ($i = 0; $i -lt 8; $i++) {
            $c = if ($i -lt $pw.Length) { $pw[$i] } else { 0 }
            $rev = 0
            for ($b = 0; $b -lt 8; $b++) {
                if (($c -band (1 -shl $b)) -ne 0) { $rev = $rev -bor (1 -shl (7 - $b)) }
            }
            $key[$i] = [byte]$rev
        }
        $response = Invoke-DesEcb $key $challenge
        $s.Write($response, 0, 16); $s.Flush()
    } else {
        throw "服务器不支持 None/VNC 认证（类型: $(($types | ForEach-Object { $_.ToString() }) -join ',')）"
    }

    # SecurityResult（VNC 认证分支）
    $res = New-Object byte[] 4
    Read-Exact $s $res 4
    $code = [BitConverter]::ToUInt32($res, 0)
    if ($code -ne 0) { throw "认证失败（密码错误）: $code" }

    # ClientInit: shared=1
    $s.Write([byte[]]@(1), 0, 1); $s.Flush()

    # ServerInit: width(2) height(2) pixelformat(16) namelen(4) name
    $si = New-Object byte[] 24
    Read-Exact $s $si 24
    $w = [BitConverter]::ToUInt16($si, 0)
    $h = [BitConverter]::ToUInt16($si, 2)
    $pf = $si[4..19]
    $nameLen = [BitConverter]::ToUInt32($si, 20)
    $name = New-Object byte[] $nameLen
    if ($nameLen -gt 0) { Read-Exact $s $name $nameLen }

    return [pscustomobject]@{
        Client = $c; Stream = $s
        Width = $w; Height = $h
        PixelFormat = $pf
        Name = [System.Text.Encoding]::ASCII.GetString($name)
    }
}

function Read-ExactBytes($stream, $count) {
    $buf = New-Object byte[] $count
    Read-Exact $stream $buf $count
    return $buf
}

# VNC 认证用的单块 DES-ECB 加密
function Invoke-DesEcb([byte[]]$key, [byte[]]$data) {
    $des = [System.Security.Cryptography.DES]::Create()
    try {
        $des.Mode = [System.Security.Cryptography.CipherMode]::ECB
        $des.Padding = [System.Security.Cryptography.PaddingMode]::None
        $des.Key = $key
        $enc = $des.CreateEncryptor()
        return $enc.TransformFinalBlock($data, 0, $data.Length)
    } finally {
        $des.Dispose()
    }
}
function Read-Exact($stream, $buf, $count) {
    $read = 0
    while ($read -lt $count) {
        $n = $stream.Read($buf, $read, $count - $read)
        if ($n -le 0) { throw "连接关闭（已读 $read / $count）" }
        $read += $n
    }
}

function Send-Pointer($s, [int]$x, [int]$y, [int]$mask) {
    # PointerEvent: msg-type(1)=5, button-mask(1), x(2), y(2)
    $msg = New-Object byte[] 6
    $msg[0] = 5
    $msg[1] = [byte]$mask
    $msg[2] = [byte]($x -band 0xFF); $msg[3] = [byte](($x -shr 8) -band 0xFF)
    $msg[4] = [byte]($y -band 0xFF); $msg[5] = [byte](($y -shr 8) -band 0xFF)
    $s.Write($msg, 0, 6); $s.Flush()
}

function Send-Key($s, [int]$keysym, [bool]$down) {
    # KeyEvent: msg-type(1)=4, down-flag(1), padding(2), key(4)
    $msg = New-Object byte[] 8
    $msg[0] = 4
    $msg[1] = if ($down) { [byte]1 } else { [byte]0 }
    $b = [BitConverter]::GetBytes([uint32]$keysym)
    [Array]::Copy($b, 0, $msg, 4, 4)
    $s.Write($msg, 0, 8); $s.Flush()
}

function Request-Framebuffer($s, [int]$w, [int]$h, [bool]$incremental) {
    # FramebufferUpdateRequest: msg-type(1)=3, incremental(1), x(2), y(2), w(2), h(2)
    $msg = New-Object byte[] 10
    $msg[0] = 3
    $msg[1] = if ($incremental) { [byte]1 } else { [byte]0 }
    $msg[2] = 0; $msg[3] = 0
    $msg[4] = 0; $msg[5] = 0
    $msg[6] = [byte]($w -band 0xFF); $msg[7] = [byte](($w -shr 8) -band 0xFF)
    $msg[8] = [byte]($h -band 0xFF); $msg[9] = [byte](($h -shr 8) -band 0xFF)
    $s.Write($msg, 0, 10); $s.Flush()
}

# ───────────────────────── main ─────────────────────────

$v = Connect-Vnc $HostName $Port
Write-Host "已连接 VNC: $($v.Name)  $($v.Width)x$($v.Height)"

try {
    switch ($Action) {
        'move' {
            Send-Pointer $v.Stream $X $Y 0
            Write-Host "已移动鼠标到 ($X,$Y)"
        }
        'click' {
            Send-Pointer $v.Stream $X $Y 0
            Start-Sleep -Milliseconds 100
            Send-Pointer $v.Stream $X $Y 1     # 左键按下
            Start-Sleep -Milliseconds 120
            Send-Pointer $v.Stream $X $Y 0     # 松开
            Write-Host "已点击 ($X,$Y)"
        }
        'key' {
            Send-Key $v.Stream $Key $true
            Start-Sleep -Milliseconds 100
            Send-Key $v.Stream $Key $false
            Write-Host ("已发送键 0x{0:X}" -f $Key)
        }
        'capture' {
            if (-not $OutFile) { throw "capture 需要 -OutFile" }
            Request-Framebuffer $v.Stream $v.Width $v.Height $false
            # 读 ServerMessage: 等 FramebufferUpdate(0)
            while ($true) {
                $mt = New-Object byte[] 1
                Read-Exact $v.Stream $mt 1
                $t = [int]$mt[0]
                if ($t -eq 0) { break }
                elseif ($t -eq 1) {   # SetColourMapEntries
                    $hdr = New-Object byte[] 5; Read-Exact $v.Stream $hdr 5
                    $ncol = [BitConverter]::ToUInt16($hdr, 3)
                    $skip = New-Object byte[] ($ncol * 6); Read-Exact $v.Stream $skip ($ncol*6)
                }
                elseif ($t -eq 2) {   # Bell
                }
                elseif ($t -eq 3) {   # ServerCutText
                    $hdr = New-Object byte[] 7; Read-Exact $v.Stream $hdr 7
                    $len = [BitConverter]::ToUInt32($hdr, 3)
                    $skip = New-Object byte[] $len; Read-Exact $v.Stream $skip $len
                }
                else { throw "未知服务器消息类型 $t" }
            }
            # FramebufferUpdate: padding(1) nrects(2)
            $fu = New-Object byte[] 3
            Read-Exact $v.Stream $fu 3
            $nrect = [BitConverter]::ToUInt16($fu, 1)
            Write-Host "收到 $nrect 个矩形"

            # 建立画布：VT100 用 32bpp，按 pixelFormat 的 bpp 解析
            $bpp = [int]$v.PixelFormat[0] / 8
            $depth = [int]$v.PixelFormat[1]
            $bigEndian = [int]$v.PixelFormat[2] -ne 0
            $trueColour = [int]$v.PixelFormat[3] -ne 0
            $rmax = [BitConverter]::ToUInt16($v.PixelFormat, 4)
            $gmax = [BitConverter]::ToUInt16($v.PixelFormat, 6)
            $bmax = [BitConverter]::ToUInt16($v.PixelFormat, 8)
            $rshift = [int]$v.PixelFormat[10]
            $gshift = [int]$v.PixelFormat[11]
            $bshift = [int]$v.PixelFormat[12]
            Write-Host "像素: bpp=$bpp depth=$depth trueColour=$trueColour rmax=$rmax rshift=$rshift"

            Add-Type -AssemblyName System.Drawing
            $bmp = New-Object System.Drawing.Bitmap $v.Width, $v.Height

            for ($i = 0; $i -lt $nrect; $i++) {
                $rh = New-Object byte[] 12
                Read-Exact $v.Stream $rh 12
                $rx = [BitConverter]::ToUInt16($rh, 0)
                $ry = [BitConverter]::ToUInt16($rh, 2)
                $rw = [BitConverter]::ToUInt16($rh, 4)
                $rhh = [BitConverter]::ToUInt16($rh, 6)
                $enc = [int][BitConverter]::ToInt32($rh, 8)

                if ($enc -eq 0) {   # Raw
                    $len = $rw * $rhh * $bpp
                    $data = New-Object byte[] $len
                    Read-Exact $v.Stream $data $len
                    $idx = 0
                    for ($py = 0; $py -lt $rhh; $py++) {
                        for ($px = 0; $px -lt $rw; $px++) {
                            if ($bpp -eq 4) {
                                if ($bigEndian) {
                                    $val = ([int]$data[$idx] -shl 24) -bor ([int]$data[$idx+1] -shl 16) -bor ([int]$data[$idx+2] -shl 8) -bor [int]$data[$idx+3]
                                } else {
                                    $val = ([int]$data[$idx+3] -shl 24) -bor ([int]$data[$idx+2] -shl 16) -bor ([int]$data[$idx+1] -shl 8) -bor [int]$data[$idx]
                                }
                            } elseif ($bpp -eq 2) {
                                $val = [int]$data[$idx] -bor ([int]$data[$idx+1] -shl 8)
                            } else {
                                $val = [int]$data[$idx]
                            }
                            $idx += $bpp
                            $r = (($val -shr $rshift) -band $rmax) * 255 / [Math]::Max(1,$rmax)
                            $g = (($val -shr $gshift) -band $gmax) * 255 / [Math]::Max(1,$gmax)
                            $b = (($val -shr $bshift) -band $bmax) * 255 / [Math]::Max(1,$bmax)
                            $bmp.SetPixel($rx+$px, $ry+$py, [System.Drawing.Color]::FromArgb([int]$r,[int]$g,[int]$b))
                        }
                    }
                } elseif ($enc -eq 1) {   # CopyRect
                    $cr = New-Object byte[] 4; Read-Exact $v.Stream $cr 4
                    $sx = [BitConverter]::ToUInt16($cr, 0); $sy = [BitConverter]::ToUInt16($cr, 2)
                    for ($py=0;$py -lt $rhh;$py++){ for($px=0;$px -lt $rw;$px++){
                        $bmp.SetPixel($rx+$px,$ry+$py,$bmp.GetPixel($sx+$px,$sy+$py))
                    }}
                } else {
                    # 其他编码（Hextile 等）跳过不了，直接放弃
                    throw "不支持的编码 $enc，请改用其他方式"
                }
                Write-Host ("  矩形 {0}: ({1},{2}) {3}x{4} enc={5}" -f $i,$rx,$ry,$rw,$rhh,$enc)
            }
            $bmp.Save($OutFile, [System.Drawing.Imaging.ImageFormat]::Png)
            $bmp.Dispose()
            Write-Host "已保存: $OutFile"
        }
    }
}
finally {
    $v.Stream.Close()
    $v.Client.Close()
}
