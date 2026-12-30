using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using Lumora.Windows;
using Lumora.Windows.Playback;

internal static partial class Program
{
    private static void HoverPlayer(PlayerView player, double seconds)
    {
        double x = 6 + Math.Max(0, player.Timeline.ActualWidth - 12) * seconds / player.Timeline.Maximum;
        player.SetPreview(seconds, x);
        player.SeekHint.IsOpen = true;
    }

    private static async Task<BitmapSource> HoverUntilFrame(PlayerView player, double seconds)
    {
        var wait = Stopwatch.StartNew();
        HoverPlayer(player, seconds);
        await Until(() => player.ChapterStill.Source != null || player.IsStopping, $"取图失败，目标 {seconds} 秒", 5200);
        var frame = (BitmapSource)player.ChapterStill.Source;
        Console.WriteLine($"本地预览 · 目标 {seconds:0.0}s，{player.ChapterCaption.Text}，" +
            $"{frame.PixelWidth} × {frame.PixelHeight}，含停留 {wait.ElapsedMilliseconds} ms");
        return frame;
    }

    private static async Task LocalPreviewChecksAsync(string folder)
    {
        var file = Path.Combine(folder, "回看练习.mp4");
        await CheckSpecialFilesAsync(file);
        Check(LocalFiles.CanPreview(file) && !LocalFiles.CanPreview(@"\\example.invalid\movies\video.mp4") &&
            !LocalFiles.CanPreview("https://example.invalid/clip.mp4") && !LocalFiles.CanPreview("C:video.mp4") &&
            !LocalFiles.CanPreview(file + ":part.mp4") && !LocalFiles.CanPreview("C:\\清单.m3u8"),
            "仅在受支持的本地固定磁盘文件取图，拒绝网络、清单、相对路径和其他流");
        var first = await Task.Run(() => MpvEngine.ReadLocalFrame(file, 6.23, StillMode.Ordinary, None));
        var last = await Task.Run(() => MpvEngine.ReadLocalFrame(file, 49.57, StillMode.Ordinary, None));
        Check(first is { Picture.IsFrozen: true } && last is { Picture.IsFrozen: true } &&
            Math.Abs(first.Position - 6.23) < .06 && Math.Abs(last.Position - 49.57) < .06,
            "独立取帧解码出目标时刻的真实画面");
        static byte[] Pixels(BitmapSource source)
        {
            var result = new byte[source.PixelWidth * source.PixelHeight * 4];
            source.CopyPixels(result, source.PixelWidth * 4, 0);
            return result;
        }
        var begin = Pixels(first!.Picture);
        var end = Pixels(last!.Picture);
        Check(begin.Length == 224 * 126 * 4 && !begin.AsSpan().SequenceEqual(end) &&
            begin.Where((_, i) => i % 4 != 3).Distinct().Take(25).Count() > 20,
            "不同时刻的 224 × 126 画面内容不同");
        var player = new PlayerView(new LocalSelection([file, file])) { Silent = true };
        player.ApplySettings(new ViewerSettings());
        var host = player.Standalone();
        Show(host);
        try
        {
            await Ready(player);
            Click(player.PlayButton);
            await Until(() => player.LastSample?.Paused == true, "等待暂停");
            var start = player.LastSample!.Position;
            var engine = player.Engine;
            for (int i = 0; i < 55; i++) HoverPlayer(player, i);
            player.SeekHint.IsOpen = false;
            await Task.Delay(350);
            Check(player.LocalReads == 0 && player.ChapterStill.Source == null && !player.HoverMark.IsVisible,
                "快速扫过和离开不启动第二个解码器，隐藏定位指示");
            var frame = await HoverUntilFrame(player, 49.57);
            Check(player.LocalReads == 1 && player.PositionHint.Text == "00:49" &&
                Pixels(frame).AsSpan().SequenceEqual(end) && player.HoverMark.IsVisible &&
                Math.Abs(player.TimeAt(player.HoverOffset.X + 1.5) - 49.57) < .05,
                "进度条预览和指示线命中未播放位置的同一画面");
            await CapturePlayer(player, "local-preview");
            Check(player.Engine == engine && player.LastSample.Paused && Math.Abs(player.LastSample.Position - start) < .01 &&
                player.HistoryFrames.Count == 0, "不更改主内核、暂停位置或回看缓存");
            HoverPlayer(player, 7);
            Check(player.ChapterStill.Source == null, "切换指向时不短暂展示错误位置的旧帧");
            HoverPlayer(player, 49.59);
            Check(player.ChapterStill.Source == frame && player.LocalReads == 1, "同秒再次悬停复用缓存，不增加解码");
            HoverPlayer(player, 11.3);
            DeactivateWindow(host);
            await Task.Delay(310);
            Check(!player.SeekHint.IsOpen && player.ChapterStill.Source == null && player.LocalReads == 1,
                "窗口失焦时取消待取图片并收起提示，恢复悬停后按需读取");
            for (int i = 1; i < 26; i++) await HoverUntilFrame(player, i + .3);
            Check(player.LocalStillCount == 24 && player.LocalReads == 26, "滚动访问 26 个位置，最多缓存 24 张图");
            HoverPlayer(player, 1.4);
            Check(player.ChapterStill.Source == null, "持续滚动时按写入顺序淘汰早期画面");
            HoverPlayer(player, 24.4);
            Check(player.ChapterStill.Source != null && player.LocalReads == 26, "最近取出的画面不受字典槽位复用影响");
            HoverPlayer(player, 40);
            host.WindowState = WindowState.Minimized;
            await Task.Delay(270);
            Check(!player.SeekHint.IsOpen && player.ChapterStill.Source == null && player.LocalReads == 26,
                "最小化立即取消延迟取图和悬浮提示");
            host.WindowState = WindowState.Normal;
            player.SetLocalPreview(false);
            HoverPlayer(player, 40);
            await Task.Delay(350);
            Check(player.ChapterStill.Source == null && player.LocalStillCount == 0 && player.LocalReads == 26 &&
                player.PositionHint.Text == "00:40", "关闭后清空图片且保留进度时间");
            player.SetLocalPreview(true);
            await HoverUntilFrame(player, 64.92);
            HoverPlayer(player, 44);
            Click(player.NextItemButton);
            await Until(() => player.FileIndex == 1 && player.LastSample is { Paused: true }, "换片失败");
            await Task.Delay(320);
            Check(player.ChapterStill.Source == null && player.LocalStillCount == 0 && !player.ReadingLocal,
                "即使文件名相同，换片也不继承图片或迟到的任务");
            await HoverUntilFrame(player, 11.25);
            await Close(player);
            Check(player.LocalStillCount == 0 && player.ChapterStill.Source == null && !player.ReadingLocal,
                "关闭后不残留内存图片和文件读取");
        }
        finally { if (!player.IsStopping) await Close(player); }

        ViewerSettings? edited = null;
        var form = new SettingsPane(new ViewerSettings(), null, value => edited = value, null);
        form.LocalPreview.IsChecked = false;
        Click(form.Save);
        Check(edited is { LocalPreview: false, PreviewFrames: false }, "可独立关闭本地悬停预览，不影响回看采集偏好");
    }

