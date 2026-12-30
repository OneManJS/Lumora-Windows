#requires -Version 7.0
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$project = Join-Path $PSScriptRoot 'Lumora.Windows/Lumora.Windows.csproj'
$version = ([xml](Get-Content -LiteralPath $project -Raw)).Project.PropertyGroup.Version
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw '未能识别 Windows 客户端的发行版本。' }
$name = "Lumora-Windows-$version-win-x64"
$output = Join-Path $root 'output'
$release = Join-Path $output $name
$notices = Join-Path $release 'licenses'
$archive = Join-Path $output "$name.zip"
$files = [System.Collections.Generic.List[string]]::new()
$files.Add('Lumora.exe')
$files.Add('libmpv-2.dll')

# 发布自包含桌面运行时，播放器保持为可替换的独立动态库。
$arguments = @(
    'publish', $project, '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true',
    '-p:RestoreLockedMode=true', '-p:PublishSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true',
    '-p:EnableSingleFileAnalyzer=false', '-p:DebugType=None', '-p:DebugSymbols=false', '-o', $release
)
& dotnet @arguments
if ($LASTEXITCODE -ne 0) { throw 'Windows 客户端构建失败，请检查 .NET 10 SDK 和 NuGet 源。' }
if ((Get-FileHash -LiteralPath (Join-Path $release 'libmpv-2.dll')).Hash -ne '38ACD030006062830D792A958C5F2ADC293FA965996797980EC73D9610C309F4') {
    throw '播放内核与锁定的 x64 版本不一致。'
}

# 已安装的运行时包可能不会出现在 NuGet 的 downloadDependencies，直接查询 MSBuild 解析结果。
$query = @(
    'msbuild', $project, '-nologo', '-verbosity:quiet', '-target:ResolveFrameworkReferences',
    '-p:Configuration=Release', '-p:RuntimeIdentifier=win-x64', '-p:SelfContained=true',
    '-p:PublishSingleFile=true', '-p:EnableSingleFileAnalyzer=false',
    '-getProperty:PkgQRCoder,MSBuildSDKsPath,NETCoreSdkVersion', '-getItem:ResolvedRuntimePack'
)
$json = & dotnet @query
if ($LASTEXITCODE -ne 0) { throw '未能解析自包含发行所用的运行时包。' }
$resolved = ($json -join [Environment]::NewLine) | ConvertFrom-Json
$packs = @($resolved.Items.ResolvedRuntimePack | Where-Object RuntimeIdentifier -EQ 'win-x64')
foreach ($framework in 'Microsoft.NETCore.App', 'Microsoft.WindowsDesktop.App', 'Microsoft.AspNetCore.App') {
    if ($framework -notin $packs.FrameworkName) { throw "缺少 $framework 的 x64 运行时包信息。" }
}

New-Item -Path $notices -ItemType Directory -Force | Out-Null
function Copy-LumoraNotice([string]$Source, [string]$Entry) {
    if (!(Test-Path -LiteralPath $Source -PathType Leaf) -or (Get-Item -LiteralPath $Source).Length -eq 0) {
        throw "授权文件不存在或为空 $Entry"
    }
    Copy-Item -LiteralPath $Source -Destination (Join-Path $notices $Entry) -Force
    $files.Add("licenses/$Entry")
}
foreach ($entry in '第三方组件.txt', 'mpv-Copyright.txt', 'mpv-LICENSE.GPL.txt', 'mpv-LICENSE.LGPL.txt') {
    Copy-LumoraNotice (Join-Path $PSScriptRoot "licenses/$entry") $entry
}
$qrLicense = Join-Path $resolved.Properties.PkgQRCoder 'LICENSE.txt'
$localLicense = Join-Path $PSScriptRoot 'licenses/QRCoder-LICENSE.txt'
if ((Get-Content -LiteralPath $qrLicense -Raw).Replace("`r`n", "`n") -cne
    (Get-Content -LiteralPath $localLicense -Raw).Replace("`r`n", "`n")) {
    throw 'QRCoder 许可证与已还原的 NuGet 包不一致，请检查组件版本和授权说明。'
}
Copy-LumoraNotice $qrLicense 'QRCoder-LICENSE.txt'
$versions = @(".NET SDK $($resolved.Properties.NETCoreSdkVersion)")
foreach ($pack in $packs) {
    $id = $pack.NuGetPackageId
    $versions += "$id $($pack.NuGetPackageVersion)"
    $texts = @(Get-ChildItem -LiteralPath $pack.PackageDirectory -File |
        Where-Object Name -Match '^(LICENSE|THIRD-PARTY-NOTICES|NOTICE)(\.|$)')
    if (!($texts.Name -match '^LICENSE')) { throw "未找到 $id 对应的许可证。" }
    if ($pack.FrameworkName -ne 'Microsoft.WindowsDesktop.App' -and !($texts.Name -match '^THIRD-PARTY-NOTICES')) {
        throw "未找到 $id 对应的第三方声明。"
    }
    foreach ($text in $texts) {
        Copy-LumoraNotice $text.FullName "$id-$($text.Name)"
    }
}
# 当前 Windows Desktop 运行时包只附 LICENSE，另收录桌面 SDK 提供的补充声明。
$desktop = Join-Path $resolved.Properties.MSBuildSDKsPath 'Microsoft.NET.Sdk.WindowsDesktop/THIRD-PARTY-NOTICES.TXT'
if (Test-Path -LiteralPath $desktop -PathType Leaf) {
    Copy-LumoraNotice $desktop 'Microsoft.NET.Sdk.WindowsDesktop-THIRD-PARTY-NOTICES.TXT'
}
Set-Content -LiteralPath (Join-Path $notices '运行时版本.txt') -Value $versions -Encoding utf8
$files.Add('licenses/运行时版本.txt')
Copy-Item -LiteralPath (Join-Path $PSScriptRoot '使用说明.txt') -Destination $release -Force
$files.Add('使用说明.txt')
# 只归档本次白名单内的文件，避免夹带旧产物、用户配置和测试媒体。
$stream = [IO.File]::Create("$archive.partial")
try {
    $zip = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($file in $files) {
            [IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
                $zip, (Join-Path $release $file), "$name/$file", [IO.Compression.CompressionLevel]::Optimal
            ) | Out-Null
        }
    } finally { $zip.Dispose() }
} finally { $stream.Dispose() }
Move-Item -LiteralPath "$archive.partial" -Destination $archive -Force
$hash = (Get-FileHash -LiteralPath $archive).Hash.ToLowerInvariant()
Set-Content -LiteralPath "$archive.sha256" -Encoding ascii -Value "$hash  $name.zip"
Write-Output "已生成 $archive"
Write-Output "SHA-256 $hash"
Write-Warning '本地预览包。公开分发前请先核验 libmpv 的 GPL 组件及完整对应源码，见 licenses/第三方组件.txt。'
