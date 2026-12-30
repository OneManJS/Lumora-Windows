using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using Lumora.Windows;
using Lumora.Windows.Playback;
using Lumora.Windows.Server;

internal static partial class Program
{
    private static async Task CheckVideoAnglesAsync(string folder)
    {
        folder = Path.GetFullPath(folder);
        foreach (var key in new[] { "image", "albumart", "dependent", "external" })
            Check(MpvEngine.ReadAngle(new() { ["type"] = "video", ["id"] = "2", [key] = "yes" }) == null,
                $"视频轨忽略 {key} 附属内容");
        string FileAt(string name) => Path.Combine(folder, name);
        var cover = new PlayerView(FileAt("WithCover.mp4")) { Silent = true };
        Show(cover);
        try
        {
            await Ready(cover);
            var mpv = cover.Engine!;
            Click(cover.More);
            Check(mpv.TrackData.Any(r => r.GetValueOrDefault("albumart") == "yes") && mpv.VideoAngles.Count == 1 &&
                !cover.OptionRows.Children.OfType<Button>().Any(b => Equals(b.Tag, "选择视频轨")),
                "真实 MP4 封面不参与画面切换");
        }
        finally { await Close(cover); }

        var player = new PlayerView(new LocalSelection([FileAt("Angles.mkv"), FileAt("Angles.mkv")])) { Silent = true };
        player.ApplySettings(new ViewerSettings(LocalPreview: true, PreviewFrames: true));
        Show(player);
        try
        {
            await Ready(player);
            var engine = player.Engine!;
            var video = engine.Video;
            Check(engine.CurrentAngle is { Id: 1, Index: 0, Width: 640, Default: true } && engine.VideoAngles.Count == 2 &&
                engine.Get("video-format") == "h264", "使用文件中的默认画面，轨道编号与 FFmpeg 流序号独立");
            Click(player.PlayButton);
            await Until(() => player.LastSample?.Paused == true, "多视频轨不能暂停");
            player.Seek(4.2);
            await Until(() => player.LastSample?.Position is > 4.12 and < 4.3, "定位多视频轨失败");
            player.SetPreview(3.1, 40);
            player.SeekHint.IsOpen = true;
            await Until(() => player.LocalStillCount == 1, "首机位预览未加载");
            var still = (BitmapSource)player.ChapterStill.Source;
            Check(Math.Abs((double)still.PixelWidth / still.PixelHeight - 4.0 / 3) < .02, "默认画面的本地预览为 4:3");
            player.SeekHint.IsOpen = false;
            Click(player.More);
            var button = player.OptionRows.Children.OfType<Button>().Single(b => Equals(b.Tag, "选择视频轨"));
            await Task.Delay(240);
            await CapturePlayer(player, "video-angles");
            Click(button);
            var menu = player.ActiveMenu!;
            var first = (MenuItem)menu.Items[0];
            var second = (MenuItem)menu.Items[1];
            Check(first.IsChecked && first.Header.ToString()!.Contains("正面机位") &&
                !second.IsChecked && second.Header.ToString()!.Contains("侧面机位"), "按文件元数据展示机位和默认标记");
            var watch = Stopwatch.StartNew();
            second.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            menu.IsOpen = false;
            Check(player.SwitchingAngle, "通过画面设置切换视频轨");
            player.SelectAngle(1);
            await AngleSettledAsync(player, engine, 2);
            Console.WriteLine($"暂停切轨 · {watch.ElapsedMilliseconds} 毫秒 · {engine.Get("video-format")} · {engine.Get("hwdec-current")}");
            Check(player.Engine == engine && player.LastSample is { Paused: true, Position: > 4.1 and < 4.36 } &&
                engine.Get("width") == "1280" && engine.Get("video-format") == "hevc" &&
                player.LocalStillCount == 0 && player.ChapterStill.Source == null, "暂停时切换到 HEVC 仍在原进度，清除旧机位预览");
            var file = await SaveDecodedPixelsAsync(player, "video-second");
            using (var input = File.OpenRead(file))
            {
                var frame = new PngBitmapDecoder(input, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
                Check(frame.PixelWidth == 1280 && frame.PixelHeight == 720, "实际解出的画面尺寸符合第二机位");
            }
            player.SetPreview(3.1, 40);
            player.SeekHint.IsOpen = true;
            await Until(() => player.LocalStillCount == 1, "切轨后没有本地预览");
            still = (BitmapSource)player.ChapterStill.Source!;
            Check(Math.Abs((double)still.PixelWidth / still.PixelHeight - 16.0 / 9) < .02, "同一时间的本地预览已切到 16:9");
            player.SeekHint.IsOpen = false;
            Click(player.More);
            Click(player.PlayButton);
            await Until(() => player.LastSample is { Paused: false, Position: > 4.5 }, "第二条画面未能播放");
            var sound = engine.Get("aid");
            for (int i = 0; i < 4; i++)
            {
                int target = i % 2 + 1;
                var progress = player.LastSample!.Position;
                player.SelectAngle(target);
                await AngleSettledAsync(player, engine, target);
                Check(engine.Get("aid") == sound && player.LastSample is { Paused: false } sample &&
                    sample.Position + .07 >= progress && sample.Position < progress + 1.8, $"连续切轨保留音轨和进度 {i + 1}");
            }
            Click(player.NextItemButton);
            await Until(() => player.FileIndex == 1 && player.Engine != engine && player.LastSample != null, "切到下个文件失败");
            second.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Check(player.Engine?.Video == video && player.Engine.CurrentAngle?.Id == 1 && !player.SwitchingAngle,
                "复用输出后重新选择新文件的默认视频轨，旧菜单不能操作新文件");
        }
        finally { await Close(player); }
        await CheckAngleFallbackAsync(folder);
    }

    private static async Task AngleSettledAsync(PlayerView player, MpvEngine engine, int id)
    {
        await Until(() => !player.SwitchingAngle || player.Error != null, "切换后没有收到画面确认", 7000);
        Console.WriteLine($"轨道确认 · vid={engine.Get("vid")} · 目标={id} · 格式={engine.Get("video-params/pixelformat")}" +
            $" · 定位={engine.SeekSerial} · 重启={engine.RestartedSeek} · 位置={engine.Get("time-pos")} · 错误={player.Error}");
        if (player.Error != null || player.IsStopping || engine.CurrentAngle?.Id != id || PlayerView.MissingVideoFrame(engine))
            throw new InvalidOperationException($"没有切换到视频轨 {id}");
    }

    private static async Task CheckAngleFallbackAsync(string folder)
    {
        var bad = new PlayerView(Path.Combine(folder, "BadBackup.mkv")) { Silent = true };
        Show(bad);
        try
        {
            await Ready(bad);
            Click(bad.PlayButton);
            await Until(() => bad.LastSample?.Paused == true, "备用轨测试无法暂停");
            var engine = bad.Engine!;
            var before = bad.LastSample!.Position;
            bad.SelectAngle(2);
            await Until(() => bad.SwitchingAngle && engine.Number("vid") == 2, "未尝试切换到损坏的备用轨");
            Check(bad.LastSample.Position == before, "坏轨确认期间不采集进度");
            await AngleSettledAsync(bad, engine, 1);
            Check(bad.LastSample is { Paused: true } sample && Math.Abs(sample.Position - before) < .12 &&
                engine.Get("video-format") == "h264", "损坏备用轨自动恢复原机位、暂停和原进度");
            await SaveDecodedPixelsAsync(bad, "video-rollback");
        }
        finally { await Close(bad); }

        var cancel = new PlayerView(new LocalSelection([
            Path.Combine(folder, "BadBackup.mkv"), Path.Combine(folder, "BadDefault.mkv")])) { Silent = true };
        Show(cancel);
        try
        {
            await Ready(cancel);
            var previous = cancel.Engine!;
            cancel.SelectAngle(2);
            Check(cancel.SwitchingAngle, "准备在切换机位过程中换片");
            Click(cancel.NextItemButton);
            await Until(() => cancel.FileIndex == 1 && cancel.LastSample != null, "切换机位过程中换片失败", 8500);
            Check(cancel.Engine is { } current && current.Video != previous.Video && current.CurrentAngle?.Id == 2 &&
                current.Get("video-format") == "hevc" && !cancel.SwitchingAngle && !PlayerView.MissingVideoFrame(current),
                "换片时放弃未完成的旧切轨，在下个本地文件独立恢复有效视频轨");
            cancel.SelectAngle(1);
            Check(cancel.SwitchingAngle, "准备在切换机位过程中关闭");
        }
        finally { await Close(cancel); }
        Check(cancel.Engine == null && !cancel.SwitchingAngle, "关闭后不保留未完成的切轨请求");

        foreach (var both in new[] { false, true })
        {
            using var network = new NetworkFixture(Path.Combine(folder, both ? "BadBoth.mkv" : "BadDefault.mkv"));
            using var client = new LibraryClient(new Uri("http://example.invalid/"), "video-angles", network);
            await client.LoginAsync("a", "test", None);
            var movie = JsonSerializer.Deserialize<MediaItem>("""
                {"Id":"video","Type":"Movie","Name":"多机位封装",
                 "MediaStreams":[{"Type":"Video","Index":0,"VideoRange":"HDR10"},
                                 {"Type":"Video","Index":1,"VideoRange":"SDR"}]}
                """)!;
            var target = new PlaybackTarget(movie, null);
            var stream = new PlayerView(client, target, 3.6) { Silent = true };
            Show(stream);
            try
            {
                await Until(() => stream.SwitchingAngle || stream.LastSample != null || stream.Error != null,
                    "没有识别出缺帧的默认轨", 9000);
                Check(stream.LastSample == null && stream.SwitchingAngle && network.SessionWrites == 0,
                    "默认轨没有画面时尝试备用轨，未开始上报");
                if (!both)
                {
                    await Ready(stream);
                    var engine = stream.Engine!;
                    Console.WriteLine($"开播 · 时钟 {engine.Get("time-pos")} · 第一次采样 {stream.LastSample?.Position} · " +
                        $"视频轨 {engine.CurrentAngle} · 色彩 {SignalLabels.Video(engine, target)} · 暂停 {engine.Get("pause")}");
                    await Until(() => stream.LastSample != null || stream.Error != null, "切到可用轨后没有播放采样");
                    Console.WriteLine($"已恢复 · 时钟 {engine.Get("time-pos")} · 采样 {stream.LastSample?.Position} · " +
                        $"编码 {engine.Get("video-format")} · 色彩 {SignalLabels.Video(engine, target)}");
                    Check(stream.LastSample is { Position: > 3.48 and < 4.36 } && engine.CurrentAngle?.Id == 2 &&
                        engine.Get("video-format") == "hevc" && SignalLabels.Video(engine, target) == "SDR",
                        "HTTP 缺帧后从原断点切到有效轨，动态范围不沿用第一轨的 HDR 标注");
                    await SaveDecodedPixelsAsync(stream, "video-fallback");
                }
                else
                {
                    await Until(() => stream.Recovery.IsVisible, "两条轨道均无画面时未进入恢复界面", 7000);
                    Check(!stream.Completed && stream.LastSample == null && network.SessionWrites == 0, "双轨均损坏时停止尝试，不误报进度或完播");
                }
            }
            finally { await Close(stream); }
            Check(both ? network.SessionWrites == 0 : network.SessionWrites >= 2, "会话仅对真正出画的文件发送开始与停止");
        }
    }
}
