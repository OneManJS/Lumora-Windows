#requires -Version 7.4
[CmdletBinding()]
param(
    [string]$Server = '',
    [string]$AppName = '',
    [string]$Icon = '',
    [string]$Version = '',
    [Parameter(Mandatory)][string]$MakeNSIS,
    [Parameter(Mandatory)][string]$Thumbprint,
    [string]$Destination = "$PSScriptRoot/output/packages"
)
$ErrorActionPreference = 'Stop'
$Server = $Server.Trim()
$AppName = $AppName.Trim()
$Version = $Version.Trim()
if ($Version -and ($Version -notmatch '\A(?:0|[1-9][0-9]{0,4})(?:\.(?:0|[1-9][0-9]{0,4})){2}\z' -or
    ($Version.Split('.') | Where-Object { [int]$_ -gt 65535 }))) {
    throw '请填写三段版本号，例如 0.9.0，每段最大为 65535。'
}
if (!$AppName) { $AppName = '拾光 · Lumora' }
if ($AppName -notmatch '\A[\p{L}\p{N}][\p{L}\p{N} _·.-]{0,31}\z' -or
    $AppName -match '\.\z|^(CON|PRN|AUX|NUL|COM\d|LPT\d)(\.|$)') {
    throw '名称限 1 至 32 个字符，请使用中文、字母、数字、空格、点、下划线或短横线。'
}
if ($Server) {
    $uri = $null
    if ($Server.Length -gt 2048 -or $Server -match '[\s\\?#]' -or
        ![uri]::TryCreate($Server,'Absolute',[ref]$uri) -or $uri.Scheme -notin 'https','http' -or
        !$uri.Host -or $uri.UserInfo -or $uri.Port -eq 0 -or $uri.Authority.Contains('@')) {
        throw '服务器地址须为 HTTP(S) 网址，可含部署子路径，请勿携带凭据、参数或片段。'
    }
    $Server = $uri.AbsoluteUri.TrimEnd('/') + '/'
}
if (Test-Path -LiteralPath $Destination) { throw '发布目录已存在，请指定新的 -Destination 以保留旧包。' }
$compiler = (Resolve-Path -LiteralPath $MakeNSIS).Path
$stage = Join-Path $PSScriptRoot ('.temp/package-' + [guid]::NewGuid().ToString('N'))
$art = Join-Path $stage 'Lumora.Windows'
New-Item -ItemType Directory -Path $art | Out-Null
# 每次在独立副本内修改，防止定制地址和图标污染下一次构建。
Get-ChildItem -LiteralPath "$PSScriptRoot/Lumora.Windows" -Exclude bin,obj | Copy-Item -Destination $art -Recurse
foreach ($file in 'build.ps1','installer','licenses','使用说明.txt') {
    Copy-Item -LiteralPath "$PSScriptRoot/$file" -Destination $stage -Recurse
}
@{ Name = $AppName; Server = $Server } | ConvertTo-Json -Compress | Set-Content -LiteralPath "$art/Brand.json" -Encoding utf8
if ($Icon.Trim()) { & "$PSScriptRoot/installer/Set-BrandIcon.ps1" -Source $Icon.Trim() -Target $art }
$project = "$art/Lumora.Windows.csproj"
$xml = (Get-Content -LiteralPath $project -Raw).Replace('<Product>拾光 · Lumora</Product>',"<Product>$AppName</Product>")
$sourceVersion = ([xml]$xml).Project.PropertyGroup.Version
if (!$Version) { $Version = $sourceVersion }
$xml = $xml.Replace("<Version>$sourceVersion</Version>","<Version>$Version</Version>")
Set-Content -LiteralPath $project -Value $xml -Encoding utf8
foreach ($file in 'installer/Setup.nsi','installer/Build.ps1','使用说明.txt') {
    $path = Join-Path $stage $file
    $content = Get-Content -LiteralPath $path -Raw
    if ($file -eq '使用说明.txt') {
        $content = $content.Replace("Windows  $sourceVersion  ","Windows  $Version  ")
    }
    if ($AppName -ne '拾光 · Lumora') {
        $content = $content.Replace('拾光 · Lumora','拾光').Replace('拾光',$AppName)
    }
    Set-Content -LiteralPath $path -Value $content -Encoding utf8 -NoNewline
}
& "$stage/build.ps1"
$archive = Join-Path $stage "output/Lumora-Windows-$version-win-x64.zip"
$hash = (Get-FileHash -LiteralPath $archive).Hash
& "$stage/installer/Build.ps1" -MakeNSIS $compiler -Thumbprint $Thumbprint -ArchiveSha256 $hash -Destination $Destination
