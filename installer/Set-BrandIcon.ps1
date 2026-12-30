#requires -Version 7.4
# 从仓库或 HTTPS 获取 PNG / ICO，统一生成 WPF 位图和多尺寸应用图标。
param([Parameter(Mandatory)][string]$Source, [Parameter(Mandatory)][string]$Target)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$limit = 8MB
if ($Source -match '^https://') {
    $url = [uri]$Source
    if (!$url.Host -or $url.UserInfo -or $url.Fragment) { throw '图标网址请勿携带凭据或片段。' }
    $http = [Net.Http.HttpClient]::new()
    try {
        $http.MaxResponseContentBufferSize = $limit
        $http.Timeout = [timespan]::FromSeconds(30)
        $bytes = $http.GetByteArrayAsync($url).GetAwaiter().GetResult()
    } finally { $http.Dispose() }
} else {
    $root = [IO.Path]::GetFullPath("$PSScriptRoot\..\")
    if ([IO.Path]::IsPathRooted($Source)) { throw '请使用仓库相对路径。' }
    $path = [IO.Path]::GetFullPath($Source, $root)
    if (!$path.StartsWith($root,[StringComparison]::OrdinalIgnoreCase) -or
        $path -notmatch '\.(ico|png)\z' -or (Get-Item -LiteralPath $path).Length -gt $limit) {
        throw '请提供仓库内不超过 8 MB 的 PNG 或 ICO。'
    }
    $bytes = [IO.File]::ReadAllBytes($path)
}
$stream = [IO.MemoryStream]::new($bytes)
$icon = $null
$image = $null
try {
    if ($bytes.Length -gt 24 -and [BitConverter]::ToUInt32($bytes,0) -eq 0x474E5089) {
        $image = [Drawing.Image]::FromStream($stream)
    } elseif ($bytes.Length -gt 22 -and [BitConverter]::ToUInt32($bytes,0) -eq 65536) {
        $icon = [Drawing.Icon]::new($stream,256,256)
        $image = $icon.ToBitmap()
    } else { throw '未识别到 PNG 或 ICO 图标。' }
    if ($image.Width -ne $image.Height -or $image.Width -lt 16 -or $image.Width -gt 4096) {
        throw '请使用边长为 16 至 4096 像素的正方形图标。'
    }
    $sizes = 16,24,32,48,64,128,256
    $writer = [IO.BinaryWriter]::new([IO.File]::Create("$Target/Lumora.ico"))
    try {
        $writer.Write([int]65536)
        $writer.Write([uint16]$sizes.Count)
        $offset = 6 + 16 * $sizes.Count
        $frames = foreach ($size in $sizes) {
            $bitmap = [Drawing.Bitmap]::new($size,$size)
            $graphics = [Drawing.Graphics]::FromImage($bitmap)
            $png = [IO.MemoryStream]::new()
            try {
                $graphics.InterpolationMode = 'HighQualityBicubic'
                $graphics.DrawImage($image,0,0,$size,$size)
                $bitmap.Save($png,[Drawing.Imaging.ImageFormat]::Png)
                $writer.Write([byte]($size % 256))
                $writer.Write([byte]($size % 256))
                $writer.Write([uint16]0)
                $writer.Write([uint16]1)
                $writer.Write([uint16]32)
                $writer.Write([int]$png.Length)
                $writer.Write([int]$offset)
                $offset += $png.Length
                if ($size -eq 256) { [IO.File]::WriteAllBytes("$Target/Icon.png",$png.ToArray()) }
                ,$png.ToArray()
            } finally { $png.Dispose(); $graphics.Dispose(); $bitmap.Dispose() }
        }
        foreach ($frame in $frames) { $writer.Write([byte[]]$frame) }
    } finally { $writer.Dispose() }
} finally {
    if ($image) { $image.Dispose() }
    if ($icon) { $icon.Dispose() }
    $stream.Dispose()
}
