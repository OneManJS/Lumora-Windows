using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Lumora.Windows;
using Lumora.Windows.Playback;

internal static partial class Program
{
    // 使用暂停队列测量纯换片成本。最后总是回到同一个 AVC 文件，避免把不同解码器的线程数量当成泄漏。
    private static async Task DecoderFallbacksAsync(string folder)
    {
        const int cycles = 12;
        string[] names = ["AV1-10.mkv", "AVC-10.mkv", "matrix/HEVC-422.mkv", "AVC.mp4"];
        string[] codecs = ["av1", "h264", "hevc", "h264"];
        string[] paths = [Path.Combine(folder, names[^1]), .. Enumerable.Range(0, cycles)
            .SelectMany(_ => names.Select(name => Path.Combine(folder, name)))];
        var player = new PlayerView(new LocalSelection(paths)) { Silent = true };
        player.ApplySettings(new ViewerSettings(LocalPreview: false, PreviewFrames: false));
        var host = player.Standalone();
        var batches = new List<Resources>();
        var retired = new List<WeakReference>();
        var measurements = new List<(string Name, string Path, double Milliseconds)>();
        Show(host);
        try
        {
            await Ready(player);
            Click(player.PlayButton);
            await Until(() => player.LastSample?.Paused == true, "未能暂停用于换片的首项");
            int index = 0;
            for (int cycle = 1; cycle <= cycles; cycle++)
            {
                for (int step = 0; step < names.Length; step++)
                {
                    var old = player.Engine!;
                    retired.Add(new WeakReference(old));
                    var watch = Stopwatch.StartNew();
                    index++;
                    Click(player.NextItemButton);
                    await Observe(() => player.FileIndex == index && player.Engine is { } current && current != old &&
                        current.Get("hwdec-current") != null && player.LastSample is { Paused: true } &&
                        player.Controls.IsEnabled, $"解码回退验证第 {cycle} 轮第 {step + 1} 项未能就绪");
                    double elapsed = watch.Elapsed.TotalMilliseconds;
                    var engine = player.Engine!;
                    if (player.Error != null || engine.Video != old.Video || engine.Get("video-format") != codecs[step] ||
                        PlayerView.MissingVideoFrame(engine) || old.Get("mpv-version") != null)
                        throw new InvalidOperationException($"第 {cycle} 轮 {names[step]} 切换后画面或会话不正确。");
                    measurements.Add((Path.GetFileName(names[step]), engine.Get("hwdec-current")!, elapsed));
                }
                await Task.Delay(170);
                var status = InspectPlayerResources([], [], retired);
                batches.Add(status);
                Console.WriteLine($"第 {cycle} 轮回到 AVC · 句柄 {status.Handles} · GDI {status.Gdi} · " +
                    $"USER {status.User} · 旧会话 {status.Engines} · 专用内存 {status.Private / 1048576d:F1} MiB");
            }
            foreach (var group in measurements.GroupBy(m => (m.Name, m.Path)))
            {
                var ms = group.Select(x => x.Milliseconds).Order().ToArray();
                double median = (ms[(ms.Length - 1) / 2] + ms[ms.Length / 2]) / 2;
                Console.WriteLine($"切换耗时 · {group.Key.Name} · {group.Key.Path} · {ms.Length} 次 · " +
                    $"中位 {median:F1} ms · P95 {ms[(int)Math.Ceiling(ms.Length * .95) - 1]:F1} ms");
            }
            var evidence = new { batches, changes = measurements.Select(m => new { m.Name, m.Path, m.Milliseconds }) };
            await File.WriteAllTextAsync(Path.Combine(_output, "解码器切换.json"), JsonSerializer.Serialize(evidence));
            var warm = batches[1];
            var end = batches[^1];
            Check(measurements.Count == cycles * names.Length && end.Engines <= 1,
                $"连续 {measurements.Count} 次切换保留暂停、复用视频输出并释放旧会话");
            Check(end.Handles <= warm.Handles + 36 && end.Gdi <= warm.Gdi + 12 && end.User <= warm.User + 12,
                $"解码器反复回退后资源稳定，第二轮至末轮句柄 {warm.Handles} → {end.Handles}，" +
                $"GDI {warm.Gdi} → {end.Gdi}，USER {warm.User} → {end.User}");
        }
        finally { await Close(player); }
    }
}
