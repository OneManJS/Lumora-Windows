using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows.Media.Imaging;
using Lumora.Windows;
using Lumora.Windows.Playback;

internal static partial class Program
{
    private sealed record ThreadClip(string File, string Codec, int Width, int Height, int Fps);
    private sealed record ThreadSample(double Elapsed, double Position, string? Timecode, double? SyncMs,
        long PrivateBytes, int Decode, int Render);
    private sealed record ThreadRun(int Round, string File, string Profile, int Requested, string Decoder, string Hardware,
        double ReadyMs, double Seconds, double Advanced, double CpuSeconds, double SampledMiB, double LargestGap,
        int StartDecode, int StartRender, int DecodeDrops, int RenderDrops, double AvSyncP95Ms, List<ThreadSample> Trace);

    // 每种软解档位各占一次首位、中位、末位。最后另测硬件优先，保留实际路径，绝不把回退当作硬解。
    private static async Task DecoderMemoryAsync(string folder)
    {
        ThreadClip[] clips = [
            new("Sustain-60.mkv", "hevc", 3840, 2160, 60),
            new("AV1-4K60.mkv", "av1", 3840, 2160, 60),
            new("HEVC-8K.mkv", "hevc", 7680, 4320, 30)
        ];
        var settings = Enum.GetValues<DecoderThreads>();
        var runs = new List<ThreadRun>();
        var results = Path.Combine(_output, "软解内存.json");
        using var proc = Process.GetCurrentProcess();
        for (int round = 0; round <= settings.Length; round++)
        {
            bool hardware = round == settings.Length;
            for (int slot = 0; slot < (hardware ? 1 : settings.Length); slot++)
            {
                var profile = hardware ? DecoderThreads.LowMemory : settings[(slot + round) % settings.Length];
                foreach (var item in clips)
                {
                    var run = await ObserveThreadsAsync(proc, folder, item, round + 1, profile,
                        hardware ? DecoderMode.Auto : DecoderMode.Software);
                    runs.Add(run);
                    await File.WriteAllTextAsync(results, JsonSerializer.Serialize(runs));
                    string id = $"第 {run.Round} 轮 · {run.File} · {run.Profile} · {run.Hardware}";
                    Console.WriteLine($"{id} · 可操作 {run.ReadyMs:F0} ms · 播放 {run.Advanced:F2} / {run.Seconds:F2} 秒 · " +
                        $"专用内存最高采样 {run.SampledMiB:F1} MiB · CPU 累计 {run.CpuSeconds:F2} 秒 · " +
                        $"解码/渲染丢帧 {run.DecodeDrops}/{run.RenderDrops} · 音画差绝对值 P95 {run.AvSyncP95Ms:F3} ms");
                    Check(run.Advanced > 2 && run.LargestGap < 3 && run.Trace.Count >= 30 &&
                        run.DecodeDrops >= 0 && run.RenderDrops >= 0 && run.StartDecode >= 0 && run.StartRender >= 0,
                        $"{id} 有持续变化的帧时码和可读的丢帧计数");
                }
            }
        }
        foreach (var group in runs.Where(r => r.Decoder == nameof(DecoderMode.Software)).GroupBy(r => (r.File, r.Profile)))
        {
            double median = group.Select(r => r.SampledMiB).Order().ElementAt(group.Count() / 2);
            Console.WriteLine($"软解对照 · {group.Key.File} · {group.Key.Profile} · {group.Count()} 轮 · " +
                $"播放期进程专用内存最高采样中位数 {median:F1} MiB");
        }
        // 8K PNG 编码、读图留下的内存会影响后续采样，所有画质对照另起会话，放在性能测试之后。
        foreach (var clip in clips)
        {
            byte[]? first = null;
            foreach (var threads in settings)
            {
                var frame = await ThreadFrameAsync(Path.Combine(folder, clip.File), threads);
                if (first == null)
                {
                    first = frame;
                    using var stream = new MemoryStream(first);
                    var reference = new PngBitmapDecoder(stream, BitmapCreateOptions.None, BitmapCacheOption.None).Frames[0];
                    Check(reference.PixelWidth == clip.Width && reference.PixelHeight == clip.Height,
                        $"{clip.File} 自动档导出原始分辨率 {clip.Width} × {clip.Height} 的基准帧");
                    continue;
                }
                Check(frame.AsSpan().SequenceEqual(first),
                    $"{clip.File} · {threads} · 6 秒处原始视频截图与自动档逐字节一致，{frame.Length} 字节");
            }
        }
    }

