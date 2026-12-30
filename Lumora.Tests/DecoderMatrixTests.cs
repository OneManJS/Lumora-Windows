using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Lumora.Windows;
using Lumora.Windows.Playback;
using Lumora.Windows.Server;

internal static partial class Program
{
    private static async Task DecoderMatrixAsync(string folder)
    {
        await ValidateVideoStartAsync(folder);
        var entries = await LocalFiles.ResolveAsync([folder], None);
        (string Name, string Format, int Width, int Height, int FrameRate, string[] Pixels)[] cases = [
            ("MPEG2-50i.ts", "mpeg2video", 720, 576, 25, ["nv12", "yuv420p"]),
            ("AVC-50i.mkv", "h264", 1920, 1080, 25, ["nv12", "yuv420p"]),
            ("HEVC-422.mkv", "hevc", 1280, 720, 24, ["yuv422p10", "p210", "y210"]),
            ("AVC-444.mkv", "h264", 960, 540, 30, ["yuv444p", "ayuv"]),
            ("VP9-10.webm", "vp9", 1280, 720, 30, ["p010", "yuv420p10"]),
            ("H266.mp4", "vvc", 640, 360, 24, ["p010", "yuv420p10"]),
            ("Test.h264", "h264", 960, 540, 0, []),
            ("Test.hevc", "hevc", 1280, 720, 0, []),
            ("Test.vvc", "vvc", 640, 360, 0, []),
            ("Test.m2v", "mpeg2video", 720, 576, 0, []),
            ("Test.ivf", "vp9", 1280, 720, 0, []),
            ("Test.av1", "av1", 640, 360, 0, []),
            ("HEVC-60.mkv", "hevc", 3840, 2160, 60, ["p010", "yuv420p10"])
        ];
        int index = 0;
        foreach (var (name, expected, width, height, hz, formats) in cases)
        {
            var file = entries.Paths.Single(p => Path.GetFileName(p) == name);
            var player = new PlayerView(file) { Silent = true };
            var timer = Stopwatch.StartNew();
            Show(player);
            try
            {
                await Until(() => player.LastSample is { Position: > 0 } || player.Error != null || player.IsStopping,
                    $"没有解出 {name} 的画面");
                if (player.Engine is not { } mpv || player.Error != null)
                    throw new InvalidOperationException($"{name} 失败，{player.Error}");
                long ms = timer.ElapsedMilliseconds;
                await Until(() => mpv.Number("time-pos") > .56, $"{name} 进度未变化");
                var format = mpv.Get("video-format");
                var pixels = mpv.Get("video-params/hw-pixelformat") ?? mpv.Get("video-params/pixelformat");
                var fps = mpv.Number("container-fps");
                var outputFps = mpv.Number("estimated-vf-fps");
                var hw = mpv.Get("hwdec-current");
                string result = $"{name} · {ms} 毫秒 · {format} · {mpv.Get("width")} × {mpv.Get("height")} · " +
                    $"{pixels} · {hw} · {fps:F1} → {outputFps:F1} fps";
                Console.WriteLine($"扩展解码 · {result}");
                Check(format == expected && mpv.Number("width") == width && mpv.Number("height") == height &&
                    (hz == 0 || Math.Abs(fps - hz) < .05) && (formats.Length == 0 || formats.Contains(pixels)) &&
                    !PlayerView.MissingVideoFrame(mpv), result);
                if (name.Contains("50i")) Check(Math.Abs(outputFps - 50) < .15, "隔行视频按场输出");
                if (hz == 60) await MeasureHighFrameRateAsync(player);
                if (hz > 0)
                {
                    player.Seek(2.2);
                    await Until(() => player.LastSample?.Position >= 2.12 && mpv.Get("seeking") == "no",
                        $"{name} 定位未完成");
                }
                await SaveDecodedPixelsAsync(player, $"matrix-{++index}");
                Check(player.Engine == mpv && !player.IsStopping, $"{name} 截图有有效明暗变化");
            }
            finally { await Close(player); }
        }
        if (File.Exists(Path.Combine(folder, "H266-Std.mkv"))) await CheckVvcMatroskaAsync(folder);
        await LegacyVvcAsync(folder);
        if (Directory.EnumerateFiles(folder, "HEVC-444-*.mkv").Any()) await CheckChroma444Async(folder);
        await CheckInterlaceAsync(folder);
    }

