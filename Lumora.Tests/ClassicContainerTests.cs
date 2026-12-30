using System.IO;
using Lumora.Windows.Playback;

internal static partial class Program
{
    private static async Task ClassicContainersAsync(string folder)
    {
        (string Extension, string Codec)[] samples = [
            ("mts", "mpeg2video"), ("mpg", "mpeg1video"), ("mpeg", "mpeg2video"), ("vob", "mpeg2video"),
            ("wmv", "wmv2"), ("asf", "msmpeg4v2"), ("flv", "flv1"), ("f4v", "h264"), ("3gp", "mpeg4"),
            ("divx", "mpeg4"), ("mxf", "mpeg2video"), ("ogv", "theora"), ("rm", "rv20"), ("rmvb", "rv20")
        ];
        var selection = await LocalFiles.ResolveAsync([folder], None);
        var paths = samples.Select(row => selection.Paths.Single(p =>
            Path.GetFileName(p) == $"Classic.{row.Extension}")).ToArray();
        Check(paths.All(LocalFiles.CanPreview), "常见旧封装支持文件夹导入和固定磁盘预览");
        var failed = new List<string>();
        var player = new PlayerView(new LocalSelection(paths)) { Silent = true };
        Show(player);
        try
        {
            await Ready(player);
            Click(player.PlayButton);
            await Until(() => player.LastSample is { Paused: true }, "本地封装预览测试未暂停");
            var output = player.Engine!.Video;
            for (int i = 0; i < samples.Length; i++)
            {
                var (ext, codec) = samples[i];
                if (i != 0)
                {
                    var last = player.Engine;
                    Click(player.NextItemButton);
                    await Until(() => player.Error != null || player.FileIndex == i && player.Engine != last &&
                        player.Controls.IsEnabled && player.LastSample is { Paused: true }, $"{ext} 切换超时");
                }
                var engine = player.Engine!;
                if (player.Error != null) throw new InvalidOperationException($"{ext} · {player.Error}");
                var actual = engine.Get("video-format");
                if (engine.Video != output || actual != codec || PlayerView.MissingVideoFrame(engine) || !player.Timeline.IsEnabled)
                    failed.Add($"{ext} 正片 · 预期 {codec}，实际 {actual}，进度条 {player.Timeline.IsEnabled}");
                else Check(true, $"{ext} · {actual} · {engine.Get("hwdec-current")} 正片出画并可定位");
                double before = engine.Number("time-pos");
                var first = await Task.Run(() => MpvEngine.ReadLocalFrame(paths[i], 1.32, StillMode.Ordinary, None));
                var lastFrame = await Task.Run(() => MpvEngine.ReadLocalFrame(paths[i], 3.68, StillMode.Ordinary, None));
                Console.WriteLine($"旧封装 · {ext} · 预览 {first?.Position:F3} / {lastFrame?.Position:F3} 秒");
                if (first == null || lastFrame == null || Math.Abs(first.Position - 1.32) > .05 ||
                    Math.Abs(lastFrame.Position - 3.68) > .05 ||
                    PreviewPixels(first.Picture).SequenceEqual(PreviewPixels(lastFrame.Picture)) ||
                    player.LastSample?.Paused != true || Math.Abs(before - engine.Number("time-pos")) >= .05)
                    failed.Add($"{ext} 预览 · 取帧 {first?.Position:F3} / {lastFrame?.Position:F3} 秒");
                else Check(true, $"{ext} · 两次定位取得不同画面，不改变正片进度");
            }
        }
        finally { await Close(player); }
        Check(failed.Count == 0, failed.Count == 0 ? "旧封装实播与定位均通过" : string.Join("，", failed));

        // 列表文件即便伪装成允许的扩展名也不能引用其他视频。
        var invalid = Path.Combine(_output, "伪装的本地清单.flv");
        await File.WriteAllTextAsync(invalid, $"#EXTM3U\n#EXTINF:5,\n{paths[0]}\n");
        Check(await Task.Run(() => MpvEngine.ReadLocalFrame(invalid, 1, StillMode.Ordinary, None)) == null,
            "伪装成 FLV 的播放清单不能引用另一份视频");
    }
}
