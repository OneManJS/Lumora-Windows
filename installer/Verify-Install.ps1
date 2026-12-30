#requires -Version 7.4
# 仅在当前用户未安装拾光，且没有同名快捷方式时运行。卸载前再次核对安装位置和签名。
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Installer,
    [Parameter(Mandatory)][string]$Stage,
    [Parameter(Mandatory)][ValidatePattern('^[a-fA-F0-9]{40}$')][string]$Thumbprint,
    [switch]$RequireTrusted,
    [string]$SignTool
)
$ErrorActionPreference = 'Stop'
if ((Test-Path -LiteralPath "$Stage/release-signing.json") -and !$RequireTrusted) {
    throw '正式签名的暂存目录必须使用 -RequireTrusted 和 -SignTool 验收。'
}
$setup = (Resolve-Path -LiteralPath $Installer).Path
$appDir = Join-Path $env:LOCALAPPDATA 'Programs\Lumora'
$app = Join-Path $appDir 'Lumora.exe'
$uninstall = Join-Path $appDir 'Uninstall.exe'
$key = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\Lumora.Windows'
$protocol = 'HKCU:\Software\Classes\lumora'
$link = Join-Path ([Environment]::GetFolderPath('Programs')) '拾光 · Lumora.lnk'
$desktop = Join-Path ([Environment]::GetFolderPath('DesktopDirectory')) '拾光 · Lumora.lnk'
$playerSettings = Join-Path $env:LOCALAPPDATA 'Lumora\viewer.json'
foreach ($path in $appDir,$link,$desktop,$key,$playerSettings,$protocol) {
    if (Test-Path -LiteralPath $path) { throw "请用没有现有安装和播放偏好的测试用户运行，发现 $path" }
}
function Test-LumoraSigner([string]$File) {
    & "$PSScriptRoot/Test-Signature.ps1" -Path $File -Thumbprint $Thumbprint -RequireTrusted:$RequireTrusted -SignTool $SignTool
}
function Invoke-LumoraSetup([string]$File,[int]$Code) {
    $process = Start-Process -FilePath $File -ArgumentList '/S' -WindowStyle Hidden -PassThru -Wait
    if ($process.ExitCode -ne $Code) { throw "预期退出码 $Code，实际为 $($process.ExitCode) · $File" }
}
$sha = (Get-FileHash $setup).Hash.ToLowerInvariant()
if ("$sha  $([IO.Path]::GetFileName($setup))" -cne (Get-Content -LiteralPath "$setup.sha256" -Raw).Trim()) {
    throw '安装包校验文件不匹配。'
}
Test-LumoraSigner $setup
$installed = $false
$tmp = Join-Path $Stage '验收样片.mp4'
& ffmpeg -nostdin -hide_banner -v error -f lavfi -i 'testsrc2=size=960x540:rate=24:duration=6' -an -c:v libx264 -preset veryfast -pix_fmt yuv420p -g 24 -y $tmp
if ($LASTEXITCODE) { throw '无法生成静音验收样片。' }
try {
    Invoke-LumoraSetup $setup 0
    $entry = Get-ItemProperty -LiteralPath $key
    if ($entry.InstallLocation -ne $appDir -or $entry.UninstallString -ne ('"' + $uninstall + '"') -or
        $entry.DisplayVersion -ne (Get-Item $setup).VersionInfo.ProductVersion) { throw '安装记录与程序不符。' }
    Test-LumoraSigner $uninstall
    $installed = $true
    $command = (Get-Item -LiteralPath "$protocol\shell\open\command").GetValue('')
    if ($command -ne ('"' + $app + '" --authorize "%1"')) { throw '授权协议启动参数不匹配。' }
    Write-Output '通过 · 当前用户的授权协议指向已签名的安装版。'
    Test-LumoraSigner $app
    $shell = New-Object -ComObject WScript.Shell
    if (!(Test-Path -LiteralPath $link) -or $shell.CreateShortcut($link).TargetPath -ne $app -or
        (Test-Path -LiteralPath $desktop)) { throw '开始菜单或默认桌面设置异常。' }
    $files = @('Lumora.exe','libmpv-2.dll','使用说明.txt') + @(Get-ChildItem "$Stage/licenses" -File | ForEach-Object { "licenses\$($_.Name)" })
    foreach ($file in $files) {
        if ((Get-FileHash -LiteralPath "$Stage/$file").Hash -ne (Get-FileHash -LiteralPath "$appDir/$file").Hash) {
            throw "安装文件不一致 $file"
        }
    }
    Write-Output "通过 · 开始菜单、卸载项、安装版签名及 $($files.Count) 个文件逐一核对"
    Invoke-LumoraSetup $setup 0
    Test-LumoraSigner $app
    Test-LumoraSigner $uninstall
    Write-Output '通过 · 原目录覆盖安装'
    $process = Start-Process -FilePath $app -ArgumentList ('"' + $tmp + '"') -WindowStyle Hidden -PassThru
    try {
        $end = [DateTime]::UtcNow.AddSeconds(18)
        do {
            Start-Sleep -Milliseconds 100
            $process.Refresh()
            if ($process.HasExited) { throw '播放器提前退出。' }
            $ready = $process.MainWindowTitle -like '*验收样片*' -and
                $process.Modules.FileName -contains "$appDir\libmpv-2.dll"
        } until ($ready -or [DateTime]::UtcNow -gt $end)
        if (!$ready) { throw '没有看到已安装播放器的窗口及解码内核。' }
        Invoke-LumoraSetup $setup 2
        if ($process.HasExited) { throw '测试运行中覆盖时样片已结束。' }
        if (!$process.WaitForExit(20000) -or $process.ExitCode -ne 0) { throw '播放没有正常完成。' }
        Write-Output '通过 · 已安装的主程序加载独立内核，运行中拒绝覆盖，六秒静音样片自然完播'
    } finally {
        if (!$process.HasExited) { $null = $process.CloseMainWindow(); $null = $process.WaitForExit(3000) }
        $process.Dispose()
    }
} finally {
    if ($installed -and (Get-ItemPropertyValue -LiteralPath $key -Name InstallLocation) -eq $appDir) {
        Test-LumoraSigner $uninstall
        Invoke-LumoraSetup $uninstall 0
        foreach ($path in $appDir,$link,$key,$desktop,$protocol) {
            if (Test-Path -LiteralPath $path) { throw "卸载后残留 $path" }
        }
        Write-Output '通过 · 已卸载，安装目录、开始菜单、卸载记录均已清理'
    }
}
Write-Output '安装验收通过'