    private static async Task CheckVvcMatroskaAsync(string folder)
    {
        foreach (var mode in new[] { DecoderMode.Auto, DecoderMode.Software })
        {
            var player = new PlayerView(Path.Combine(folder, "H266-Std.mkv")) { Silent = true };
            player.ApplySettings(new ViewerSettings(Decoder: mode));
            Show(player);
            try
            {
                await Ready(player);
                var mpv = player.Engine!;
                await Until(() => mpv.Number("time-pos") > .65, "H.266 MKV 播放时钟未前进");
                var pixels = mpv.Get("video-params/hw-pixelformat") ?? mpv.Get("video-params/pixelformat");
                var container = mpv.Get("file-format");
                Check(mpv.Get("video-format") == "vvc" && container is "mkv" or "matroska" or "matroska,webm" &&
                    mpv.Number("width") == 640 && mpv.Number("height") == 360 && !PlayerView.MissingVideoFrame(mpv) &&
                    SignalOverview.Depth(pixels) == "10 bit" && mpv.Get("audio-codec-name") == "aac",
                    $"H.266 MKV · {mode} · {container} · {pixels} · {mpv.Get("hwdec-current")} · 标准封装实播与音轨");
                Click(player.PlayButton);
                await Until(() => player.LastSample?.Paused == true, "H.266 MKV 未暂停");
                foreach (double target in new[] { 2.4, 1.35 })
                {
                    player.Seek(target);
                    await Until(() => player.LastSample is { Paused: true } s && Math.Abs(s.Position - target) <= .09 &&
                        mpv.Get("seeking") == "no", $"H.266 MKV 定位至 {target} 秒失败");
                    await SaveDecodedPixelsAsync(player, $"vvc-mkv-{mode}-{(int)(target * 1000)}");
                    Check(player.Engine == mpv && !player.IsStopping && !PlayerView.MissingVideoFrame(mpv),
                        $"H.266 MKV · {mode} · {target} 秒定位出画，时钟 {mpv.Number("time-pos"):F3} 秒");
                }
            }
            finally { await Close(player); }
        }
    }

    private static async Task ValidateVideoStartAsync(string folder)
    {
        var audio = new PlayerView(Path.Combine(folder, "Audio.mkv")) { Silent = true };
        Show(audio);
        try
        {
            await Ready(audio);
            Check(audio.Engine!.VideoTrack == null && audio.Engine.Get("audio-codec-name") == "aac",
                "只有音轨的文件可以正常进入播放");
        }
        finally { await Close(audio); }

        var empty = new PlayerView(Path.Combine(folder, "EmptyVideo.mkv")) { Silent = true };
        Show(empty);
        try
        {
            await Until(() => empty.Recovery.IsVisible || empty.LastSample != null || empty.IsStopping, "未识别空画面", 9000);
            Check(empty.Recovery.IsVisible && empty.FailureText.Text.Contains("画面") && empty.LastSample == null &&
                !empty.Completed && !empty.IsStopping, "视频轨无画面时不跟随声音误报续播或完播，显示恢复入口");
            Capture(empty, "decode-recovery");
        }
        finally { await Close(empty); }

        var broken = Path.Combine(folder, "EmptyVideo.mkv");
        var queue = new PlayerView(new LocalSelection([Path.Combine(folder, "AVC-444.mkv"), broken])) { Silent = true };
        Show(queue);
        try
        {
            await Ready(queue);
            Click(queue.NextItemButton);
            await Until(() => queue.Recovery.IsVisible || queue.FileIndex == 1 && queue.LastSample != null ||
                queue.IsStopping, "第二项画面校验未完成");
            Check(queue.FileIndex == 1 && queue.Recovery.IsVisible && queue.LastSample == null &&
                !queue.Completed, "复用原视频输出后，不把上一个文件的画面当作当前首帧");
        }
        finally { await Close(queue); }

        using var network = new NetworkFixture(broken);
        using var client = new LibraryClient(new Uri("http://example.invalid/"), "test-video", network);
        await client.LoginAsync("a", "test", None);
        var movie = JsonSerializer.Deserialize<MediaItem>("""{"Id":"video","Type":"Movie","Name":"缺失帧的测试影片"}""")!;
        var target = new PlaybackTarget(movie, null);
        var stream = new PlayerView(client, target, 0) { Silent = true };
        Show(stream);
        try
        {
            await Until(() => stream.Recovery.IsVisible || stream.LastSample != null || stream.IsStopping,
                "直放视频未检出空画面");
            Check(stream.Recovery.IsVisible && stream.FailureText.Text.Contains("画面") && network.Bytes > 0,
                "服务器直放的缺帧片源可重试");
        }
        finally { await Close(stream); }
        Check(network.SessionWrites == 0, "缺少真实画面时未发送播放、进度或停止请求");
    }

