using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using Lumora.Windows;
using Lumora.Windows.Playback;

internal static partial class Program
{
    private static async Task FinePreview4KAsync(string folder)
    {
        if (Environment.ProcessorCount < 4 || !PreviewBudget.Available(StillMode.Fine4K))
        {
            Console.WriteLine("当前系统余量不足，略过 4K 暂停精调实帧测试。");
            return;
        }
        // 同一秒的两个画面都落在 12 秒关键帧之后，验证精调时不会复用普通悬停图。
        var file = Path.Combine(folder, "HEVC10-High.mkv");
        var player = new PlayerView(file) { Silent = true };
        player.ApplySettings(new ViewerSettings(LocalPreview: true, PreviewFrames: false));
        Show(player);
        try
        {
            await Ready(player);
            Click(player.PlayButton);
            await Until(() => player.LastSample?.Paused == true, "4K 精调测试未暂停");
            var engine = player.Engine!;
            var before = engine.Number("time-pos");
            var coarse = await HoverUntilFrame(player, 12.65);
            Check(player.ChapterCaption.Text.StartsWith("关键帧") && player.ChapterCaption.Text.Contains("00:12."),
                "4K 同秒关键帧也标明实际取图时间");
            var width = player.Timeline.ActualWidth;
            var duration = player.Timeline.Maximum;
            var start = new Point(6 + 12.24 / duration * (width - 12), 12);
            var drag = new TimelineScrub(duration, width, before, start, true);
            var middle = new Point(start.X + .5 / drag.SecondsPerTick * TimelineScrub.TickWidth, 12);
            var watch = Stopwatch.StartNew();
            int reads = player.LocalReads;
            player.BeginScrub(start, true);
            Check(player.Timeline.IsMouseCaptured && player.ChapterStill.Source == null,
                "4K 普通悬停图不会冒充当前精调图");
            async Task<BitmapSource> Frame(double target, int count)
            {
                await Until(() => player.ChapterStill.Source != null && player.LocalReads == reads + count &&
                    !player.ReadingLocal, $"4K 精调无法取图，目标 {target:F2}", 5400);
                string text = player.ChapterCaption.Text;
                double actual = text.StartsWith("预览帧") ? PlayerView.ParseTime(text[3..], duration) ?? -1 : -1;
                Check(Math.Abs(actual - target) < .085 && Math.Abs(engine.Number("time-pos") - before) < .05 &&
                    player.LastSample?.Paused == true && player.Engine == engine,
                    $"4K 精调目标 {target:F2} 秒，取帧 {actual:F3} 秒，含停留 {watch.ElapsedMilliseconds} ms，正片不动");
                return player.ChapterStill.Source as BitmapSource ?? throw new InvalidDataException("精调图已消失");
            }
            var first = await Frame(12.24, 1);
            watch.Restart();
            player.MoveScrub(middle, true);
            var second = await Frame(12.74, 2);
            Check(!PreviewPixels(first).SequenceEqual(PreviewPixels(second)) &&
                !PreviewPixels(first).SequenceEqual(PreviewPixels(coarse)), "同秒内两个位置的实帧与近处关键帧均不同");
            await CapturePlayer(player, "fine-preview-4k");
            watch.Restart();
            player.MoveScrub(new Point(middle.X + .05 / drag.SecondsPerTick * TimelineScrub.TickWidth, 12), true);
            var next = await Frame(12.79, 3);
            Check(!PreviewPixels(second).SequenceEqual(PreviewPixels(next)),
                "相隔 50 毫秒的两个精调目标不复用过期画面");
            player.MoveScrub(start, true);
            Check(player.ChapterStill.Source == first && player.LocalReads == reads + 3,
                "返回上一精调刻度复用缩略图，不再解码");
            SendKey(player, Key.Escape);
            HoverPlayer(player, 12.65);
            Check(player.ChapterStill.Source == coarse && player.LocalReads == reads + 3 &&
                !player.Timeline.IsMouseCaptured && Math.Abs(engine.Number("time-pos") - before) < .05,
                "退出精调保留正片进度和同秒普通悬停图");
            player.SeekHint.IsOpen = false;
            var later = new Point(6 + 21.94 / duration * (width - 12), 12);
            player.BeginScrub(later, true);
            await Until(() => player.LocalReads == reads + 4, "未开始远端 4K 精调取图");
            SendKey(player, Key.Escape);
            await Until(() => !player.ReadingLocal, "取消精调后内核未停止");
            Check(!player.SeekHint.IsOpen && !player.Timeline.IsMouseCaptured &&
                player.ChapterStill.Source == null && player.LastSample?.Paused == true,
                "4K 精调期间取消，不显示迟到的结果");
        }
        finally { await Close(player); }
    }

