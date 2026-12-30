#requires -Version 7.4
# Build.ps1 签名通过后调用。只收录白名单中的文件，签名参数、临时脚本和插画不会进入压缩包。
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Stage,
    [Parameter(Mandatory)][ValidatePattern('^Lumora-Windows-\d+\.\d+\.\d+-win-x64$')][string]$Name,
    [Parameter(Mandatory)][string[]]$Expected,
    [Parameter(Mandatory)][AllowEmptyString()][string[]]$PortableGuide,
    [Parameter(Mandatory)][string]$Destination
)
$ErrorActionPreference = 'Stop'
$portable = Join-Path $Stage "portable/$Name"
$null = [IO.Directory]::CreateDirectory("$portable/licenses")
foreach ($file in $Expected) {
    if ($file -eq '使用说明.txt') {
        Set-Content -LiteralPath "$portable/$file" -Value $PortableGuide -Encoding utf8BOM
    } else {
        [IO.File]::Copy("$Stage/$file","$portable/$file")
    }
}

# 在目标卷创建独立目录。只有包、文件清单和校验值全部通过才将目录整体改名，不覆盖已有发布。
$pending = "$Destination.partial-$([guid]::NewGuid().ToString('N'))"
$null = [IO.Directory]::CreateDirectory($pending)
$setup = "$Name-Setup.exe"
[IO.File]::Copy("$Stage/$setup","$pending/$setup")
if ((Get-FileHash -LiteralPath "$Stage/$setup").Hash -ne (Get-FileHash -LiteralPath "$pending/$setup").Hash) {
    throw '安装包复制后摘要不一致。'
}
$archive = "$pending/$Name.zip"
[IO.Compression.ZipFile]::CreateFromDirectory($portable,$archive,'Optimal',$true)
$zip = [IO.Compression.ZipFile]::OpenRead($archive)
try {
    if ($zip.Entries.Count -ne $Expected.Count -or
        (Compare-Object @($Expected | ForEach-Object { "$Name/$_" }) $zip.Entries.FullName -CaseSensitive)) {
        throw '签名便携包的文件清单与预期不符。'
    }
    foreach ($file in $Expected) {
        $source = if ($file -eq '使用说明.txt') { "$portable/$file" } else { "$Stage/$file" }
        $content = $zip.GetEntry("$Name/$file").Open()
        try {
            if ((Get-FileHash -InputStream $content).Hash -ne (Get-FileHash -LiteralPath $source).Hash) {
                throw "签名便携包与暂存文件不一致 $file"
            }
        } finally { $content.Dispose() }
    }
} finally { $zip.Dispose() }
foreach ($package in $setup,"$Name.zip") {
    $digest = (Get-FileHash -LiteralPath "$pending/$package").Hash.ToLowerInvariant()
    Set-Content -LiteralPath "$pending/$package.sha256" -Value "$digest  $package" -Encoding ascii
    Write-Output "SHA-256 $digest  $package"
}
[IO.Directory]::Move($pending,$Destination)
