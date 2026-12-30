using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Lumora.Windows;
using Lumora.Windows.Playback;

internal static partial class Program
{
    private sealed record LoadCase(string File, DecoderMode Mode, ScaleMode Quality, bool Deband = false,
        int Width = 3840, int Height = 2160, double Fps = 60, string Codec = "hevc", int Seconds = 60);

    private static Task SustainedPlaybackAsync(string file) => CheckLoadsAsync("持续解码", [
        new(file, DecoderMode.Auto, ScaleMode.Normal),
        new(file, DecoderMode.Auto, ScaleMode.Fast),
        new(file, DecoderMode.Auto, ScaleMode.Detail, true),
        new(file, DecoderMode.CopyBack, ScaleMode.Normal),
        new(file, DecoderMode.Software, ScaleMode.Fast)
    ]);

    private static Task UltraPlaybackAsync(string folder)
    {
        var eight = Path.Combine(folder, "HEVC-8K.mkv");
        var av1 = Path.Combine(folder, "AV1-4K60.mkv");
        return CheckLoadsAsync("超高分辨率", [
            new(eight, DecoderMode.Auto, ScaleMode.Normal, Width: 7680, Height: 4320, Fps: 30, Seconds: 15),
            new(eight, DecoderMode.Software, ScaleMode.Fast, Width: 7680, Height: 4320, Fps: 30, Seconds: 15),
            new(av1, DecoderMode.Auto, ScaleMode.Normal, Codec: "av1", Seconds: 15),
            new(av1, DecoderMode.Software, ScaleMode.Fast, Codec: "av1", Seconds: 15)
        ]);
    }