    private static async Task<byte[]> ThreadFrameAsync(string file, DecoderThreads threads)
    {
        var player = new PlayerView(file) { Silent = true };
        player.ApplySettings(new ViewerSettings(Decoder: DecoderMode.Software, Threads: threads, LocalPreview: false,
            PreviewFrames: false, Render: new RenderProfile(ScaleMode.Fast)));
        Show(player);
        try
        {
            await Ready(player);
            var engine = player.Engine!;
            Click(player.PlayButton);
            await Until(() => player.LastSample?.Paused == true, "软解样片暂停失败");
            player.Seek(6);
            await Until(() => player.LastSample is { Paused: true } value && Math.Abs(value.Position - 6) < .05 &&
                engine.Get("seeking") != "yes" && engine.Get("hwdec-current") == "no" &&
                engine.RequestedThreads == DecoderThreadPolicy.Request(threads, Environment.ProcessorCount), "未能定位到比对帧");
            var path = await SaveDecodedPixelsAsync(player, $"thread-{Path.GetFileNameWithoutExtension(file)}-{threads}");
            return await File.ReadAllBytesAsync(path);
        }
        finally { await Close(player); }
    }

    private static async Task<ThreadRun> ObserveThreadsAsync(Process process, string folder, ThreadClip clip, int round,
        DecoderThreads threads, DecoderMode decoder)
    {
        var player = new PlayerView(Path.Combine(folder, clip.File)) { Silent = true };
        player.ApplySettings(new ViewerSettings(Decoder: decoder, Threads: threads, LocalPreview: false,
            PreviewFrames: false, Render: new RenderProfile(ScaleMode.Fast)));
        var host = player.Standalone();
        host.Width = 1920;
        host.Height = 1080;
        var timer = Stopwatch.StartNew();
        Show(host);
        try
        {
            await Ready(player);
            double startup = timer.Elapsed.TotalMilliseconds;
            var engine = player.Engine!;
            double Read(string name) => engine.Number(name, -1);
            await Until(() => Read("time-pos") > .85 && engine.Get("hwdec-current") != null, "未能启动软解测试", 20000);
            var hw = engine.Get("hwdec-current")!;
            int requested = DecoderThreadPolicy.Request(threads, Environment.ProcessorCount);
            string? actual = engine.Get("vd-lavc-threads");
            Check(engine.Get("video-format") == clip.Codec && Read("width") == clip.Width &&
                Read("height") == clip.Height && Math.Abs(Read("container-fps") - clip.Fps) < .01 &&
                engine.Get("hwdec") == MpvEngine.DecoderOption(decoder) && (decoder != DecoderMode.Software || hw == "no") &&
                engine.RequestedThreads == requested && (int.TryParse(actual, out int count) && count == requested ||
                    requested == 0 && actual == "auto") && engine.Get("scale") == "bilinear" && engine.Get("deband") == "no",
                $"{clip.File} {decoder} 使用流畅画质，线程请求 {requested}，内核返回 {actual}，解码路径 {hw}");
            const string timecode = "video-frame-info/estimated-smpte-timecode";
            var trace = new List<ThreadSample>();
            string? previous = engine.Get(timecode);
            double position = Read("time-pos"), start = position;
            double changed = 0, gap = 0;
            int firstDecode = (int)Read("decoder-frame-drop-count"), firstRender = (int)Read("frame-drop-count");
            process.Refresh();
            var cpu = process.TotalProcessorTime;
            timer.Restart();
            while (timer.Elapsed.TotalSeconds < 9)
            {
                await Task.Delay(117);
                if (player.Engine != engine || player.IsStopping || player.Error != null || engine.Get("hwdec-current") != hw)
                    throw new InvalidOperationException($"{clip.File} 播放中断或解码路径发生变化。");
                string? frame = engine.Get(timecode);
                double now = timer.Elapsed.TotalSeconds;
                double pts = Read("time-pos");
                if (frame != null && previous != frame && pts > position)
                {
                    gap = Math.Max(gap, now - changed);
                    changed = now;
                    previous = frame;
                    position = pts;
                }
                process.Refresh();
                double sync = engine.Number("avsync", double.NaN) * 1000;
                trace.Add(new(now, pts, frame, double.IsFinite(sync) ? sync : null, process.PrivateMemorySize64,
                    (int)Read("decoder-frame-drop-count"), (int)Read("frame-drop-count")));
            }
            double seconds = timer.Elapsed.TotalSeconds, cost = (process.TotalProcessorTime - cpu).TotalSeconds;
            var samples = trace.Where(s => s.SyncMs.HasValue).Select(s => Math.Abs(s.SyncMs!.Value)).Order().ToArray();
            if (samples.Length < 20) throw new InvalidOperationException($"{clip.File} 音画差采样不足。");
            double p95 = samples[(int)Math.Ceiling(samples.Length * .95) - 1];
            return new ThreadRun(round, clip.File, threads.ToString(), requested, decoder.ToString(), hw,
                startup, seconds, position - start, cost, trace.Max(s => s.PrivateBytes) / 1048576d,
                Math.Max(gap, seconds - changed), firstDecode, firstRender, trace[^1].Decode - firstDecode,
                trace[^1].Render - firstRender, p95, trace);
        }
        finally { await Close(player); }
    }
}
