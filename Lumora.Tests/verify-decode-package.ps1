#requires -Version 7.4
# 使用 verify-package.ps1 刚刚核对过的解压版。仅处理 codec_matrix.py 生成的合成样片。
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Directory,
    [Parameter(Mandatory)][string]$Clips,
    [Parameter(Mandatory)][ValidatePattern('^[a-fA-F0-9]{40}$')][string]$Revision,
    [Parameter(Mandatory)][string]$Output,
    [switch]$ExpectHevc
)

$ErrorActionPreference = 'Stop'
$folder = (Resolve-Path -LiteralPath $Directory).Path
$matrix = (Resolve-Path -LiteralPath "$Clips/matrix").Path
$exe = Join-Path $folder 'Lumora.exe'
$kernel = Join-Path $folder 'libmpv-2.dll'
if ((Get-Item -LiteralPath $exe).VersionInfo.ProductVersion -notlike "*+$Revision" -or
    (Get-FileHash -LiteralPath $kernel).Hash -ne '38ACD030006062830D792A958C5F2ADC293FA965996797980EC73D9610C309F4') {
    throw '解压版的提交或内核校验值不符。'
}
if ((Test-Path -LiteralPath "$env:LOCALAPPDATA\Lumora\viewer.json") -or (Get-Process -Name Lumora -ErrorAction SilentlyContinue)) {
    throw '请使用没有正在运行的拾光和既有播放偏好的测试用户。'
}

# 只看当前进程视频解码引擎的累计运行时间是否在增长。不要把 WPF 呈现或 3D 引擎计作硬解。
$category = $null
try {
    $category = [Diagnostics.PerformanceCounterCategory]::new('GPU Engine')
    if (!$category.ReadCategory()['Running Time']) { throw '未找到视频引擎运行时间计数器。' }
} catch {
    if ($ExpectHevc) { throw }
    $category = $null
    Write-Warning '系统未提供 GPU Engine 计数器，只验收打包后的实际播放和退出。'
}
function Get-LumoraDecodeTime([int]$PlayerId) {
    if (!$category) { return $null }
    $counters = $category.ReadCategory()['Running Time']
    $prefix = "pid_$($PlayerId)_"
    $sum = $null
    foreach ($name in $counters.Keys) {
        if ($name.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase) -and
            $name.EndsWith('_engtype_VideoDecode', [StringComparison]::OrdinalIgnoreCase)) {
            $sum = [long]$sum + $counters[$name].RawValue
        }
    }
    return $sum
}

$run = (New-Item -ItemType Directory -Path $Output -ErrorAction Stop).FullName
$media = (New-Item -ItemType Directory -Path (Join-Path $run '静音样片')).FullName
$tests = @(
    @{ File='HEVC-8K.mkv'; Name='01 8K HEVC'; Seconds=10; Device=$true },
    @{ File='AV1-4K60.mkv'; Name='02 4K60 AV1'; Seconds=10 },
    @{ File='HEVC-422.mkv'; Name='03 HEVC 422'; Seconds=4 },
    @{ File='HEVC-444-10.mkv'; Name='04 HEVC 444'; Seconds=4 },
    @{ File='H266.mp4'; Name='05 旧封装 H266 Annex B'; Seconds=4; Vvc='AnnexB' },
    @{ File='H266.mp4'; Name='06 旧封装 H266 长度前缀'; Seconds=4; Vvc='Record' },
    @{ File='Sustain-60.mkv'; Name='07 4K60 HEVC'; Seconds=10; Device=$true }
)
foreach ($test in $tests) {
    $source = Join-Path $matrix $test.File
    $file = Join-Path $media ($test.Name + '.mkv')
    $decoder = @()
    $filter = @()
    if ($test.Vvc) { $decoder = @('-c:v','vvc','-strict','-2') }
    if ($test.Vvc -eq 'AnnexB') { $filter = @('-bsf:v','vvc_mp4toannexb') }
    & ffmpeg -nostdin -v error -n @decoder -i $source -t $test.Seconds -map 0:v:0 -c:v copy @filter -an -sn -dn -avoid_negative_ts disabled -strict -2 $file
    if ($LASTEXITCODE) { throw "无法封装静音样片 $($test.Name)" }
    if ($test.Vvc) {
        # 两种旧版封装都依赖 N-116839 或兼容版本。新版 FFmpeg 可能直接写出标准 VVC。
        $inputFile = [IO.File]::OpenRead($file)
        try {
            $head = [byte[]]::new([math]::Min($inputFile.Length, 65536))
            $inputFile.ReadExactly($head, 0, $head.Length)
        } finally { $inputFile.Dispose() }
        $text = [Text.Encoding]::ASCII.GetString($head)
        $offset = $text.IndexOf('vvc1' + ([char]0).ToString() * 82, [StringComparison]::Ordinal)
        $expected = if ($test.Vvc -eq 'AnnexB') { '00-00-00-01' } else { 'FF' }
        if (!$text.Contains('V_QUICKTIME') -or $offset -lt 0 -or $offset + 90 -gt $head.Length -or
            ![BitConverter]::ToString($head, $offset + 86, 4).StartsWith($expected)) {
            throw '没有得到预期的旧版 VVC 封装。请核对 FFmpeg 版本。'
        }
    }
    $test.Title = $test.Name + '.mkv · 拾光'
    $test.Hash = (Get-FileHash -LiteralPath $file).Hash
}