    // 只在准备了相应样片的机器上运行。记录实际性能，不把某一块显卡的帧率当成所有机器的最低要求。
    private static async Task CheckLoadsAsync(string report, LoadCase[] cases)
    {
        var results = new List<object>();
        foreach (var clip in cases)
        {
            var (file, decoder, quality, deband, width, height, fps, codec, duration) = clip;
            var test = $"{Path.GetFileNameWithoutExtension(file)}-{decoder}-{quality}";
            var player = new PlayerView(file) { Silent = true };
            player.ApplySettings(new ViewerSettings(Decoder: decoder, LocalPreview: false, PreviewFrames: false,
                Render: new RenderProfile(quality, FieldMode.Auto, deband)));
            var host = player.Standalone();
            host.Width = 1920;
            host.Height = 1080;
            var first = Stopwatch.StartNew();
            Show(host);
            try
            {
                await Ready(player);
                double loaded = first.Elapsed.TotalMilliseconds;
                var engine = player.Engine!;
                await Until(() => engine.Number("time-pos", -1) > 1.1, $"{test} 进度未前进");
                double Read(string name) => engine.Number(name, double.NaN);
                string? hw = engine.Get("hwdec-current");
                Check(Read("width") == width && Read("height") == height && Math.Abs(Read("container-fps") - fps) < .01 &&
                    Read("duration") > duration + 4 && engine.Get("video-format") == codec && player.Render.Scale == quality &&
                    engine.Get("deband") == (deband ? "yes" : "no") &&
                    engine.Get("hwdec") == MpvEngine.DecoderOption(decoder), $"{test} 使用指定分辨率、帧率和播放偏好");
                var pix = engine.Get("video-params/hw-pixelformat") ?? engine.Get("video-params/pixelformat");
                Check(SignalOverview.Depth(pix) == "10 bit" && (decoder != DecoderMode.Software || hw == "no"),
                    $"{test} 识别 10 位画面，解码路径与设置相符");
                var samples = new List<double>();
                using var proc = Process.GetCurrentProcess();
                var beginCpu = proc.TotalProcessorTime;
                // 0.41 不提供 video-pts。分开采样播放时钟与当前视频帧的估算时码，避免只观察声音时钟。
                const string timecode = "video-frame-info/estimated-smpte-timecode";
                string? previous = engine.Get(timecode);
                double last = Read("time-pos"), start = last;
                double decode = Read("decoder-frame-drop-count"), render = Read("frame-drop-count");
                double gap = 0, lastMotion = 0;
                var clock = Stopwatch.StartNew();
                int next = 15;
                while (clock.Elapsed.TotalSeconds < duration && !player.IsStopping && player.Error == null)
                {
                    await Task.Delay(125);
                    var now = clock.Elapsed.TotalSeconds;
                    double pts = Read("time-pos"), delta = Read("avsync");
                    var frame = engine.Get(timecode);
                    if (double.IsFinite(delta)) samples.Add(Math.Abs(delta * 1000));
                    if (pts > last && frame != null && frame != previous)
                    {
                        previous = frame;
                        gap = Math.Max(gap, now - lastMotion);
                        lastMotion = now;
                        last = pts;
                    }
                    if (now >= next)
                    {
                        Console.WriteLine($"持续观测 · {test} · {next} 秒 · 播放已前进 {last - start:F2} 秒 · " +
                            $"解码丢帧 {Read("decoder-frame-drop-count") - decode} · 渲染丢帧 {Read("frame-drop-count") - render}");
                        next += 15;
                    }
                }
                double seconds = clock.Elapsed.TotalSeconds;
                proc.Refresh();
                double cpu = (proc.TotalProcessorTime - beginCpu).TotalSeconds;
                double cpuPercent = 100 * cpu / seconds / Environment.ProcessorCount;
                double advanced = last - start;
                double decoderDrops = Read("decoder-frame-drop-count") - decode;
                double renderDrops = Read("frame-drop-count") - render;
                Check(Read("video-bitrate") > 0 && Read("audio-bitrate") > 0,
                    $"{test} 内核码率采样可用，视频 {SignalLabels.Bitrate(Read("video-bitrate"))}，" +
                    $"音频 {SignalLabels.Bitrate(Read("audio-bitrate"))}");
                Check(player.Error == null && !player.IsStopping && advanced > duration * .5 && lastMotion >= seconds - 2 &&
                    double.IsFinite(decoderDrops) && double.IsFinite(renderDrops) && samples.Count > 50 &&
                    engine.Get("hwdec-current") == hw, $"{test} 连续播放 {duration} 秒仍在出画，音画差和丢帧计数可用");
                Check(player.Flow.Total is { Duration: > 0, PeakMs: >= 0 } && player.Flow.History.Length <= 6,
                    $"{test} 播放信息收到有效丢帧和音画差样本");
                samples.Sort();
                double p95 = samples[(int)Math.Ceiling(samples.Count * .95) - 1];
                Console.WriteLine($"持续解码 · {test} · 实际 {hw} · 开始 {loaded:F0} ms · 墙钟 {seconds:F2} s · " +
                    $"播放 {advanced:F2} s · 解码/渲染丢帧 {decoderDrops}/{renderDrops} · " +
                    $"音画差绝对值 P95 {p95:F1} ms · 进程 CPU 累计 {cpu:F2} s");
                results.Add(new
                {
                    test, deband, hw, pix, firstSampleMs = loaded, seconds, advanced, decoderDrops, renderDrops,
                    syncSamples = samples.Count, avSyncAbsP95Ms = p95, avSyncAbsMaxMs = samples[^1],
                    longestObservedChangeSeconds = gap, cpuSeconds = cpu, machinePercent = cpu > 0 ? cpuPercent : (double?)null,
                    output = engine.Get("current-vo"), fps = Read("estimated-vf-fps"),
                    width = player.Video.ActualWidth, height = player.Video.ActualHeight
                });
                File.WriteAllText(Path.Combine(_output, report + ".json"),
                    JsonSerializer.Serialize(results, new JsonSerializerOptions { WriteIndented = true }));
                Click(player.PlayButton);
                await Until(() => player.LastSample is { Paused: true }, "持续解码后无法暂停");
                if (duration == 15 && decoder == DecoderMode.Auto)
                {
                    Click(player.InfoButton);
                    await CapturePlayer(player, $"signal-{test}");
                    Click(player.InfoButton);
                }
                double target = duration == 15 ? 5.5 : 12.5;
                player.Seek(target);
                await Until(() => player.LastSample is { Paused: true } sample && Math.Abs(sample.Position - target) < .1, "持续解码后无法定位");
                await SaveDecodedPixelsAsync(player, $"sustain-{test}");
                Check(player.Engine == engine && !PlayerView.MissingVideoFrame(engine), $"{test} 回退定位后仍能获取实帧");
            }
            finally { await Close(player); }
        }
    }
}
