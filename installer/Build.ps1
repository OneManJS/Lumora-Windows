#requires -Version 7.4
[CmdletBinding(DefaultParameterSetName='Preview')]
param(
    [Parameter(Mandatory)][string]$MakeNSIS,
    [Parameter(Mandatory)][ValidatePattern('^[a-fA-F0-9]{40}$')][string]$Thumbprint,
    [Parameter(Mandatory)][ValidatePattern('^[a-fA-F0-9]{64}$')][string]$ArchiveSha256,
    [Parameter(ParameterSetName='Release',Mandatory)][switch]$Release,
    [Parameter(ParameterSetName='Release',Mandatory)][string]$SignTool,
    [Parameter(ParameterSetName='Release',Mandatory)][string]$TimestampServer,
    [Parameter(ParameterSetName='Release')][ValidateSet('CurrentUser','LocalMachine')][string]$Store = 'CurrentUser',
    [string]$Destination
)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/ReleaseSigning.ps1"
if ($PSCmdlet.ParameterSetName -eq 'Release' -and !$Release) { throw '正式参数必须配合 -Release 使用。' }
$cert = Get-LumoraSigningCertificate -Thumbprint $Thumbprint -Store $Store -Release:$Release
if ($Release) {
    $config = @{
        Store = $Store
        SignTool = Resolve-LumoraSignTool $SignTool
        TimestampServer = Get-LumoraTimestampUrl $TimestampServer
    }
}
$compiler = (Resolve-Path -LiteralPath $MakeNSIS).Path
if ((& $compiler /VERSION) -ne 'v3.13') { throw '请使用 NSIS 3.13。' }
$homeNSIS = Split-Path (Split-Path $compiler)
$windows = Split-Path $PSScriptRoot
$root = $windows
$art = Join-Path $windows 'Lumora.Windows'
$version = ([xml](Get-Content "$art/Lumora.Windows.csproj" -Raw)).Project.PropertyGroup.Version
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw '客户端版本格式不正确。' }
$name = "Lumora-Windows-$version-win-x64"
$output = Join-Path $root 'output'
$archive = Join-Path $output "$name.zip"
$variant = if ($Release) { 'release' } else { 'preview' }
if (!$Destination) { $Destination = Join-Path $output "$name-$variant" }
$target = [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath($Destination,(Get-Location).Path))
if (Test-Path -LiteralPath $target) { throw "输出位置已存在。请指定新的 -Destination 目录 $target" }
$stage = Join-Path $root ('.temp/windows-setup-' + [guid]::NewGuid().ToString('N'))
$expected = @('Lumora.exe','libmpv-2.dll','使用说明.txt') + @(
    '第三方组件.txt','运行时版本.txt','mpv-Copyright.txt','mpv-LICENSE.GPL.txt','mpv-LICENSE.LGPL.txt',
    'QRCoder-LICENSE.txt','Microsoft.NET.Sdk.WindowsDesktop-THIRD-PARTY-NOTICES.TXT',
    'Microsoft.AspNetCore.App.Runtime.win-x64-LICENSE.txt','Microsoft.AspNetCore.App.Runtime.win-x64-THIRD-PARTY-NOTICES.TXT',
    'Microsoft.NETCore.App.Runtime.win-x64-LICENSE.TXT','Microsoft.NETCore.App.Runtime.win-x64-THIRD-PARTY-NOTICES.TXT',
    'Microsoft.WindowsDesktop.App.Runtime.win-x64-LICENSE'
    | ForEach-Object { "licenses/$_" }
)
# 在同一只读句柄上校验已验收的归档，并只提取指定文件。保留原有便携版不变。
$inputStream = [IO.File]::OpenRead($archive)
try {
    if ((Get-FileHash -InputStream $inputStream).Hash -ne $ArchiveSha256) { throw '输入归档与指定的 SHA-256 不符。' }
    $inputStream.Position = 0
    $zip = [IO.Compression.ZipArchive]::new($inputStream,'Read',$true)
    try {
        if (Compare-Object @($expected | ForEach-Object { "$name/$_" }) $zip.Entries.FullName -CaseSensitive) {
            throw '发行文件与预期清单不一致。'
        }
        New-Item -ItemType Directory -Path "$stage/licenses" | Out-Null
        foreach ($file in $expected) {
            [IO.Compression.ZipFileExtensions]::ExtractToFile($zip.GetEntry("$name/$file"), (Join-Path $stage $file))
        }
    } finally { $zip.Dispose() }
} finally { $inputStream.Dispose() }
if ((Get-Item "$stage/Lumora.exe").VersionInfo.FileVersion -ne "$version.0" -or
    (Get-FileHash "$stage/libmpv-2.dll").Hash -ne '38ACD030006062830D792A958C5F2ADC293FA965996797980EC73D9610C309F4') {
    throw '发行版本或独立解码内核与预期不符。'
}
$guide = Get-Content -LiteralPath "$stage/使用说明.txt" -Encoding utf8
if ($guide[4] -notlike '*完整解压*' -or $guide[5] -notlike '*尚未签名*') { throw '请核对使用说明中的启动和签名提示。' }
$signArgs = @{ Thumbprint = $Thumbprint }
if ($Release) {
    $signArgs.ReleaseProfile = Join-Path $stage 'release-signing.json'
    $config | ConvertTo-Json | Set-Content -LiteralPath $signArgs.ReleaseProfile -Encoding utf8
    $guide[0] = $guide[0].Replace('本地预览版','预览版')
    $note = "签名证书主体为 $($cert.Subject)，含 RFC 3161 可信时间戳。"
} else {
    $note = '本机自签名，Windows 默认不信任此发布者。'
}
& "$PSScriptRoot/Sign.ps1" -Path "$stage/Lumora.exe" @signArgs
$portableGuide = $guide.Clone()
$portableGuide[5] = @(
    "已包含 .NET 10 桌面运行时和播放内核。Lumora.exe 已使用 SHA-256 签名。$note"
    "签名证书指纹 $Thumbprint"
) -join [Environment]::NewLine
$guide[4] = '适用于 Windows 10 / 11 x64。可从开始菜单启动拾光。运行时和播放内核随应用安装。'
$guide[5] = @(
    "安装程序、主程序和卸载程序均已使用 SHA-256 签名。$note"
    "签名证书指纹 $Thumbprint"
    '通过 Windows 设置中的“应用”卸载拾光，卸载时保留本机配置和缓存。'
    '安装程序由 NSIS 3.13 构建，许可见 licenses\NSIS-COPYING.txt。'
) -join [Environment]::NewLine
Set-Content "$stage/使用说明.txt" -Value $guide -Encoding utf8BOM
Copy-Item -LiteralPath "$homeNSIS/COPYING" -Destination "$stage/licenses/NSIS-COPYING.txt"
Get-ChildItem "$stage/licenses" -File | ForEach-Object {
    'Delete "$INSTDIR\licenses\' + $_.Name + '"'
} | Set-Content "$stage/remove-licenses.nsh" -Encoding utf8BOM
$kb = [math]::Ceiling((Get-ChildItem -Path $stage -File -Recurse -Exclude '*.json','*.nsh' | Measure-Object Length -Sum).Sum / 1KB)
# 沿用客户端插画，裁成安装向导的纵向比例。
Add-Type -AssemblyName System.Drawing
$image = [Drawing.Image]::FromFile("$art/Twilight.jpg")
$panel = [Drawing.Bitmap]::new(328,628,[Drawing.Imaging.PixelFormat]::Format24bppRgb)
$graphics = [Drawing.Graphics]::FromImage($panel)
try {
    $graphics.InterpolationMode = [Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $width = [int]($image.Height * $panel.Width / $panel.Height)
    $source = [Drawing.Rectangle]::new([int](($image.Width - $width)/2),0,$width,$image.Height)
    $graphics.DrawImage($image,[Drawing.Rectangle]::new(0,0,328,628),$source,[Drawing.GraphicsUnit]::Pixel)
    $panel.Save("$stage/welcome.bmp", [Drawing.Imaging.ImageFormat]::Bmp)
} finally { $graphics.Dispose(); $panel.Dispose(); $image.Dispose() }
$arguments = @('/V3','/WX','/INPUTCHARSET','UTF8','/OUTPUTCHARSET','UTF8',"/DVERSION=$version","/DSTAGE=$stage","/DART=$art",
    "/DPWSH=$PSHOME\pwsh.exe","/DSIGNER=$PSScriptRoot\Sign.ps1","/DTHUMB=$Thumbprint","/DSIZE_KB=$kb")
if ($Release) { $arguments += '/DRELEASE' }
$arguments += "$PSScriptRoot\Setup.nsi"
& $compiler @arguments
if ($LASTEXITCODE -ne 0) { throw '安装包生成失败。' }
& "$PSScriptRoot/Sign.ps1" -Path "$stage/$name-Setup.exe" @signArgs
& "$PSScriptRoot/Publish-Packages.ps1" -Stage $stage -Name $name -Expected $expected -PortableGuide $portableGuide -Destination $target
Write-Output "暂存目录 $stage"
Write-Output "签名模式 $variant · $($cert.Subject)"
Write-Output "输出目录 $target"
