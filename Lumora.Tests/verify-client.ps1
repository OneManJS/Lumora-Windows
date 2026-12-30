#requires -Version 7.4
# 串行运行播放器，避免争抢显卡、窗口和截图输出。使用临时服务与合成样片，不连接用户的媒体库。
# 运行时请勿同时启动便携包或安装版实播验收。焦点切换会按正常交互关闭悬停浮层。
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Clips,
    [Parameter(Mandatory)][string]$Controls,
    [Parameter(Mandatory)][string]$Web,
    [string]$Python = (Join-Path $PSScriptRoot '../../Lumora/.venv/Scripts/python.exe'),
    [string]$Output = (Join-Path $PSScriptRoot ('../output/windows-check-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))),
    [string[]]$Modes = @()
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$python = (Get-Command $Python -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
$clips = (Resolve-Path -LiteralPath $Clips).Path
$controls = (Resolve-Path -LiteralPath $Controls).Path
$web = (Resolve-Path -LiteralPath $Web).Path
$serverModes = @('base','experience','player','transitions','timer','danmaku','cues','later','browse','watched','resume','theater','web')
$controlModes = @('controls','input','gestures','scrub','local','sidecars','caption-switch','clearance','dialogue','moments','skips','repeat','pip','picture','render','appearance','frames','taskbar','peek','lock','focus','endurance','responses','turnover')
$clipModes = @('desktop','decode','matrix','fallbacks','angles','adaptive','hdr','handoff','profiles','cache','proxy','network','frame-cost','frame-live','peek-4k','sound','short')
$all = $serverModes + $controlModes + $clipModes
if (Test-Path -LiteralPath "$clips/matrix/classic" -PathType Container) { $all += 'classic' }
elseif ('classic' -in $Modes) { throw '请先用 codec_matrix.py <样片目录> --classic 生成旧封装样片。' }
if (Test-Path -LiteralPath "$clips/matrix/Sustain-60.mkv" -PathType Leaf) { $all += 'sustain' }
elseif ('sustain' -in $Modes) { throw '请先用 codec_matrix.py <样片目录> --sustain 生成 4K60 长样片。' }
if ((Test-Path -LiteralPath "$clips/matrix/HEVC-8K.mkv" -PathType Leaf) -and
    (Test-Path -LiteralPath "$clips/matrix/AV1-4K60.mkv" -PathType Leaf)) { $all += 'ultra' }
elseif ('ultra' -in $Modes) { throw '请先用 codec_matrix.py <样片目录> --ultra 生成 8K HEVC、4K AV1 样片。' }
# 限核专项只改变执行测试的子进程，在实播后复原。需要额外生成 8K 样片。
if ('pressure' -in $Modes) {
    if (!(Test-Path -LiteralPath "$clips/matrix/HEVC-8K.mkv" -PathType Leaf)) {
        throw '限核专项需要 codec_matrix.py <样片目录> --ultra 生成的 8K HEVC 样片。'
    }
    $all += 'pressure'
}
# 混合队列自然播放约 32 分钟，片头分析约 2 分钟，软解内存约 6 分钟，均单独按需运行。
if ('marathon' -in $Modes -or 'openings' -in $Modes -or 'memory' -in $Modes) {
    if ('ultra' -notin $all -or 'sustain' -notin $all) {
        throw '长播、片头分析与软解内存对照需要 codec_matrix.py <样片目录> --sustain --ultra 和完整的基础样片。'
    }
    $all += 'marathon','openings','memory'
}
if (!$Modes.Count) { $Modes = $all }
foreach ($mode in $Modes) {
    if ($mode -cnotin $all) { throw "未知的专项 $mode。可用名称为 $($all -join '、')" }
}
if (@($Modes | Sort-Object -Unique).Count -ne $Modes.Count) { throw '同一批次不能重复指定模式。' }
if ('web' -in $Modes -and !(Test-Path -LiteralPath "$web/index.html" -PathType Leaf)) { throw '缺少已构建的网页。' }
if ('matrix' -in $Modes -and !(Test-Path -LiteralPath "$clips/matrix/HEVC-60.mkv" -PathType Leaf)) {
    throw '请先用 codec_matrix.py <样片目录> 生成扩展样片。支持 NVENC 的机器可加 --nvenc。'
}
if ('fallbacks' -in $Modes -and !(Test-Path -LiteralPath "$clips/matrix/HEVC-422.mkv" -PathType Leaf)) {
    throw '请先用 codec_matrix.py <样片目录> 生成 4:2:2 样片。'
}
if ('angles' -in $Modes -and !(Test-Path -LiteralPath "$clips/matrix/WithCover.mp4" -PathType Leaf)) {
    throw '请先用 codec_matrix.py <样片目录> 生成多视频轨样片。'
}
if ('adaptive' -in $Modes -and !(Test-Path -LiteralPath "$clips/matrix/Adaptive-Video.ts" -PathType Leaf)) {
    throw '请先用 codec_matrix.py <样片目录> 生成混合格式录像。'
}
if ('hdr' -in $Modes -and !(Test-Path -LiteralPath "$clips/matrix/PQ-4000.mkv" -PathType Leaf)) {
    throw '请先用 codec_matrix.py <样片目录> 生成 HDR 灰阶样片。'
}
if (($Modes | Where-Object { $_ -in $controlModes }) -and
    !(Test-Path -LiteralPath "$controls/回看练习.mp4" -PathType Leaf)) { throw '请先用 codecs.py --controls 生成操作样片。' }
$run = (New-Item -ItemType Directory -Path $Output -ErrorAction Stop).FullName
$logs = (New-Item -ItemType Directory -Path (Join-Path $run 'logs')).FullName
$summary = Join-Path $run '结果.csv'
$dll = Join-Path $PSScriptRoot 'bin/Release/net10.0-windows/win-x64/Lumora.Tests.dll'
$envBefore = $env:PYTHONUTF8
$env:PYTHONUTF8 = '1'
Write-Output "验收目录 $run"
Push-Location -LiteralPath $root
try {
    & dotnet restore $PSScriptRoot --locked-mode *> "$logs/restore.log"
    if ($LASTEXITCODE) { throw "锁定还原失败，见 $logs/restore.log" }
    # 从旧版源码做对照时，文件时间可能早于上次输出。每批完整构建一次，记录实播目录里的二进制版本。
    & dotnet build $PSScriptRoot -c Release --no-restore --no-incremental -warnaserror *> "$logs/build.log"
    if ($LASTEXITCODE) { throw "编译失败，见 $logs/build.log" }
    $app = Join-Path (Split-Path $dll) 'Lumora.dll'
    $built = Join-Path $PSScriptRoot '../Lumora.Windows/bin/Release/net10.0-windows/win-x64/Lumora.dll'
    if ((Get-FileHash -LiteralPath $app).Hash -ne (Get-FileHash -LiteralPath $built).Hash) {
        throw '测试目录中的播放器与刚刚构建的应用不一致。'
    }
    @($app, $dll, (Join-Path (Split-Path $dll) 'libmpv-2.dll')) | ForEach-Object {
        $file = Get-Item -LiteralPath $_
        [pscustomobject]@{ File = $file.Name; Version = $file.VersionInfo.ProductVersion; SHA256 = (Get-FileHash -LiteralPath $_).Hash }
    } | Export-Csv -LiteralPath "$run/构建.csv" -Encoding utf8BOM
    $sources = 'run.py','codecs.py','codec_matrix.py','hdr_chart.py','dynamic_video.py','web_room.py','later_benchmark.py' |
        ForEach-Object { Join-Path $PSScriptRoot $_ }
    & $python -m ruff check @sources *> "$logs/ruff.log"
    if ($LASTEXITCODE) { throw "Python 检查失败，见 $logs/ruff.log" }

    $failed = @()
    foreach ($mode in $Modes) {
        $log = Join-Path $logs "$mode.log"
        $clock = [Diagnostics.Stopwatch]::StartNew()
        if ($mode -in $serverModes) {
            $flags = @()
            if ($mode -ne 'base') { $flags += "--$mode" }
            if ($mode -eq 'theater') { $flags += $clips }
            if ($mode -eq 'web') { $flags += $web }
            & $python "$PSScriptRoot/run.py" --no-build @flags --output $run *> $log
        } else {
            $media = if ($mode -in $controlModes) { $controls } else { $clips }
            & dotnet $dll "--$mode" $media $run *> $log
        }
        $code = $LASTEXITCODE
        $clock.Stop()
        $checks = @(Select-String -LiteralPath $log -Pattern '^通过 · ').Count
        $completed = Select-String -LiteralPath $log -Pattern '^全部验收通过$' -Quiet
        $errors = @(Select-String -LiteralPath $log -Pattern '^ERROR\b|^Exception |^System\.\w+Exception:|^Traceback ').Count
        $success = $code -eq 0 -and $checks -gt 0 -and $completed -and !$errors
        $seconds = [math]::Round($clock.Elapsed.TotalSeconds, 2)
        [pscustomobject]@{
            Mode = $mode; Passed = $success; Checks = $checks; Seconds = $seconds; Exit = $code; Errors = $errors
        } | Export-Csv -LiteralPath $summary -Encoding utf8BOM -Append
        if (!$success) { $failed += $mode; Write-Warning "请检查 $log" }
        Write-Output "$mode  通过 $checks 条检查  耗时 $seconds 秒  退出码 $code"
    }
    foreach ($entry in (Import-Csv -LiteralPath "$run/构建.csv")) {
        $actual = Get-FileHash -LiteralPath (Join-Path (Split-Path $dll) $entry.File)
        if ($actual.Hash -ne $entry.SHA256) { throw "测试过程中 $($entry.File) 已变化，请使用相同构建重新验收。" }
    }
    if ($failed.Count) { throw "以下专项没有通过 $($failed -join '、')。见 $summary" }
    Write-Output "全部 $($Modes.Count) 组通过。部分检查在多组中复用，结果见 $summary"
} finally {
    Pop-Location
    $env:PYTHONUTF8 = $envBefore
}
