Add-Type -AssemblyName System.Drawing

$outDir = 'D:\Github\Curtain\CurtainConsole\Assets'
New-Item -ItemType Directory -Path $outDir -Force | Out-Null

function New-Frame([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap($size, $size)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.Clear([System.Drawing.Color]::Transparent)
    $s = $size / 256.0

    $bg = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255,14,18,24))
    $rad = [int](56 * $s)
    $gp = New-Object System.Drawing.Drawing2D.GraphicsPath
    $gp.AddArc(0, 0, $rad, $rad, 180, 90)
    $gp.AddArc($size - $rad, 0, $rad, $rad, 270, 90)
    $gp.AddArc($size - $rad, $size - $rad, $rad, $rad, 0, 90)
    $gp.AddArc(0, $size - $rad, $rad, $rad, 90, 90)
    $gp.CloseFigure()
    $g.FillPath($bg, $gp)

    $rod = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255,92,114,138))
    $g.FillRectangle($rod, [int](36*$s), [int](52*$s), [int](184*$s), [int](12*$s))

    $blue = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255,86,134,246))
    $g.FillRectangle($blue, [int](40*$s), [int](72*$s), [int](78*$s), [int](140*$s))
    $g.FillRectangle($blue, [int](138*$s), [int](72*$s), [int](78*$s), [int](140*$s))
    $blue.Dispose()

    $gap = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255,210,225,245))
    $g.FillRectangle($gap, [int](122*$s), [int](72*$s), [int](12*$s), [int](140*$s))
    $g.Dispose()
    return $bmp
}

$sizes = @(256,128,64,48,32,16)
$frames = @()
foreach ($sz in $sizes) {
    $bmp = New-Frame $sz
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $frames += ,@($sz, $ms.ToArray())
    $ms.Dispose()
    $bmp.Dispose()
}

$icoPath = Join-Path $outDir 'curtain.ico'
$fs = [System.IO.File]::Create($icoPath)
$bw = New-Object System.IO.BinaryWriter($fs)
$bw.Write([UInt16]0)
$bw.Write([UInt16]1)
$bw.Write([UInt16]$frames.Count)

$offset = 6 + 16 * $frames.Count
foreach ($f in $frames) {
    $sz = [int]$f[0]
    $data = $f[1]
    $dim = 0
    if ($sz -lt 256) { $dim = $sz }
    $bw.Write([Byte]$dim)
    $bw.Write([Byte]$dim)
    $bw.Write([Byte]0)
    $bw.Write([Byte]0)
    $bw.Write([UInt16]1)
    $bw.Write([UInt16]32)
    $bw.Write([UInt32]$data.Length)
    $bw.Write([UInt32]$offset)
    $offset = $offset + $data.Length
}
foreach ($f in $frames) { $bw.Write($f[1]) }
$bw.Flush()
$bw.Close()
$fs.Close()

Write-Output ('ico ' + (Get-Item $icoPath).Length + ' bytes')
$bmp = New-Frame 256
$bmp.Save((Join-Path $outDir 'curtain-256.png'), [System.Drawing.Imaging.ImageFormat]::Png)
$bmp.Dispose()
Write-Output 'png ok'