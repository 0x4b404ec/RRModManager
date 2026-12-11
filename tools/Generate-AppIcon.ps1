# 从用户提供的 icon-512.png 生成多尺寸 ICO、Web 图标和预览图。
# 不引入第三方包，只使用 Windows 自带的 System.Drawing。
param(
    [string]$Root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path,
    [string]$Source = ''
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

if ([string]::IsNullOrWhiteSpace($Source)) {
    $Source = Join-Path $Root 'docs/assets/icon-512.png'
}

if (!(Test-Path $Source)) {
    throw "找不到图标源文件: $Source"
}

$sourceImage = [System.Drawing.Image]::FromFile($Source)

function New-IconBitmap([int]$size) {
    $bitmap = [System.Drawing.Bitmap]::new($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $bitmap.SetResolution(96, 96)
    $g = [System.Drawing.Graphics]::FromImage($bitmap)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.CompositingQuality = [System.Drawing.Drawing2D.CompositingQuality]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)
    $g.DrawImage($sourceImage, 0, 0, $size, $size)
    $g.Dispose()
    return $bitmap
}

function New-IconPng([int]$size) {
    $bitmap = New-IconBitmap $size
    $stream = [System.IO.MemoryStream]::new()
    $bitmap.Save($stream, [System.Drawing.Imaging.ImageFormat]::Png)
    $bytes = $stream.ToArray()
    $stream.Dispose()
    $bitmap.Dispose()
    return $bytes
}

# 16–64px 用 32bpp DIB，避免 GDI+ 对 PNG 小帧解析不一致；128/256 用 PNG。
function New-IconBmpFrame([int]$size) {
    $bitmap = New-IconBitmap $size
    $rect = [System.Drawing.Rectangle]::new(0, 0, $size, $size)
    $data = $bitmap.LockBits($rect, [System.Drawing.Imaging.ImageLockMode]::ReadOnly, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $sourceStride = [math]::Abs($data.Stride)
    $stride = $data.Stride
    $source = [byte[]]::new($sourceStride * $size)
    [System.Runtime.InteropServices.Marshal]::Copy($data.Scan0, $source, 0, $source.Length)
    $bitmap.UnlockBits($data)

    $pixelStride = $size * 4
    $pixels = [byte[]]::new($pixelStride * $size)
    for ($y = 0; $y -lt $size; $y++) {
        $sourceRow = if ($stride -lt 0) { $y } else { $size - 1 - $y }
        [Array]::Copy($source, $sourceRow * $sourceStride, $pixels, $y * $pixelStride, $pixelStride)
    }

    $maskStride = [math]::Floor(($size + 31) / 32) * 4
    $mask = [byte[]]::new($maskStride * $size)
    for ($y = 0; $y -lt $size; $y++) {
        $sourceRow = if ($stride -lt 0) { $y } else { $size - 1 - $y }
        $maskRow = $size - 1 - $y
        for ($x = 0; $x -lt $size; $x++) {
            $alpha = $source[$sourceRow * $sourceStride + $x * 4 + 3]
            if ($alpha -lt 128) {
                $mask[$maskRow * $maskStride + [math]::Floor($x / 8)] =
                    $mask[$maskRow * $maskStride + [math]::Floor($x / 8)] -bor (1 -shl (7 - ($x % 8)))
            }
        }
    }

    $stream = [System.IO.MemoryStream]::new()
    $writer = [System.IO.BinaryWriter]::new($stream)
    $writer.Write([uint32]40)
    $writer.Write([int32]$size)
    $writer.Write([int32]($size * 2))
    $writer.Write([uint16]1)
    $writer.Write([uint16]32)
    $writer.Write([uint32]0)
    $writer.Write([uint32]$pixels.Length)
    $writer.Write([int32]0)
    $writer.Write([int32]0)
    $writer.Write([uint32]0)
    $writer.Write([uint32]0)
    $writer.Write([byte[]]$pixels, 0, $pixels.Length)
    $writer.Write([byte[]]$mask, 0, $mask.Length)
    $writer.Flush()
    $bytes = $stream.ToArray()
    $writer.Dispose()
    $stream.Dispose()
    $bitmap.Dispose()
    return $bytes
}

function Save-Ico([string]$path, [int[]]$sizes) {
    $frames = foreach ($size in $sizes) {
        $bytes = if ($size -le 64) { New-IconBmpFrame $size } else { New-IconPng $size }
        [PSCustomObject]@{ Size = $size; Bytes = $bytes }
    }

    $directory = Split-Path -Parent $path
    New-Item -ItemType Directory -Force $directory | Out-Null

    $stream = [System.IO.MemoryStream]::new()
    $writer = [System.IO.BinaryWriter]::new($stream)
    $writer.Write([uint16]0)
    $writer.Write([uint16]1)
    $writer.Write([uint16]$frames.Count)

    $offset = 6 + 16 * $frames.Count
    foreach ($frame in $frames) {
        $dimension = if ($frame.Size -ge 256) { 0 } else { $frame.Size }
        $writer.Write([byte]$dimension)
        $writer.Write([byte]$dimension)
        $writer.Write([byte]0)
        $writer.Write([byte]0)
        $writer.Write([uint16]1)
        $writer.Write([uint16]32)
        $writer.Write([uint32]$frame.Bytes.Length)
        $writer.Write([uint32]$offset)
        $offset += $frame.Bytes.Length
    }

    foreach ($frame in $frames) {
        $writer.Write([byte[]]$frame.Bytes, 0, $frame.Bytes.Length)
    }

    $writer.Flush()
    [System.IO.File]::WriteAllBytes($path, $stream.ToArray())
    $writer.Dispose()
    $stream.Dispose()
}

$iconSizes = @(16, 24, 32, 48, 64, 128, 256)
$appIcon = Join-Path $Root 'src/RRModManager.App/Assets/RRModManager.ico'
$webDir = Join-Path $Root 'web/public'
$docsDir = Join-Path $Root 'docs/assets'
New-Item -ItemType Directory -Force $webDir, $docsDir | Out-Null

Save-Ico $appIcon $iconSizes
Copy-Item $appIcon (Join-Path $webDir 'favicon.ico') -Force

[System.IO.File]::WriteAllBytes(
    (Join-Path $webDir 'rrmark.png'),
    (New-IconPng 128))
[System.IO.File]::WriteAllBytes(
    (Join-Path $docsDir 'rrmodmanager-512.png'),
    (New-IconPng 512))

$sourceImage.Dispose()
Write-Host "icon: $appIcon"
Write-Host "web mark: $(Join-Path $webDir 'rrmark.png')"
Write-Host "preview: $(Join-Path $docsDir 'rrmodmanager-512.png')"
