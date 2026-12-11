# 生成 RRModManager 矢量字标（启动页 + Web 共用）。
# 用 Windows 自带字体取字形轮廓，再输出 SVG 路径，不依赖运行时字体。
param(
    [string]$Root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$text = 'RR MOD MANAGER'
$font = $null
foreach ($name in @('Bahnschrift SemiBold', 'Segoe UI Black', 'Arial Black')) {
    try {
        $font = [System.Drawing.FontFamily]::new($name)
        break
    }
    catch {
    }
}

if ($null -eq $font) {
    throw '找不到可用字体'
}

$path = [System.Drawing.Drawing2D.GraphicsPath]::new()
$format = [System.Drawing.StringFormat]::new()
$format.Alignment = [System.Drawing.StringAlignment]::Near
$format.LineAlignment = [System.Drawing.StringAlignment]::Near
$format.FormatFlags = [System.Drawing.StringFormatFlags]::NoWrap -bor [System.Drawing.StringFormatFlags]::NoClip
$path.AddString($text, $font, [System.Drawing.FontStyle]::Regular, 100, [System.Drawing.PointF]::new(0, 0), $format)

$bounds = $path.GetBounds()
$padding = 12
$width = [math]::Ceiling($bounds.Width) + $padding * 2
$height = [math]::Ceiling($bounds.Height) + $padding * 2

$points = $path.PathPoints
$types = $path.PathTypes
$builder = [System.Text.StringBuilder]::new()
$index = 0
while ($index -lt $points.Length) {
    $type = $types[$index]
    $kind = $type -band 0x07
    $x = [math]::Round($points[$index].X - $bounds.X + $padding, 2)
    $y = [math]::Round($points[$index].Y - $bounds.Y + $padding, 2)

    if ($kind -eq 0) {
        [void]$builder.Append("M$x $y ")
    }
    elseif ($kind -eq 1) {
        [void]$builder.Append("L$x $y ")
    }
    elseif ($kind -eq 3) {
        $x1 = [math]::Round($points[$index + 1].X - $bounds.X + $padding, 2)
        $y1 = [math]::Round($points[$index + 1].Y - $bounds.Y + $padding, 2)
        $x2 = [math]::Round($points[$index + 2].X - $bounds.X + $padding, 2)
        $y2 = [math]::Round($points[$index + 2].Y - $bounds.Y + $padding, 2)
        [void]$builder.Append("C$x $y $x1 $y1 $x2 $y2 ")
        $index += 2
    }

    if (($type -band 0x80) -ne 0) {
        [void]$builder.Append('Z ')
    }

    $index++
}

$svg = @"
<svg xmlns="http://www.w3.org/2000/svg" width="$width" height="$height" viewBox="0 0 $width $height" role="img" aria-label="RRModManager">
  <path d="$($builder.ToString().Trim())" fill="#F4F1EA"/>
</svg>
"@

$webDir = Join-Path $Root 'web/public'
$assetDir = Join-Path $Root 'src/RRModManager.App/Assets'
$docsDir = Join-Path $Root 'docs/assets'
New-Item -ItemType Directory -Force $webDir, $assetDir, $docsDir | Out-Null
[System.IO.File]::WriteAllText((Join-Path $webDir 'rrm-wordmark.svg'), $svg, [System.Text.UTF8Encoding]::new($false))
[System.IO.File]::WriteAllText(
    (Join-Path $webDir 'rrm-wordmark-dark.svg'),
    $svg.Replace('#F4F1EA', '#1A1A1D'),
    [System.Text.UTF8Encoding]::new($false))

function Save-WordmarkPng([string]$color, [string]$outputPath) {
    $scale = 6.0
    $bitmapWidth = [int][math]::Ceiling($width * $scale)
    $bitmapHeight = [int][math]::Ceiling($height * $scale)
    $bitmap = [System.Drawing.Bitmap]::new($bitmapWidth, $bitmapHeight, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bitmap)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)
    $g.ScaleTransform($scale, $scale)
    $g.TranslateTransform([float](-$bounds.X + $padding), [float](-$bounds.Y + $padding))
    $brush = [System.Drawing.SolidBrush]::new([System.Drawing.ColorTranslator]::FromHtml($color))
    $g.FillPath($brush, $path)
    $brush.Dispose()
    $g.Dispose()
    $bitmap.Save($outputPath, [System.Drawing.Imaging.ImageFormat]::Png)
    $bitmap.Dispose()
}

Save-WordmarkPng '#F4F1EA' (Join-Path $assetDir 'splash-wordmark.png')
Save-WordmarkPng '#1A1A1D' (Join-Path $assetDir 'splash-wordmark-dark.png')
Save-WordmarkPng '#F4F1EA' (Join-Path $docsDir 'rrmodmanager-wordmark.png')
Save-WordmarkPng '#1A1A1D' (Join-Path $docsDir 'rrmodmanager-wordmark-dark.png')

$path.Dispose()
$format.Dispose()
$font.Dispose()

Write-Host "wordmark: $(Join-Path $webDir 'rrm-wordmark.svg')"
Write-Host "splash png: $(Join-Path $assetDir 'splash-wordmark.png')"
Write-Host "splash dark png: $(Join-Path $assetDir 'splash-wordmark-dark.png')"
