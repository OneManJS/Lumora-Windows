using System.Diagnostics;
using System.IO;
using System.Windows.Media.Imaging;
using Lumora.Windows;
using Lumora.Windows.Playback;

internal static partial class Program
{
    private static async Task VideoHandoffAsync(string folder)
    {
        var avc = Path.Combine(folder, "AVC.mp4");
        var hdr = Path.Combine(folder, "HEVC10-HDR10.mkv");
        var clips = new List<(string File, int Width, int Height, string Codec, string Transfer, string Audio)>
        {
            (avc, 1920, 1080, "h264", "bt.1886", "aac"),
            (hdr, 3840, 2160, "hevc", "pq", "eac3"),
            (Path.Combine(folder, "AV1-10.mkv"), 1280, 720, "av1", "bt.1886", "flac"),
            (Path.Combine(folder, "VP9.webm"), 1280, 720, "vp9", "bt.1886", "opus"),
            (Path.Combine(folder, "HEVC.mkv"), 1280, 720, "hevc", "bt.1886", "truehd"),
            (Path.Combine(folder, "AVC-10.mkv"), 1280, 720, "h264", "bt.1886", "dts")
        };
        if (File.Exists(Path.Combine(folder, "HEVC10-HLG.mkv")))
            clips.Add((Path.Combine(folder, "HEVC10-HLG.mkv"), 1920, 1080, "hevc", "hlg", "ac3"));
        if (File.Exists(Path.Combine(folder, "HEVC10-DV81.mp4")))
            clips.Add((Path.Combine(folder, "HEVC10-DV81.mp4"), 3840, 2160, "hevc", "pq", "eac3"));
        clips.Add(clips[0]);
        var view = new PlayerView(new LocalSelection(clips.Select(c => c.File).ToArray())) { Silent = true };
        view.ApplySettings(new ViewerSettings(Volume: 37, Speed: 1.25, SubScale: 1.5, Sound: SoundMode.Night));
        Show(view);
        try
        {
            await Ready(view);
            Click(view.PlayButton);
            await Until(() => view.LastSample?.Paused == true, "切换前等待暂停");
            var surface = view.Video.Handle;
            var first = view.Engine!;
            var original = first.Video;
            first.SetNumber("video-zoom", .5);
            first.SetNumber("video-rotate", 90);
            first.SetNumber("audio-delay", 1.5);
            first.SetNumber("sub-delay", .3);
            first.SetNumber("sub-pos", 80);
            first.SetNumber("secondary-sub-delay", .9);
            first.SetNumber("secondary-sub-pos", 20);
            first.SetNumber("osd-margin-y", 123);
            first.SetNumber("ab-loop-a", 1);
            first.SetNumber("ab-loop-b", 2);
            first.Command("set", "mute", "yes");
            await Until(() => first.Number("video-rotate") == 90 && first.Number("secondary-sub-pos") == 20 &&
                first.Number("audio-delay") == 1.5 && first.Get("mute") == "yes" && first.Number("ab-loop-b") == 2,
                "测试前设置画面、延迟或循环失败");
            bool stale = false;
            for (int i = 1; i < clips.Count; i++)
            {
                var clip = clips[i];
                var old = view.Engine!;
                // 请求确实已入队，但切换开始时界面尚未读取回调。
                old.CommandWithReply(_ => stale = true, "show-text", "上一部的提示", "3000");
                if (!old.RequestFrame(false, _ => stale = true))
                    throw new InvalidOperationException("不能发起上一部的截图请求");
                var sw = Stopwatch.StartNew();
                Click(view.NextItemButton);
                await Observe(() => view.Error != null || view.FileIndex == i && view.Controls.IsEnabled &&
                    view.LastSample is { Paused: true } && view.Engine?.Get("audio-out-params/format") != null,
                    $"切换至 {clip.File} 超时");
                if (view.Error != null) throw new InvalidOperationException(view.Error);
                var elapsed = sw.ElapsedMilliseconds;
                var mpv = view.Engine!;
                var frame = new TaskCompletionSource<BitmapSource?>(TaskCreationOptions.RunContinuationsAsynchronously);
                if (!mpv.RequestFrame(false, picture => frame.TrySetResult(picture)))
                    throw new InvalidOperationException("未能提取新画面");
                var pixels = await frame.Task.WaitAsync(TimeSpan.FromSeconds(6));
                Check(mpv != old && old.Get("mpv-version") == null && !old.Command("stop") &&
                    mpv.Video == original && view.Video.Handle == surface && !stale && pixels is { PixelWidth: 224 } &&
                    mpv.Number("width") == clip.Width && mpv.Number("height") == clip.Height &&
                    mpv.Get("video-format") == clip.Codec && mpv.Get("video-params/gamma") == clip.Transfer &&
                    mpv.Get("audio-codec-name") == clip.Audio && mpv.Get("path") == clip.File &&
                    mpv.Get("vo-configured") == "yes" && mpv.Get("af")?.Contains("acompressor") == true,
                    $"{Path.GetFileName(clip.File)} · 原窗口同一视频输出，重读音视频和动态范围，旧命令隔离，{elapsed} ms");
                Check(view.LastSample is { Volume: 37, Paused: true, Rate: 1.25, Muted: true, Position: < .2 } &&
                    mpv.Number("video-rotate") == 0 && mpv.Number("video-zoom") == 0 &&
                    mpv.Number("audio-delay") == 0 && mpv.Number("sub-delay") == 0 && mpv.Number("sub-pos") == 100 &&
                    mpv.Number("secondary-sub-delay") == 0 && mpv.Number("secondary-sub-pos") == 0 &&
                    mpv.Number("sub-scale") == 1.5 && mpv.Number("osd-margin-y") == 16 &&
                    mpv.Get("ab-loop-a") == "no" && mpv.Get("ab-loop-b") == "no",
                    "恢复片头、方向、比例、音画与双字幕校时和循环，保留音量、静音、倍速和字幕大小");
                view.Seek(1.35);
                await Observe(() => view.LastSample is { Paused: true, Position: >= 1.3 and < 1.45 },
                    "新视频无法正常定位");
            }
            Click(view.PlayButton);
            await Until(() => view.LastSample is { Position: > 1.65, Paused: false }, "切回普通视频后无法继续");
        }
        finally { await Close(view); }

        await HandoffFallbackAsync(hdr, avc, AudioMode.Hdmi);
        await HandoffFallbackAsync(avc, hdr, AudioMode.Automatic);
        foreach (int delay in new[] { 0, 3, 16, 38, 57, 100 })
        {
            var player = new PlayerView(new LocalSelection([avc, hdr])) { Silent = true };
            Show(player);
            await Ready(player);
            var before = player.Engine!;
            Click(player.NextItemButton);
            if (delay > 0) await Task.Delay(delay);
            await Close(player);
            Check(player.Engine == null && before.Get("mpv-version") == null && player.Error == null,
                $"换片后等待 {delay} ms 退出，没有启动已关闭的播放器");
        }
    }

    private static async Task HandoffFallbackAsync(string from, string to, AudioMode mode)
    {
        var player = new PlayerView(new LocalSelection([from, to])) { Silent = true };
        player.ApplySettings(new ViewerSettings(Audio: mode));
        Show(player);
        try
        {
            await Ready(player);
            var old = player.Engine!;
            if (mode == AudioMode.Automatic)
            {
                old.Command("set", "force-window", "no");
                await Until(() => old.Get("force-window") == "no", "无法模拟专用输出已经关闭");
            }
            else await Until(() => player.Bitstream, "直通样片未选中直通");
            Click(player.NextItemButton);
            await Until(() => player.FileIndex == 1 && player.LastSample is { Position: > .15 },
                "不能在新内核中打开下一个文件");
            Check(player.Engine!.Video != old.Video && old.Get("mpv-version") == null && player.Error == null,
                mode == AudioMode.Automatic ? "输出不可复用时重新初始化并播放" : "直通时独立初始化下一部");
        }
        finally { await Close(player); }
    }
}
