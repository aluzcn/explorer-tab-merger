# 生成程序图标 assets\app.ico（多尺寸）与预览图 assets\icon-preview.png
# 用法： powershell -ExecutionPolicy Bypass -File .\build\make-icon.ps1
#
# 图形：深蓝圆角底 + 三张层叠的白色标签卡（"标签合并"的隐喻），纯矢量绘制，
# 不依赖任何外部素材。

$ErrorActionPreference = 'Stop'
$build = Split-Path -Parent $MyInvocation.MyCommand.Path
$root  = Split-Path -Parent $build
$assets = Join-Path $root 'assets'
New-Item -ItemType Directory -Path $assets -Force | Out-Null

Add-Type -AssemblyName System.Drawing

$S = 1024
$master = [System.Drawing.Bitmap]::new($S, $S, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
$g = [System.Drawing.Graphics]::FromImage($master)
$g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
$g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
$g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
$g.Clear([System.Drawing.Color]::Transparent)

function New-RoundedPath([float]$x, [float]$y, [float]$w, [float]$h, [float]$r) {
    $p = [System.Drawing.Drawing2D.GraphicsPath]::new()
    $d = $r * 2
    $p.AddArc($x, $y, $d, $d, 180, 90)
    $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $p.CloseFigure()
    return $p
}

# 1) 底板：圆角方形 + 上下渐变（中等亮度蓝，不用暗色）
$base = New-RoundedPath 0 0 $S $S 232
$brush = [System.Drawing.Drawing2D.LinearGradientBrush]::new([System.Drawing.Point]::new(0,0), [System.Drawing.Point]::new(0,$S), [System.Drawing.Color]::FromArgb(255, 74, 138, 246), [System.Drawing.Color]::FromArgb(255, 31, 78, 190))
$g.FillPath($brush, $base)
$brush.Dispose()

# 2) 三张层叠标签卡：后面的半透明，最前面的纯白
$cards = @(
    @{ X = 100; Y = 505; W = 500; H = 360; A = 70  },
    @{ X = 180; Y = 415; W = 520; H = 380; A = 130 },
    @{ X = 270; Y = 315; W = 540; H = 400; A = 255 }
)
foreach ($c in $cards) {
    $p = New-RoundedPath $c.X $c.Y $c.W $c.H 54
    $b = [System.Drawing.SolidBrush]::new([System.Drawing.Color]::FromArgb($c.A, 255, 255, 255))
    $g.FillPath($b, $p)
    $b.Dispose(); $p.Dispose()
}

# 3) 最前面那张卡上画一个小的蓝色"标签头"，缩小后还能看出是标签页
$tagBar = New-RoundedPath 322 365 300 62 31
$tb = [System.Drawing.SolidBrush]::new([System.Drawing.Color]::FromArgb(255, 47, 111, 235))
$g.FillPath($tb, $tagBar)
$tb.Dispose(); $tagBar.Dispose()

$g.Dispose()

# 4) 导出 512 预览图
$preview = [System.Drawing.Bitmap]::new(512, 512)
$pg = [System.Drawing.Graphics]::FromImage($preview)
$pg.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
$pg.DrawImage($master, 0, 0, 512, 512)
$pg.Dispose()
$pvPath = Join-Path $assets 'icon-preview.png'
$preview.Save($pvPath, [System.Drawing.Imaging.ImageFormat]::Png)
$preview.Dispose()

# 5) 逐尺寸缩放，手写 ICO（PNG 压缩条目，Vista 及以上支持）
$sizes = 256, 128, 64, 48, 32, 24, 16
$pngs = @()
foreach ($s in $sizes) {
    $bm = [System.Drawing.Bitmap]::new($s, $s)
    $gg = [System.Drawing.Graphics]::FromImage($bm)
    $gg.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $gg.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $gg.Clear([System.Drawing.Color]::Transparent)
    $gg.DrawImage($master, 0, 0, $s, $s)
    $gg.Dispose()
    $ms = [System.IO.MemoryStream]::new()
    $bm.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $pngs += ,@($s, $ms.ToArray())
    $ms.Dispose(); $bm.Dispose()
}
$master.Dispose()

$icoPath = Join-Path $assets 'app.ico'
$fs = [System.IO.File]::Create($icoPath)
$bw = [System.IO.BinaryWriter]::new($fs)
$bw.Write([UInt16]0)                 # reserved
$bw.Write([UInt16]1)                 # type = icon
$bw.Write([UInt16]$pngs.Count)       # count
$offset = 6 + 16 * $pngs.Count
foreach ($e in $pngs) {
    $sz = $e[0]; $data = $e[1]
    $dim = if ($sz -ge 256) { 0 } else { $sz }
    $bw.Write([Byte]$dim); $bw.Write([Byte]$dim)
    $bw.Write([Byte]0); $bw.Write([Byte]0)
    $bw.Write([UInt16]1); $bw.Write([UInt16]32)
    $bw.Write([UInt32]$data.Length)
    $bw.Write([UInt32]$offset)
    $offset += $data.Length
}
foreach ($e in $pngs) { $bw.Write($e[1]) }
$bw.Flush(); $bw.Dispose(); $fs.Dispose()

Write-Host ("OK -> " + $icoPath + "  (" + (Get-Item $icoPath).Length + " bytes, sizes: " + (($sizes) -join '/') + ")")
Write-Host ("preview -> " + $pvPath)