$start = [Diagnostics.ProcessStartInfo]::new()
$start.FileName = $exe
$start.UseShellExecute = $false
$start.CreateNoWindow = $true
$start.WindowStyle = [Diagnostics.ProcessWindowStyle]::Hidden
$start.WorkingDirectory = $run
$start.ArgumentList.Add($media)
$start.Environment['PATH'] = "$env:SystemRoot\System32;$env:SystemRoot"
$start.Environment['DOTNET_ROOT'] = Join-Path $run '无共享框架'
$start.Environment['DOTNET_ROOT_X64'] = $start.Environment['DOTNET_ROOT']
$start.Environment['DOTNET_MULTILEVEL_LOOKUP'] = '0'
$start.Environment['DOTNET_BUNDLE_EXTRACT_BASE_DIR'] = Join-Path $run '随包运行时'
$rows = [Collections.Generic.List[object]]::new()
$timer = [Diagnostics.Stopwatch]::StartNew()
$player = [Diagnostics.Process]::Start($start)
$index = -1
$loaded = $false
try {
    while (!$player.HasExited -and $timer.Elapsed.TotalSeconds -lt 80) {
        try {
            $player.Refresh()
            $title = $player.MainWindowTitle
            $time = $timer.Elapsed.TotalSeconds
            if ($title -like '* · 拾光') {
                if ($index -lt 0 -or $title -ne $tests[$index].Title) {
                    $index++
                    if ($index -ge $tests.Count -or $title -ne $tests[$index].Title) {
                        throw "播放标题或顺序不符，第 $($index + 1) 项。"
                    }
                    $tests[$index].Start = $time
                }
                if (!$loaded -and $player.Modules.FileName -contains $kernel) { $loaded = $true }
                $ticks = Get-LumoraDecodeTime $player.Id
                $rows.Add([pscustomobject]@{
                    Index=$index; Time=$time; Raw=$ticks
                    Private=$player.PrivateMemorySize64; WorkingSet=$player.WorkingSet64
                    CpuMs=$player.TotalProcessorTime.TotalMilliseconds
                })
            }
        } catch [InvalidOperationException] { if (!$player.HasExited) { throw } }
          catch [ComponentModel.Win32Exception] { if (!$player.HasExited) { throw } }
        Start-Sleep -Milliseconds 150
    }
    if (!$player.HasExited -or $player.ExitCode -ne 0 -or !$loaded -or $index -ne ($tests.Count - 1)) {
        throw "播放未完整自然结束或未载入随包内核，最后序号 $index。"
    }
    $end = $timer.Elapsed.TotalSeconds
} finally {
    if (!$player.HasExited) {
        $null = $player.CloseMainWindow()
        if (!$player.WaitForExit(4500)) { $player.Kill(); $player.WaitForExit() }
    }
    $player.Dispose()
    $rows | Export-Csv -LiteralPath "$run/计数器.csv" -Encoding utf8BOM
}

$result = for ($i = 0; $i -lt $tests.Count; $i++) {
    $test = $tests[$i]
    $next = if ($i + 1 -lt $tests.Count) { $tests[$i+1].Start } else { $end }
    $seconds = $next - $test.Start
    if ($seconds -lt $test.Seconds - .75) { throw "疑似跳过或提前退出 $($test.Name)" }
    $file = Join-Path $media ($test.Name + '.mkv')
    if ($test.Hash -ne (Get-FileHash -LiteralPath $file).Hash) { throw "播放后文件摘要改变 $($test.Name)" }
    # 窗口标题可能早于解码就绪，也可能晚于片尾事件。只比较片中样本，避免把上一片的活动记到下一片。
    $part = @($rows | Where-Object Index -eq $i)
    $valid = @($part | Where-Object {
        $null -ne $_.Raw -and $_.Time -gt $test.Start + 1 -and $_.Time -lt $next - .5
    })
    $delta = 0
    for ($j = 1; $j -lt $valid.Count; $j++) {
        if ($valid[$j].Raw -gt $valid[$j-1].Raw) { $delta++ }
    }
    if ($ExpectHevc -and $test.Device -and $delta -lt 3) { throw "未观察到预期的 HEVC 硬解活动 $($test.Name)" }
    # 同时保留开头的相邻增长间隔。计数器偶尔无读数或重建，从恢复后的读数重新统计。
    # 取样间隔、系统繁忙和驱动预读都会影响结果，不能据此推断屏幕卡顿时长。
    $lastIncrease = $gap = $null
    for ($j = 1; $j -lt $part.Count; $j++) {
        $a = $part[$j-1]
        $b = $part[$j]
        if ($null -eq $a.Raw -or $null -eq $b.Raw -or $b.Raw -lt $a.Raw) {
            $lastIncrease = $null
            continue
        }
        if ($b.Raw -eq $a.Raw) { continue }
        if ($null -ne $lastIncrease) { $gap = [math]::Max([double]$gap, $b.Time - $lastIncrease) }
        $lastIncrease = $b.Time
    }
    if ($test.Device -and $gap -ge 1) {
        Write-Warning "$($test.Name) 的视频引擎相邻两次增长间隔达到 1 秒，请复测并核对计数器.csv。"
    }
    [pscustomobject]@{
        Name=$test.Name; Seconds=[math]::Round($seconds,2); Samples=$valid.Count; Increases=$delta
        MaxGapMs=if ($null -ne $gap) { [math]::Round($gap * 1000) }
        PrivateMiB=[math]::Round(($part | Measure-Object Private -Maximum).Maximum / 1MB)
    }
}
$result | ConvertTo-Json | Set-Content -LiteralPath "$run/打包实播.json" -Encoding utf8
$result | Format-Table -AutoSize
Write-Output "通过 · $($tests.Count) 个静音文件按顺序自然播放，随包内核，样片摘要未变，共 $([math]::Round($end,2)) 秒"
