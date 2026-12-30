#requires -Version 7.4
# 在构建机上验证刚发布的本地 ZIP，只接受与已有构建目录逐项相同的文件。
# 使用默认播放速度及本地连播设置。独立解压目录和 .NET 加载日志保留在仓库的 .temp 下。
[CmdletBinding(DefaultParameterSetName='Original')]
param(
    [Parameter(Mandatory)][string]$Workspace,
    [Parameter(Mandatory)][string]$Revision,
    [Parameter(ParameterSetName='Signed',Mandatory)][string]$SignedDirectory,
    [Parameter(ParameterSetName='Signed',Mandatory)][string]$Stage,
    [Parameter(ParameterSetName='Signed',Mandatory)][ValidatePattern('^[a-fA-F0-9]{40}$')][string]$Thumbprint,
    [Parameter(ParameterSetName='Signed')][switch]$RequireTrusted,
    [Parameter(ParameterSetName='Signed')][string]$SignTool
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath $Workspace).Path
$project = Join-Path $root 'Lumora.Windows/Lumora.Windows.csproj'
$version = ([xml](Get-Content -LiteralPath $project -Raw)).Project.PropertyGroup.Version
$name = "Lumora-Windows-$version-win-x64"
$signed = $PSCmdlet.ParameterSetName -eq 'Signed'
if ($signed) {
    if ((Test-Path -LiteralPath "$Stage/release-signing.json") -and !$RequireTrusted) {
        throw '正式签名的暂存目录必须使用 -RequireTrusted 和 -SignTool 验收。'
    }
    $release = Join-Path $Stage "portable/$name"
    $archive = Join-Path $SignedDirectory "$name.zip"
} else {
    $release = Join-Path $root "output/$name"
    $archive = "$release.zip"
}
$work = Join-Path $root ('.temp/便携包核验-' + $version + '-' + [guid]::NewGuid().ToString('N').Substring(0,8))
$dir = Join-Path $work $name
$runtime = Join-Path $work '随包运行时'
$samples = Join-Path $work '队列样片 中文路径'
$kernel = '38ACD030006062830D792A958C5F2ADC293FA965996797980EC73D9610C309F4'
if ($Revision -notmatch '^[a-fA-F0-9]{40}$') { throw '请指定构建时的 Git 完整提交标识。' }
if ((Get-FileHash -LiteralPath $archive).Hash.ToLowerInvariant() + "  $name.zip" -cne
    (Get-Content -LiteralPath "$archive.sha256" -Raw -Encoding ascii).Trim()) { throw '压缩包 SHA-256 与配套校验文件不符。' }
