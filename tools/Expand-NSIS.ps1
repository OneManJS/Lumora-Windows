#requires -Version 7.4
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$archive = Join-Path $PSScriptRoot 'nsis-3.13.zip'
$expected = 'ba63dffc4410ee89193e1cb5a41989991bd77c61068da17e3156d136b7b0b3d8'
if (!(Test-Path -LiteralPath $archive -PathType Leaf)) {
    throw '缺少 tools/nsis-3.13.zip，请检查仓库是否检出完整。'
}

# 在同一只读句柄上完成校验与解压，避免使用旧目录中残留的插件。
$stream = [IO.File]::OpenRead($archive)
try {
    $actual = (Get-FileHash -InputStream $stream -Algorithm SHA256).Hash
    if ($actual -ne $expected) {
        throw "NSIS 3.13 归档 SHA-256 不符，预期 $expected，实际 $actual。"
    }
    $stream.Position = 0
    $target = Join-Path $PSScriptRoot "../.temp/nsis-$([guid]::NewGuid().ToString('N'))"
    [IO.Compression.ZipFile]::ExtractToDirectory($stream, $target)
} finally { $stream.Dispose() }

$compiler = (Resolve-Path -LiteralPath "$target/nsis-3.13/Bin/makensis.exe").Path
$version = & $compiler /VERSION
if ($LASTEXITCODE -ne 0 -or $version -ne 'v3.13') {
    throw "NSIS 编译器版本检查失败，预期 v3.13，实际 $version，退出码 $LASTEXITCODE。"
}
Write-Host "已校验 NSIS $version，SHA-256 $actual"
return $compiler
