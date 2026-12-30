using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using Lumora.Windows;
using Lumora.Windows.Playback;

internal static partial class Program
{
    // 与下方每 675 毫秒强制取帧的压力测试分开。这里走用户开关和播放器正常调度，比较同一段视频。
    private static async Task FrameLiveAsync(string folder)
    {
        foreach (bool enabled in new[] { false, true })
        {
            var player = new PlayerView(Path.Combine(folder, "HEVC10-High.mkv")) { Silent = true };
            player.ApplySettings(new ViewerSettings(PreviewFrames: enabled));
            var host = player.Standalone();
            Show(host);
            try
            {
                await Ready(player);
                var mpv = player.Engine!;
                await Until(() => mpv.Number("width") == 3840 && player.LastSample?.Position > .15, "4K 播放未开始");
                var first = player.LastSample!.Position;
                double display = mpv.Number("frame-drop-count"), decode = mpv.Number("decoder-frame-drop-count");
                using var process = Process.GetCurrentProcess();
                var cpu = process.TotalProcessorTime;
                var cost = Stopwatch.StartNew();
                await Until(() => player.LastSample.Position >= 15, "4K 播放未通过第 15 秒", 24000);
                var count = player.HistoryFrames.Count;
                Console.WriteLine($"实播 · {(enabled ? "开启" : "关闭")}，首样本 {first:F3} 秒，" +
                    $"实耗 {cost.ElapsedMilliseconds} ms，进程 CPU {(process.TotalProcessorTime - cpu).TotalMilliseconds:F0} ms，" +
                    $"采集 {count} 张，显示掉帧 {mpv.Number("frame-drop-count") - display}，" +
                    $"解码掉帧 {mpv.Number("decoder-frame-drop-count") - decode}，{mpv.Get("hwdec-current")}");
                Check(player.Error == null && !player.LastSample.Paused && (enabled ? count is >= 1 and <= 3 : count == 0),
                    enabled ? "4K 回看按播放进度有界采样" : "默认偏好不开启 4K 取帧");
                if (!enabled) continue;
                host.WindowState = WindowState.Minimized;
                await Until(() => player.LastSample.Position >= 22, "最小化时未继续播放");
                Check(player.HistoryFrames.Count == count && player.HistoryFrames.Nearby(21, 1.5) == null,
                    "最小化期间进度继续前进但不采集画面");
                host.WindowState = WindowState.Normal;
                await Until(() => player.HistoryFrames.Count > count, "还原后没有恢复采样", 18500);
                var now = player.LastSample.Position;
                var near = player.HistoryFrames.Nearby(now);
                Check(near != null && near.Picture.IsFrozen && near.Picture.PixelWidth <= 224 &&
                      near.Picture.PixelHeight <= 126 && !player.Completed,
                    "还原后 4K 缩略图匹配当前位置并受尺寸限制");
                await Close(player);
                Check(player.HistoryFrames.Count == 0, "正常退出后清空当前 4K 画面记录");
            }
            finally { if (!player.IsStopping) await Close(player); }
        }
    }

    private static async Task FrameCostAsync(string folder)
    {
        var player = new PlayerView(Path.Combine(folder, "HEVC10-High.mkv")) { Silent = true };
        var host = player.Standalone();
        Show(host);
        try
        {
            await Ready(player);
            var mpv = player.Engine!;
            await Until(() => mpv.Number("width") == 3840 && mpv.Number("time-pos") > 1, "4K 音视频未就绪");
            Console.WriteLine($"实测 · {mpv.Get("width")}×{mpv.Get("height")} / {mpv.Get("hwdec-current")}，{player.Video.ActualWidth}×{player.Video.ActualHeight} 窗口");
            using var process = Process.GetCurrentProcess();
            foreach (int variant in new[] { 0, 1, 2, 2, 1, 0 })
            {
                double dropped = mpv.Number("frame-drop-count"), skipped = mpv.Number("decoder-frame-drop-count");
                var cpu = process.TotalProcessorTime;
                var heap = GC.GetTotalAllocatedBytes(true);
                var timer = Stopwatch.StartNew();
                var times = new List<double>();
                for (int n = 0; n < 8; n++)
                {
                    if (variant != 0)
                    {
                        var start = timer.Elapsed.TotalMilliseconds;
                        var received = new TaskCompletionSource<BitmapSource?>(TaskCreationOptions.RunContinuationsAsynchronously);
                        if (!mpv.RequestFrame(variant == 1, image => received.TrySetResult(image)))
                            throw new InvalidOperationException("取帧命令未发出");
                        if (mpv.RequestFrame(false, _ => { })) throw new InvalidOperationException("重复提交取帧命令");
                        var result = await received.Task.WaitAsync(TimeSpan.FromSeconds(2));
                        if (result is not { IsFrozen: true, PixelWidth: <= 224, PixelHeight: <= 126 })
                            throw new InvalidOperationException($"未取得内存缩略图 {variant}");
                        times.Add(timer.Elapsed.TotalMilliseconds - start);
                    }
                    await Task.Delay(Math.Max(1, (int)(675 * (n + 1) - timer.Elapsed.TotalMilliseconds)));
                }
                var elapsed = timer.Elapsed.TotalMilliseconds;
                Console.WriteLine($"取帧 · {new[] { "基线", "窗口", "原帧" }[variant]} {elapsed:F0} ms，" +
                    $"进程 CPU {(process.TotalProcessorTime - cpu).TotalMilliseconds:F0} ms，" +
                    $"托管分配 {(GC.GetTotalAllocatedBytes(true) - heap) / 1024} KiB，" +
                    $"显示掉帧 {mpv.Number("frame-drop-count") - dropped}，解码掉帧 {mpv.Number("decoder-frame-drop-count") - skipped}，" +
                    $"含事件轮询平均 {times.DefaultIfEmpty().Average():F1} / 最大 {times.DefaultIfEmpty().Max():F1} ms");
            }
            Check(player.Error == null, "4K 连续采样未中断播放或重复入队");
        }
        finally { await Close(player); }
    }
}
