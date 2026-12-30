using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows.Input;
using Lumora.Windows;
using Lumora.Windows.Playback;

internal static partial class Program
{
    private sealed record OpeningPoint(double WallMs, double Position, double? AvSyncMs, int Decode, int Render, string? Path);

    // 另测普通开播和启用最小化暂停两种起播路径，不跳过持续解码测试用于预热的前 1.1 秒。
    private static async Task ProfileOpeningAsync(string folder)
    {
        string[] files = ["AVC-50i.mkv", "HEVC-8K.mkv", "MPEG2-50i.ts", "Sustain-60.mkv", "AV1-4K60.mkv"];
        int[] widths = [1920, 7680, 720, 3840, 3840];
        var paths = files.Select(x => Path.GetFullPath(Path.Combine(folder, x))).ToArray();
        var report = new List<object>();
        for (int round = 1; round <= 6; round++)
        {
            bool check = round is 2 or 3 or 6;
            var player = new PlayerView(new LocalSelection(paths)) { Silent = true };
            var behavior = new InputProfile(Minimize: check ? MinimizeAction.Pause : MinimizeAction.Continue);
            player.ApplySettings(new ViewerSettings(Input: behavior, LocalPreview: false, PreviewFrames: false));
            var host = player.Standalone();
            host.Width = 1920;
            host.Height = 1080;
            var clock = Stopwatch.StartNew();
            Show(host);
            try
            {
                MpvEngine? previous = null;
                double last = 0;
                for (int n = 0; n < files.Length; n++)
                {
                    // 首项从显示窗口开始，自动接播从上一片最后一次观测开始，手动切换从发送按键开始。
                    bool manual = n is 2 or 4;
                    bool naturalEnd = n is 0 or 2;
                    double before = n == 0 ? 0 : manual ? clock.Elapsed.TotalMilliseconds : last;
                    if (manual && !SendKey(player, Key.N)) throw new InvalidOperationException("未能发起换片。");
                    var points = new List<OpeningPoint>();
                    double ready = -1, moving = -1, visible = -1;
                    bool staged = false;
                    MpvEngine? active = null;
                    while (true)
                    {
                        double now = clock.Elapsed.TotalMilliseconds;
                        if (now - before > 15000 || player.Error != null || player.IsStopping)
                            throw new InvalidOperationException($"启动计时中断，第 {n+1} 项 · {player.FileIndex} · " +
                                $"{player.Engine?.Video.Stage} · {player.Error}");
                        if (naturalEnd && active != null && player.Engine != active) break;
                        if (player.FileIndex == n && player.Engine is { } engine && engine != previous &&
                            engine.Number("width") == widths[n] && engine.Get("vo-configured") == "yes" &&
                            engine.Number("time-pos", -1) >= 0 && engine.Get("video-params/pixelformat") != null)
                        {
                            active ??= engine;
                            if (engine != active || previous != null && engine.Video != previous.Video)
                                throw new InvalidOperationException("计时期间重建了播放实例或视频输出。");
                            last = now;
                            double pos = engine.Number("time-pos", -1);
                            if (player.Video.IsVisible)
                            {
                                if (visible < 0) visible = now - before;
                                if (!player.Controls.IsEnabled && engine.Get("pause") == "yes") staged = true;
                            }
                            if (ready < 0 && player.LastSample is { Paused: false } && player.Controls.IsEnabled)
                                ready = now - before;
                            if (moving < 0 && points.Count > 0 && pos > points[0].Position)
                                moving = now - before;
                            double sync = engine.Number("avsync", double.NaN);
                            var point = new OpeningPoint(Math.Round(now - before, 2), pos,
                                double.IsFinite(sync) ? Math.Round(sync * 1000, 3) : null,
                                (int)engine.Number("decoder-frame-drop-count"), (int)engine.Number("frame-drop-count"),
                                engine.Get("hwdec-current"));
                            if (points.Count == 0 || point.Position != points[^1].Position ||
                                point.Render != points[^1].Render || point.Decode != points[^1].Decode)
                                points.Add(point);
                            if (!naturalEnd && pos >= 5) break;
                        }
                        await Task.Delay(12);
                    }
                    string file = files[n];
                    Check(points.Count > 2 && points[^1].Position > 3.6 && ready >= 0 && moving >= 0 &&
                        player.Error == null && points.Any(x => x.Path != null), $"{file} 开播或切换后时钟正常前进");
                    double peak = points.Max(x => Math.Abs(x.AvSyncMs ?? 0));
                    int count = points.Max(x => x.Render);
                    string at = string.Join(", ", points.Where((p, j) => p.Render > (j == 0 ? 0 : points[j - 1].Render))
                        .Select(p => $"{p.Position:F3}→{p.Render}"));
                    Console.WriteLine($"开头 · {round} · {behavior.Minimize} · {file} · 就绪 {ready:F1} ms · " +
                        $"首帧可见 {visible:F1} ms · 首帧停留 {staged} · 时钟前进 {moving:F1} ms · " +
                        $"采样 {points.Count} · 音画绝对差峰值 {peak:F2} ms · " +
                        $"解码 / 渲染丢帧 {points.Max(x => x.Decode)} / {count} · {at}");
                    report.Add(new { round, check, file, visible, staged, ready, moving, points });
                    previous = active;
                }
            }
            finally { await Close(player); }
            await File.WriteAllTextAsync(Path.Combine(_output, "接播开头.json"), JsonSerializer.Serialize(report));
        }
    }
}