    private static async Task MeasureHighFrameRateAsync(PlayerView player)
    {
        var engine = player.Engine!;
        double start = engine.Number("time-pos"), drops = engine.Number("frame-drop-count");
        double decoder = engine.Number("decoder-frame-drop-count");
        var watch = Stopwatch.StartNew();
        double sync = 0;
        while (watch.Elapsed.TotalSeconds < 5 && !player.IsStopping)
        {
            sync = Math.Max(sync, Math.Abs(engine.Number("avsync")));
            await Task.Delay(95);
        }
        double elapsed = watch.Elapsed.TotalSeconds;
        var advanced = engine.Number("time-pos") - start;
        Console.WriteLine($"4K60 连续观测 · 墙钟 {elapsed:F2} 秒，实际前进 {advanced:F2} 秒，" +
            $"解码丢帧 {engine.Number("decoder-frame-drop-count") - decoder}，渲染丢帧 {engine.Number("frame-drop-count") - drops}，" +
            $"音画差值绝对值采样最大 {sync * 1000:F1} 毫秒");
        Check(advanced > 3.5 && !player.IsStopping, "4K60 连续出画并可继续定位");
    }

    private static async Task<string> SaveDecodedPixelsAsync(PlayerView player, string name)
    {
        string path = Path.Combine(_output, name + ".png");
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        player.Engine!.CommandWithReply(value => done.TrySetResult(value), "screenshot-to-file", path, "video");
        if (!await done.Task.WaitAsync(TimeSpan.FromSeconds(7)) || !DecodedFrame(path))
            throw new InvalidOperationException($"{name} 未取得有效视频画面");
        return path;
    }

    private static async Task CheckInterlaceAsync(string folder)
    {
        foreach (var mode in new[] { DecoderMode.Auto, DecoderMode.CopyBack, DecoderMode.Software })
        {
            var player = new PlayerView(Path.Combine(folder, "Motion-50i.ts")) { Silent = true };
            player.ApplySettings(new ViewerSettings(Decoder: mode));
            Show(player);
            try
            {
                await Ready(player);
                var engine = player.Engine!;
                async Task<double> SampleEdge(string method)
                {
                    engine.Command("set", "deinterlace", method);
                    await Until(() => engine.Get("deinterlace") == method, "去隔行设置未生效");
                    await Task.Delay(520);
                    var file = await SaveDecodedPixelsAsync(player, $"edge-{mode}-{method}");
                    using var input = File.OpenRead(file);
                    var frame = new PngBitmapDecoder(input, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
                    var gray = new FormatConvertedBitmap(frame, PixelFormats.Gray8, null, 0);
                    int w = gray.PixelWidth;
                    byte[] data = new byte[w * gray.PixelHeight];
                    gray.CopyPixels(data, w, 0);
                    int Edge(int y) => Array.FindIndex(data, y * w, w, b => b >= 128) - y * w;
                    return Enumerable.Range(160, 240).Average(y => Math.Abs(Edge(y) - Edge(y + 1)));
                }
                double off = await SampleEdge("no");
                double auto = await SampleEdge("auto");
                Console.WriteLine($"去隔行 · {mode} · {engine.Get("hwdec-current")} · 相邻行边缘平均错位 {off:F2} → {auto:F2} 像素");
                Check(off >= 7 && auto < 2.5, $"{mode} 解码的运动边缘没有残余大幅梳齿");
            }
            finally { await Close(player); }
        }
    }
}
