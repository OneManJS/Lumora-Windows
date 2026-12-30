using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Lumora.Windows;
using Lumora.Windows.Playback;
using Lumora.Windows.Server;

internal static partial class Program
{
    private static async Task PrebufferChecksAsync(string folder)
    {
        Check(PlayerView.BufferGoal(PrebufferMode.Stable, false, true) == 0 &&
            PlayerView.BufferGoal(PrebufferMode.Stable, true, false) == 0 &&
            PlayerView.BufferGoal(PrebufferMode.Fast, false, false) == 0, "房间、本地与快速模式不增加开播等待");
        string file = Path.Combine(folder, "HEVC10-High.mkv");
        using var network = new NetworkFixture(file);
        using var client = new LibraryClient(new Uri("http://example.invalid/"), "windows-prebuffer", network);
        await client.LoginAsync("a", "test", None);
        var movie = JsonSerializer.Deserialize<MediaItem>("""{"Id":"preview","Type":"Movie","Name":"开播预缓冲 · 4K 原画"}""")!;
        int index = 0;
        PlayerView Start(PrebufferMode mode, NetworkMode memory = NetworkMode.Balanced)
        {
            var target = new PlaybackTarget(movie with { Id = $"preview{++index}" }, null);
            var player = new PlayerView(client, target, 0) { Silent = true };
            player.ApplySettings(new ViewerSettings(Network: memory));
            player.Prebuffer = mode;
            network.Bytes = 0;
            network.Latency.Restart();
            Show(player);
            return player;
        }

        async Task HoldAsync(PlayerView player)
        {
            // 只传足以解出首帧、但不足以覆盖三秒的数据，预缓冲阶段才允许跳过。
            await Observe(() => network.Bytes >= 18 * 1048576 || player.Error != null, "预缓存未收到数据");
            network.Stall = true;
            Console.WriteLine($"预读 · {network.Latency.ElapsedMilliseconds} ms 限流，累计 {network.Bytes / 1048576d:0.0} MiB");
            await Observe(() => player.SkipOpening.IsVisible && !player.OpeningProgress.IsIndeterminate &&
                player.OpeningProgress.Value is > 0 and < 1, "未看到可以跳过的预读进度");
            Check(player.Loading.IsVisible && player.LoadingText.Text.Contains("预缓冲") &&
                player.Engine?.Get("pause") == "yes" && player.LastSample == null,
                $"预读中不空走、不确认观看进度，{network.Latency.ElapsedMilliseconds} ms");
        }

        async Task FinishAsync(PlayerView player)
        {
            network.Stall = false;
            if (!player.Finished.IsCompleted) await Close(player);
        }

        bool Report(PlayerView player, string text) => SignalFields(player).Any(row => row.Value.Text.Contains(text));

        var full = Start(PrebufferMode.Stable);
        try
        {
            await HoldAsync(full);
            Capture(full, "prebuffer");
            var elapsed = Stopwatch.StartNew();
            network.Stall = false;
            await Ready(full);
            var mpv = full.Engine!;
            double ahead = mpv.Number("demuxer-cache-duration");
            Check(ahead >= 2.8 && mpv.Get("pause") == "no" && !full.Loading.IsVisible,
                $"恢复供流后 {elapsed.ElapsedMilliseconds} ms 自动开播，已预读 {ahead:0.00} 秒");
            Click(full.InfoButton);
            await Observe(() => mpv.Cache is { ForwardBytes: > 0, TotalBytes: > 0, RewindSeconds: > 0 },
                "未获取内核前向字节、总占用和可回看区间");
            Check(mpv.Cache!.TotalBytes >= mpv.Cache.ForwardBytes && Report(full, "已预读 3 秒"),
                $"实际缓存 {mpv.Cache.TotalBytes / 1048576d:0.0} MiB，可回看约 {mpv.Cache.RewindSeconds:0.#} 秒");
            full.StatsPanel.ScrollToEnd();
            await CapturePlayer(full, "prebuffer-stats");
            Click(full.More);
            full.OptionScroll.ScrollToEnd();
            Button Mode(PrebufferMode mode) => full.OptionRows.Children.OfType<Panel>()
                .SelectMany(row => row.Children.OfType<Button>()).Single(b => b.Tag as string == NetworkBuffer.PrebufferName(mode));
            var change = Mode(PrebufferMode.Short);
            // 同一次消息循环里新建的按钮还没完成布局，先按真实点击条件确认按钮已进入视口。
            await Observe(() => change.IsVisible && change.ActualWidth > 0 &&
                change.TranslatePoint(new Point(0, change.ActualHeight), full.OptionScroll).Y <= full.OptionScroll.ActualHeight &&
                change.TranslatePoint(new Point(0, 0), full.OptionScroll).Y >= 0, "滚动到末尾后预缓冲按钮未完整显示");
            Click(change);
            Check(full.Prebuffer == PrebufferMode.Short && full.Engine == mpv && full.SkipOpening.Visibility != Visibility.Visible,
                "播放中修改预缓冲策略不重启内核、不打断当前片段");
            await CapturePlayer(full, "prebuffer-options");
        }
        finally { await FinishAsync(full); }

        var jump = Start(PrebufferMode.Stable);
        try
        {
            await HoldAsync(jump);
            var clock = Stopwatch.StartNew();
            Click(jump.SkipOpening);
            await Ready(jump);
            Check(clock.ElapsedMilliseconds < 1500 && jump.Engine!.Number("demuxer-cache-duration") < 3,
                $"用户跳过预缓冲后 {clock.ElapsedMilliseconds} ms 开播，不等待更多数据");
        }
        finally { await FinishAsync(jump); }

        var timeout = Start(PrebufferMode.Stable);
        try
        {
            await HoldAsync(timeout);
            var clock = Stopwatch.StartNew();
            await Ready(timeout);
            Click(timeout.InfoButton);
            Check(clock.ElapsedMilliseconds < 5700 && timeout.Engine!.Get("pause") == "no" && Report(timeout, "达到 5 秒等待上限"),
                $"预缓冲过程中供流中断，{clock.ElapsedMilliseconds} ms 后使用已有数据播放");
        }
        finally { await FinishAsync(timeout); }

        var cancel = Start(PrebufferMode.Stable);
        try
        {
            await HoldAsync(cancel);
            Click(cancel.CancelOpening);
            await cancel.Finished.WaitAsync(TimeSpan.FromSeconds(3));
            Check(cancel.Engine == null && cancel.LastSample == null && !cancel.Completed && cancel.Error == null,
                "预缓冲中取消释放内核，不写入进度");
        }
        finally { await FinishAsync(cancel); }

        var shortWait = Start(PrebufferMode.Short);
        try
        {
            await Ready(shortWait);
            var seconds = shortWait.Engine!.Number("demuxer-cache-duration");
            Check(seconds >= .85, $"短预缓冲起播时约有 {seconds:0.00} 秒可播放");
        }
        finally { await FinishAsync(shortWait); }

        var small = Start(PrebufferMode.Stable, NetworkMode.Economy);
        try
        {
            await Ready(small);
            Click(small.InfoButton);
            Check(small.Engine!.Number("demuxer-max-bytes") == 32 * 1048576 && Report(small, "已读满可用缓存"),
                $"省流量档在预读达到容量上限时提前播放，耗时 {network.Latency.ElapsedMilliseconds} ms");
        }
        finally { await FinishAsync(small); }

        var local = new PlayerView(Path.Combine(folder, "AVC.mp4")) { Silent = true, Prebuffer = PrebufferMode.Stable };
        Show(local);
        try
        {
            await Ready(local);
            Check(local.Engine!.Get("pause") == "no" && !local.SkipOpening.IsVisible &&
                local.OpeningProgress.IsIndeterminate, "本地文件忽略预缓冲偏好，直接开播");
        }
        finally { await FinishAsync(local); }
    }
}
