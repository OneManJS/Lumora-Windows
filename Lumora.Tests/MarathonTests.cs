using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Lumora.Windows;
using Lumora.Windows.Playback;

internal static partial class Program
{
    private sealed record Feature(string Path, string Codec, string Audio, int Width, int Seconds);
    private sealed record Screening(int Round, string Name, string Path, double ReadyWaitMs, double LastPosition,
        int Changes, double GapSeconds, int DecodeDrops, int RenderDrops, double SyncPeakMs, int Handles,
        uint Gdi, uint User, double PrivateMiB, double ManagedMiB,
        double GapFrom, double? GapTo, double ClockGapSeconds, int MissingCodes, double MaxReadMs);

    // 这项长播单独运行。一个窗口、一个播放队列，按真实片长自然交接，不跳片尾、不提速。
    private static async Task MarathonAsync(string folder)
    {
        const int rounds = 10;
        Feature[] clips = [
            new("AVC.mp4", "h264", "aac", 1920, 4),
            new("HEVC10-HDR10.mkv", "hevc", "eac3", 3840, 4),
            new("AV1-10.mkv", "av1", "flac", 1280, 4),
            new("matrix/AVC-50i.mkv", "h264", "aac", 1920, 5),
            new("matrix/HEVC-8K.mkv", "hevc", "aac", 7680, 22),
            new("ProRes.mov", "prores", "pcm_s16le", 960, 4),
            new("HEVC10-DV81.mp4", "hevc", "eac3", 3840, 4),
            new("matrix/VP9-10.webm", "vp9", "opus", 1280, 4),
            new("HEVC.mkv", "hevc", "truehd", 1280, 4),
            new("matrix/AV1-4K60.mkv", "av1", "aac", 3840, 22),
            new("AVC-10.mkv", "h264", "dts", 1280, 4),
            new("HEVC10-HLG.mkv", "hevc", "ac3", 1920, 4),
            new("matrix/MPEG2-50i.ts", "mpeg2video", "aac", 720, 6),
            new("matrix/HEVC-422.mkv", "hevc", "aac", 1280, 4),
            new("matrix/H266.mp4", "vvc", "aac", 640, 4),
            new("matrix/Adaptive-Video.ts", "hevc", "aac", 960, 20),
            new("matrix/Sustain-60.mkv", "hevc", "aac", 3840, 72)
        ];
        var paths = clips.Select(x => Path.Combine(folder, x.Path)).ToArray();
        if (paths.Any(path => !File.Exists(path))) throw new FileNotFoundException("缺少混合连播样片，请生成标准和扩展样片。");
        var player = new PlayerView(new LocalSelection(paths)) { Silent = true };
        player.ApplySettings(new ViewerSettings(LocalPreview: false, PreviewFrames: false));
        var host = player.Standalone();
        host.Width = 1920;
        host.Height = 1080;
        var movie = Stopwatch.StartNew();
        var results = new List<Screening>();
        var path = Path.Combine(_output, "混合连播.json");
        var retired = new List<WeakReference>();
        Show(host);
        try
        {
            await Ready(player);
            player.SetRepeat(RepeatMode.List);
            var video = player.Engine!.Video;
            var surface = player.Video.Handle;
            var checkpoints = new List<Resources>();
            for (int round = 1; round <= rounds; round++)
            {
                for (int n = 0; n < clips.Length; n++)
                {
                    var test = clips[n];
                    // 125 毫秒轮询可能跨过切换。这里只计从发现换片到可操作的剩余等待，起播耗时另测。
                    double start = movie.Elapsed.TotalMilliseconds;
                    await Until(() => player.Error != null || player.IsStopping ||
                        player.FileIndex == n && player.Engine != null && player.LastSample is { Paused: false, Rate: 1 } &&
                        player.Controls.IsEnabled, $"第 {round} 轮第 {n + 1} 项未开播，{video.Stage}", 12000);
                    if (player.Error != null || player.IsStopping || player.Engine is not { } engine ||
                        engine.Video != video || player.Video.Handle != surface || player.FileIndex != n ||
                        engine.Get("video-format") != test.Codec || engine.Number("width") != test.Width ||
                        engine.Get("audio-codec-name") != test.Audio || PlayerView.MissingVideoFrame(engine))
                        throw new InvalidOperationException($"第 {round} 轮 {test.Path} 交接异常，序号 {player.FileIndex}，" +
                            $"阶段 {video.Stage}，{player.Engine?.Get("video-format")} · {player.Engine?.Get("width")} · " +
                            $"{player.Engine?.Get("audio-codec-name")}，{player.Error}");

                    var result = await ScreenAsync(player, engine, test, round, movie.Elapsed.TotalMilliseconds - start);
                    retired.Add(new WeakReference(engine));
                    results.Add(result);
                    Console.WriteLine($"第 {round} 轮 · {result.Name} · {result.Path} · 最后时钟 {result.LastPosition:F2} · " +
                        $"有效时码变化 {result.Changes} 次 · 最大观测间隔 {result.GapSeconds:F2} 秒 · " +
                        $"解码 / 渲染丢帧 {result.DecodeDrops} / {result.RenderDrops} · 句柄 {result.Handles} · " +
                        $"专用内存 {result.PrivateMiB:F1} MiB");
                    if (result.LastPosition < test.Seconds - 1 || result.Changes < test.Seconds * 2 || result.GapSeconds > 4)
                        throw new InvalidOperationException($"第 {round} 轮 {test.Path} 遇到早退或长时间无画面变化。");
                }
                await Until(() => player.FileIndex == 0 && player.LastSample is { Paused: false, Position: >= 1 },
                    $"第 {round} 轮未回到首项", 12000);
                Check(player.Engine?.Video == video && player.Repeat == RepeatMode.List && player.Error == null,
                    $"第 {round} 轮 {clips.Length} 个真实文件自然播完，同一窗口回到首项");
                // 只在每轮首项相同播放位置比较回收后的资源，排除切换过程中下一片的预分配及待回收的绘图对象。
                var status = InspectPlayerResources([], [], retired);
                checkpoints.Add(status);
                Console.WriteLine($"回到首项 · {round} · 句柄 {status.Handles} · GDI {status.Gdi} · " +
                    $"USER {status.User} · 旧会话 {status.Engines} · 专用内存 {status.Private / 1048576d:F1} MiB");
                await File.WriteAllTextAsync(path, JsonSerializer.Serialize(results, new JsonSerializerOptions { WriteIndented = true }));
                await File.WriteAllTextAsync(Path.Combine(_output, "连播资源.json"), JsonSerializer.Serialize(checkpoints));
            }
            var warm = checkpoints[1];
            var end = checkpoints[^1];
            Check(end.Handles <= warm.Handles + 48 && end.User <= warm.User + 15 && end.Gdi <= warm.Gdi + 15,
                "同一播放阶段比较，第二轮到末轮没有大量增加句柄和界面资源");
            Console.WriteLine($"跨格式连播 · {results.Count} 次 · 实际 {movie.Elapsed.TotalSeconds:F2} 秒 · " +
                $"回到首项专用内存 {warm.Private / 1048576d:F1} → {end.Private / 1048576d:F1} MiB · " +
                $"句柄 {warm.Handles} → {end.Handles}");
        }
        finally
        {
            if (results.Count > 0)
                await File.WriteAllTextAsync(path, JsonSerializer.Serialize(results, new JsonSerializerOptions { WriteIndented = true }));
            if (!player.Finished.IsCompleted) await Close(player);
        }
        // 异步循环中最后一个局部变量允许在状态机存活至方法结束。
        var after = InspectPlayerResources([], [], retired);
        Check(after.Engines <= 1 && player.Engine == null && !host.IsVisible,
            $"关闭后释放连播窗口，仍可达的旧内核 {after.Engines} 个");
    }