    private static async Task KeyPreviewAV1Async(string folder)
    {
        var file = Path.Combine(folder, "matrix", "AV1-4K60.mkv");
        if (!File.Exists(file) || !PreviewBudget.Available(StillMode.Fine4K)) return;
        foreach (double time in new[] { 4.83, 12.18, 18.79 })
        {
            var baseline = await Task.Run(() => MpvEngine.ReadLocalFrame(file, time, StillMode.Key, None));
            var reduced = await Task.Run(() => MpvEngine.ReadLocalFrame(file, time, StillMode.KeyAv1, None));
            Check(baseline != null && reduced != null && baseline.Position == reduced.Position &&
                Math.Abs(reduced.Position - time) < 1 &&
                PreviewPixels(baseline.Picture).SequenceEqual(PreviewPixels(reduced.Picture)),
                $"4K60 AV1 · {time:F2} 秒 · 精简解码与常规关键帧取图的时间和逐像素对照一致");
        }
    }

    private static async Task UltraPreviewAsync(string folder)
    {
        StillMode Select(bool paused, string? hw, string? format, string codec = "hevc", int width = 7680,
            int height = 4320, int processors = 8, bool fine = false) =>
            PreviewBudget.Choose(width, height, fine, paused, codec, hw, format, processors);
        Check(Select(true, "d3d11va", "p010") == StillMode.Key8K &&
            Select(true, "d3d11va", "nv12", width: 4320, height: 7680, fine: true) == StillMode.Key8K &&
            Select(false, "d3d11va", "p010") == StillMode.None && Select(true, "no", "yuv420p10") == StillMode.None &&
            Select(true, "d3d11va", "p010", "av1") == StillMode.None &&
            Select(true, "d3d11va", "p010", processors: 4) == StillMode.None &&
            Select(true, "d3d11va", "p016") == StillMode.None && Select(true, "d3d11va", "p010", width: 9000) == StillMode.None,
            "超大画面只在暂停、常见 HEVC 直解和处理器条件满足时允许独立预览");
        Check(Select(true, "no", "yuv420p", width: 3840, height: 2160, fine: true) == StillMode.Fine4K &&
            Select(false, "no", "yuv420p", width: 3840, height: 2160, fine: true) == StillMode.Key &&
            Select(true, "no", "yuv420p", "vvc", 3840, 2160, fine: true) == StillMode.Key,
            "4K 暂停精调和播放中悬停采用不同取帧开销");
        const ulong gib = 1024ul * 1024 * 1024;
        Check(PreviewBudget.Enough(StillMode.Key8K, 78, 3 * gib, 4 * gib) &&
            !PreviewBudget.Enough(StillMode.Key8K, 90, 9 * gib, 12 * gib) &&
            !PreviewBudget.Enough(StillMode.Key8K, 60, 2 * gib, 4 * gib) &&
            !PreviewBudget.Enough(StillMode.Fine4K, 42, 4 * gib, gib) &&
            !PreviewBudget.Enough(StillMode.Fine4K, 42, gib, 4 * gib),
            "分别检查物理内存、可提交余量和整机内存压力");
        var file = Path.Combine(folder, "matrix", "HEVC-8K.mkv");
        if (!File.Exists(file)) return;
        var player = new PlayerView(file) { Silent = true };
        player.ApplySettings(new ViewerSettings(LocalPreview: true, PreviewFrames: false));
        Show(player);
        try
        {
            await Ready(player);
            var engine = player.Engine!;
            HoverPlayer(player, 12.4);
            await Task.Delay(850);
            Check(player.LocalReads == 0 && player.ChapterStill.Source == null && player.LastSample is { Paused: false },
                "播放 8K 时不另开解码任务");
            player.SeekHint.IsOpen = false;
            Click(player.PlayButton);
            await Until(() => player.LastSample?.Paused == true, "8K 预览测试未能暂停");
            if (engine.Get("hwdec-current") != "d3d11va" || Environment.ProcessorCount < 8 ||
                !PreviewBudget.Available(StillMode.Key8K))
            {
                Console.WriteLine("本机 8K 预览条件未满足，保留时间提示。");
                return;
            }
            double before = engine.Number("time-pos");
            for (int i = 0; i < 6; i++)
            {
                HoverPlayer(player, 4.0 + i);
                await Task.Delay(35);
            }
            player.SeekHint.IsOpen = false;
            await Task.Delay(540);
            Check(player.LocalReads == 0, "快速掠过 8K 时间轴不启动解码");
            var picture = await HoverUntilFrame(player, 12.4);
            var reference = await Task.Run(() => MpvEngine.ReadLocalFrame(file, 12.4, StillMode.Key, None));
            Check(reference != null && Math.Abs(reference.Position - 12) < .1 &&
                PreviewPixels(reference.Picture).SequenceEqual(PreviewPixels(picture)) &&
                ReferenceEquals(player.Engine, engine) && player.LastSample?.Paused == true &&
                Math.Abs(engine.Number("time-pos") - before) < .05, "暂停时取得正确的 8K 关键帧，正片与时钟保持原状");
            HoverPlayer(player, 12.8);
            Check(player.LocalReads == 1 && ReferenceEquals(player.ChapterStill.Source, picture) &&
                player.ChapterCaption.Text.StartsWith("关键帧") && player.ChapterCaption.Text.Contains("00:12."),
                "8K 同秒命中已有预览并标注关键帧时间");
            await CapturePlayer(player, "ultra-preview");
            HoverPlayer(player, 4.8);
            await Until(() => player.LocalReads > 1, "未开始第二张 8K 预览");
            Click(player.PlayButton);
            await Until(() => !player.ReadingLocal && player.LastSample?.Paused == false, "8K 恢复播放后独立取帧仍未退出");
            Check(player.ChapterStill.Source == null && player.LocalStillCount == 1 && player.LocalReads == 2,
                "恢复播放时取消未完成的 8K 取图，保留已缓存的缩略图");
            Click(player.PlayButton);
            await Until(() => player.LastSample?.Paused == true, "8K 取消预览测试未能暂停");
            HoverPlayer(player, 4.8);
            await Until(() => player.LocalReads > 2, "再次暂停后无法重新取图");
            player.SetLocalPreview(false);
            await Until(() => !player.ReadingLocal, "8K 取消后没有停止独立取帧");
            Check(player.ChapterStill.Source == null && player.LocalStillCount == 0, "关闭 8K 预览会清空缩略图且不回填");
        }
        finally { await Close(player); }
    }

    private static byte[] PreviewPixels(BitmapSource source)
    {
        if (source.PixelWidth > 224 || source.PixelHeight > 126 || !source.IsFrozen)
            throw new InvalidDataException("缩略图超出预览范围");
        var pixels = new byte[source.PixelWidth * source.PixelHeight * 4];
        source.CopyPixels(pixels, source.PixelWidth * 4, 0);
        return pixels;
    }
}