$allowed = @('Lumora.exe','libmpv-2.dll','使用说明.txt') + @(
    '第三方组件.txt','运行时版本.txt','mpv-Copyright.txt','mpv-LICENSE.GPL.txt','mpv-LICENSE.LGPL.txt',
    'QRCoder-LICENSE.txt','Microsoft.NET.Sdk.WindowsDesktop-THIRD-PARTY-NOTICES.TXT',
    'Microsoft.AspNetCore.App.Runtime.win-x64-LICENSE.txt','Microsoft.AspNetCore.App.Runtime.win-x64-THIRD-PARTY-NOTICES.TXT',
    'Microsoft.NETCore.App.Runtime.win-x64-LICENSE.TXT','Microsoft.NETCore.App.Runtime.win-x64-THIRD-PARTY-NOTICES.TXT',
    'Microsoft.WindowsDesktop.App.Runtime.win-x64-LICENSE'
    | ForEach-Object { "licenses/$_" }
)
$zip = [IO.Compression.ZipFile]::OpenRead($archive)
try {
    if ($zip.Entries.Count -ne $allowed.Length) { throw 'ZIP 文件数量与白名单不符。' }
    $expected = @($allowed | ForEach-Object { "$name/$_" })
    if (Compare-Object $expected $zip.Entries.FullName -CaseSensitive) { throw 'ZIP 文件清单与白名单不符。' }
    foreach ($entry in $zip.Entries) {
        $file = Join-Path $release $entry.FullName.Substring($name.Length + 1)
        if ($entry.Length -lt 1 -or $entry.Length -ne (Get-Item -LiteralPath $file).Length) {
            throw "文件缺失或长度不符 $($entry.FullName)"
        }
    }
} finally { $zip.Dispose() }
New-Item -ItemType Directory -Path $work | Out-Null
Write-Output "本次独立解压目录 $work"
[IO.Compression.ZipFile]::ExtractToDirectory($archive,$work)
foreach ($entry in $allowed) {
    if ((Get-FileHash -LiteralPath (Join-Path $dir $entry)).Hash -ne
        (Get-FileHash -LiteralPath (Join-Path $release $entry)).Hash) { throw "发布目录与解压文件不同 $entry" }
}
foreach ($binary in 'Lumora.exe','libmpv-2.dll') {
    $inputFile = [IO.BinaryReader]::new([IO.File]::OpenRead((Join-Path $dir $binary)))
    try {
        if ($inputFile.ReadUInt16() -ne 0x5a4d) { throw "缺少 MZ 标识 $binary" }
        $inputFile.BaseStream.Position = 0x3c
        $inputFile.BaseStream.Position = $inputFile.ReadUInt32()
        if ($inputFile.ReadUInt32() -ne 0x4550 -or $inputFile.ReadUInt16() -ne 0x8664) { throw "$binary 架构错误" }
    } finally { $inputFile.Dispose() }
}
$exe = Join-Path $dir 'Lumora.exe'
$mpv = Join-Path $dir 'libmpv-2.dll'
if ((Get-FileHash -LiteralPath $mpv).Hash -ne $kernel) { throw '播放内核哈希不符。' }
if ($signed) {
    if ((Get-FileHash -LiteralPath $exe).Hash -ne (Get-FileHash -LiteralPath "$Stage/Lumora.exe").Hash) {
        throw '便携版和安装版中的主程序不一致。'
    }
    $guide = Get-Content -LiteralPath "$dir/使用说明.txt" -Raw -Encoding utf8
    if ($guide -notlike "*签名证书指纹 $Thumbprint*" -or $guide -like '*尚未签名*' -or
        ($RequireTrusted -and $guide -notlike '*RFC 3161*')) { throw '便携版签名说明与预期不符。' }
    & "$PSScriptRoot/../installer/Test-Signature.ps1" -Path $exe -Thumbprint $Thumbprint -RequireTrusted:$RequireTrusted -SignTool $SignTool
} elseif ((Get-FileHash -LiteralPath "$dir/使用说明.txt").Hash -ne (Get-FileHash -LiteralPath "$root/使用说明.txt").Hash) {
    throw '归档内使用说明与当前版本不一致。'
}
$product = (Get-Item -LiteralPath $exe).VersionInfo
if ($product.ProductVersion -ne "$version+$Revision" -or $product.FileVersion -ne "$version.0") {
    throw "版本或构建提交不符 $($product.ProductVersion)"
}
Write-Output "通过 · ZIP 白名单、SHA-256、$($allowed.Length) 个文件逐一比对、x64、独立内核及使用说明"
Write-Output "客户端 $($product.ProductVersion)，签名 $((Get-AuthenticodeSignature -LiteralPath $exe).Status)"
Get-Content -Encoding utf8 -LiteralPath "$dir/licenses/运行时版本.txt"
New-Item -ItemType Directory -Path $samples,$runtime | Out-Null
$first = Join-Path $samples '湖上 第2集.mp4'
$last = Join-Path $samples '湖上 第10集.mp4'
# 用无音轨、自制的四秒短片。每次仅在正常完播时自动退出，脚本不修改观看偏好。
& ffmpeg -nostdin -hide_banner -v error -f lavfi -i 'testsrc2=size=960x540:rate=24:duration=4' -an -c:v libx264 -preset veryfast -pix_fmt yuv420p -g 24 $first
if ($LASTEXITCODE) { throw '生成验收短片失败。' }
Copy-Item -LiteralPath $first -Destination $last
function Test-LumoraPortablePlayback([string]$Case, [string[]]$Files, [bool]$Queue) {
    $trace = Join-Path $work "$Case.log"
    $start = [Diagnostics.ProcessStartInfo]::new()
    $start.FileName = $exe
    $start.UseShellExecute = $false
    $start.WindowStyle = [Diagnostics.ProcessWindowStyle]::Hidden
    $start.CreateNoWindow = $true
    $start.WorkingDirectory = $work
    foreach ($file in $Files) { $start.ArgumentList.Add($file) }
    $start.Environment['PATH'] = "$env:SystemRoot\System32;$env:SystemRoot"
    $start.Environment['DOTNET_ROOT'] = Join-Path $work '无共享框架'
    $start.Environment['DOTNET_ROOT_X64'] = $start.Environment['DOTNET_ROOT']
    $start.Environment['DOTNET_MULTILEVEL_LOOKUP'] = '0'
    $start.Environment['DOTNET_BUNDLE_EXTRACT_BASE_DIR'] = $runtime
    $start.Environment['DOTNET_HOST_TRACE'] = '1'
    $start.Environment['DOTNET_HOST_TRACEFILE'] = $trace
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $process = [Diagnostics.Process]::Start($start)
    $seen = [Collections.Generic.List[string]]::new()
    $modules = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    try {
        while (!$process.HasExited -and $clock.Elapsed.TotalSeconds -lt 32) {
            try {
                $process.Refresh()
                $title = $process.MainWindowTitle
                if ($title -and !$seen.Contains($title)) { $seen.Add($title) }
                if (!$modules.Contains($mpv) -or $clock.ElapsedMilliseconds % 900 -lt 120) {
                    foreach ($module in $process.Modules) { $null = $modules.Add($module.FileName) }
                }
            } catch [InvalidOperationException] { if (!$process.HasExited) { throw } }
              catch [ComponentModel.Win32Exception] { if (!$process.HasExited) { throw } }
            Start-Sleep -Milliseconds 80
        }
        if (!$process.HasExited) { $null = $process.CloseMainWindow(); throw "$Case 未在时限内自然退出。" }
        $clock.Stop()
        $duration = [math]::Round($clock.Elapsed.TotalSeconds, 2)
        Write-Output "$Case · 进程 $duration 秒，退出码 $($process.ExitCode)，窗口顺序 $($seen -join ' → ')"
        if ($process.ExitCode -ne 0 -or $duration -lt $(if ($Queue) {7.7} else {3.8})) { throw "$Case 未完整播放。" }
        if (!$modules.Contains($mpv)) { throw "$Case 未加载解压目录中的播放内核。" }
        foreach ($file in 'wpfgfx_cor3.dll','PresentationNative_cor3.dll') {
            if (!($modules | Where-Object { $_ -like "$runtime\*\$file" })) { throw "$Case 未加载随包提取的 $file。" }
        }
        if (($modules | Where-Object { $_ -match '\\shared\\Microsoft\.(AspNetCore|NETCore|WindowsDesktop)\.App\\' }) -or
            !(Select-String -LiteralPath $trace -SimpleMatch 'Executing as a self-contained app' -Quiet)) {
            throw "$Case 无法确认自包含运行。"
        }
        $sequence = @($seen | Where-Object { $_ -like '* · 拾光' })
        $titles = @('湖上 第2集.mp4 · 拾光')
        if ($Queue) { $titles += '湖上 第10集.mp4 · 拾光' }
        if (($sequence -join '|') -ne ($titles -join '|')) { throw "$Case 播放顺序不符。" }
        Write-Output "通过 · $Case 由解压版独立内核、随包 WPF 和自包含运行时完成，未从共享框架加载模块"
    } finally {
        if (!$process.HasExited -and !$process.WaitForExit(2500)) { $process.Kill(); $process.WaitForExit() }
        $process.Dispose()
    }
}
Test-LumoraPortablePlayback '单文件' @($first) $false
Test-LumoraPortablePlayback '逆序多选' @($last,$first) $true
Test-LumoraPortablePlayback '仅选文件夹' @($samples) $true
Write-Output '全部验收通过'