    private static async Task<Screening> ScreenAsync(PlayerView player, MpvEngine current, Feature test, int round, double open)
    {
        const string clock = "video-frame-info/estimated-smpte-timecode";
        var timer = Stopwatch.StartNew();
        string? frame = null;
        double position = -1, changed = 0, gap = 0, peak = -1;
        double gapFrom = -1, lastClock = -1, clockAt = 0, clockGap = 0, maxRead = 0;
        double? gapTo = null;
        int missing = 0;
        int observations = 0, decode = 0, render = 0;
        var paths = new List<string>();
        Resources? resources = null;
        // 新会话按文件重置丢帧计数，保留加载阶段已发生的丢帧。只统计时钟和画面时码一起前进的观测。
        while (player.Engine == current && player.Error == null && !player.IsStopping)
        {
            double seconds = timer.Elapsed.TotalSeconds;
            if (seconds > test.Seconds + 15 || seconds - changed > 6)
                throw new TimeoutException($"{test.Path} 未在预期时间内继续播放，阶段 {current.Video.Stage}，最后时钟 {position:F2}");
            if (current.Get("hwdec-current") is { Length: > 0 } hw && paths.LastOrDefault() != hw)
                paths.Add(hw);
            double now = current.Number("time-pos", -1);
            if (now > lastClock)
            {
                clockGap = Math.Max(clockGap, seconds - clockAt);
                clockAt = seconds;
                lastClock = now;
            }
            if (resources == null && now >= 1.5)
            {
                using var proc = Process.GetCurrentProcess();
                resources = new Resources(0, 0, 0, proc.HandleCount, GetGuiResources(proc.Handle, 0),
                    GetGuiResources(proc.Handle, 1), proc.PrivateMemorySize64, GC.GetTotalMemory(false));
            }
            // 区分播放进度、可用时码和同步查询耗时。切换帧率时可能暂时没有估算时码。
            long start = Stopwatch.GetTimestamp();
            string? next = current.Get(clock);
            maxRead = Math.Max(maxRead, Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            if (next == null) missing++;
            if (now > position && next != null && frame != next)
            {
                if (seconds - changed > gap)
                {
                    gapFrom = position;
                    gapTo = now;
                    gap = seconds - changed;
                }
                position = now;
                frame = next;
                changed = seconds;
                observations++;
            }
            double sync = current.Number("avsync", double.NaN);
            if (double.IsFinite(sync)) peak = Math.Max(peak, Math.Abs(sync) * 1000);
            decode = Math.Max(decode, (int)current.Number("decoder-frame-drop-count"));
            render = Math.Max(render, (int)current.Number("frame-drop-count"));
            await Task.Delay(125);
        }
        if (player.Error != null || player.IsStopping || paths.Count == 0 || resources == null)
            throw new InvalidOperationException($"{test.Path} 播放中断，{player.Error}");
        double end = timer.Elapsed.TotalSeconds;
        if (end - changed > gap)
        {
            gapFrom = position;
            gapTo = null;
            gap = end - changed;
        }
        if (gap > .5)
            Console.WriteLine($"观测间隔 · {test.Path} · {gapFrom:F3} → {gapTo?.ToString("F3") ?? "片尾"} · " +
                $"进度 {Math.Max(clockGap, end - clockAt):F3} 秒，时码 {gap:F3} 秒，缺失 {missing} 次，最长读取 {maxRead:F2} ms");
        return new(round, Path.GetFileName(test.Path), string.Join(" → ", paths), open, position, observations,
            gap, decode, render, peak, resources.Handles, resources.Gdi, resources.User, resources.Private / 1048576d,
            resources.Managed / 1048576d, gapFrom, gapTo, Math.Max(clockGap, end - clockAt), missing, maxRead);
    }
}