    private static async Task CheckSpecialFilesAsync(string file)
    {
        var dir = Directory.CreateTempSubdirectory("lumora-portrait-");
        try
        {
            var broken = Path.Combine(dir.FullName, "损坏.mp4");
            File.WriteAllText(broken, "测试无效视频");
            Check(await Task.Run(() => MpvEngine.ReadLocalFrame(broken, 0, StillMode.Ordinary, None)) == null,
                "损坏文件无法取图时安全回退");
            var portrait = Path.Combine(dir.FullName, "竖屏.mp4");
            var rotated = Path.Combine(dir.FullName, "手机方向.mp4");
            async Task Sample(params string[] arguments)
            {
                var start = new ProcessStartInfo("ffmpeg") { UseShellExecute = false, CreateNoWindow = true };
                foreach (var arg in new[] { "-v", "error", "-nostdin" }.Concat(arguments)) start.ArgumentList.Add(arg);
                using var process = Process.Start(start)!;
                await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));
                if (process.ExitCode != 0) throw new InvalidOperationException("无法生成竖屏样片");
            }
            await Sample("-f", "lavfi", "-i", "testsrc2=s=360x640:r=24:d=3", "-c:v", "libx264", "-an", portrait);
            await Sample("-display_rotation:v", "90", "-i", file, "-t", "3", "-c:v", "copy", "-an", rotated);
            foreach (var name in new[] { portrait, rotated })
            {
                var picture = await Task.Run(() => MpvEngine.ReadLocalFrame(name, 1.5, StillMode.Ordinary, None));
                Check(picture?.Picture is { PixelHeight: 126, PixelWidth: >= 69 and <= 72 },
                    $"{Path.GetFileName(name)} 兼容原始竖屏或旋转元数据，保持纵横比");
            }
        }
        finally { dir.Delete(true); }
    }

    private static async Task LocalPreviewCostAsync(string folder)
    {
        var file = Path.Combine(folder, "HEVC10-High.mkv");
        var player = new PlayerView(file) { Silent = true };
        player.ApplySettings(new ViewerSettings());
        Show(player);
        try
        {
            await Ready(player);
            var engine = player.Engine!;
            var basePosition = player.LastSample!.Position;
            var drops = engine.Number("frame-drop-count");
            var decode = engine.Number("decoder-frame-drop-count");
            using var process = Process.GetCurrentProcess();
            var cpu = process.TotalProcessorTime;
            var timer = Stopwatch.StartNew();
            foreach (double position in new[] { 3.0, 26.5, 8.1, 35.5, 16.7, 12.2 })
            {
                var frame = await HoverUntilFrame(player, position);
                Check(frame is { PixelWidth: <= 224, PixelHeight: <= 126, IsFrozen: true } &&
                    player.Engine == engine && player.LastSample is { Paused: false } &&
                    player.LastSample.Position - basePosition < timer.Elapsed.TotalSeconds + .45, $"4K 预览 {position:0.0} 秒时正常播放");
                player.SeekHint.IsOpen = false;
                await Task.Delay(160);
            }
            Console.WriteLine($"4K 预览 · 读取 {player.LocalReads} 张，耗时 {timer.ElapsedMilliseconds} ms，" +
                $"进程 CPU {(process.TotalProcessorTime - cpu).TotalMilliseconds:F0} ms，" +
                $"显示掉帧 {engine.Number("frame-drop-count") - drops}，解码掉帧 {engine.Number("decoder-frame-drop-count") - decode}");
            Check(player.LocalReads == 6 && player.LastSample!.Position > basePosition + 2, "高码率视频连续取图期间主视频保持前进");
            HoverPlayer(player, 33);
            await Until(() => player.LocalReads > 6, "待取消帧未开始");
            HoverPlayer(player, 5);
            await Until(() => player.LocalReads > 7 && player.ChapterStill.Source != null, "快速切换后的第二次取图未完成");
            Check(player.PositionHint.Text == "00:05" && player.ChapterCaption.Text.Contains("00:04"),
                "取图中移动指针，旧结果无法覆盖新位置");
            HoverPlayer(player, 29);
            await Until(() => player.LocalReads > 8, "最后一帧未开始");
            await Close(player);
            Check(!player.ReadingLocal && player.LocalStillCount == 0, "4K 取帧中关闭可以取消并释放预览");
        }
        finally { if (!player.IsStopping) await Close(player); }
        await FinePreview4KAsync(folder);
        await KeyPreviewAV1Async(folder);
        await UltraPreviewAsync(folder);
    }
}
