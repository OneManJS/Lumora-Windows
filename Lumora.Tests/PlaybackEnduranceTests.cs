using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Lumora.Windows;
using Lumora.Windows.Playback;

internal static partial class Program
{
    [DllImport("user32.dll")]
    private static extern uint GetGuiResources(nint process, uint kind);

    private sealed record Resources(int Windows, int Players, int Engines, int Handles, uint Gdi, uint User,
        long Private, long Managed);

    private static async Task EnduranceAsync(string folder)
    {
        const int batches = 8, visits = 5;
        var file = Path.Combine(folder, "回看练习.mp4");
        var watch = Stopwatch.StartNew();
        var windows = new List<WeakReference>();
        var players = new List<WeakReference>();
        var engines = new List<WeakReference>();
        var resources = new List<Resources>();
        var switchMs = new List<double>();
        for (int i = 1; i <= batches; i++)
        {
            await RunPlaybackBatch(file, visits, windows, players, engines, switchMs);
            // 跨过 WPF 资源清理和异步关闭回调，避免把刚关闭的最后一个窗口当作泄漏。
            await Application.Current.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            await Task.Delay(200);
            var current = InspectPlayerResources(windows, players, engines);
            resources.Add(current);
            Console.WriteLine($"第 {i} 轮 · 存活窗口 / 播放器 / 内核 {current.Windows} / {current.Players} / {current.Engines}，" +
                $"句柄 {current.Handles}，GDI {current.Gdi}，USER {current.User}，" +
                $"专用内存 {current.Private / 1048576d:F1} MiB，托管堆 {current.Managed / 1048576d:F1} MiB");
        }
        switchMs.Sort();
        var median = (switchMs[(switchMs.Count - 1) / 2] + switchMs[switchMs.Count / 2]) / 2;
        Console.WriteLine($"切换 · {switchMs.Count} 次，中位数 {median:F0} ms，" +
            $"P95 {switchMs[(int)Math.Ceiling(switchMs.Count * .95) - 1]:F0} ms，最大 {switchMs[^1]:F0} ms，" +
            $"全程 {watch.Elapsed.TotalSeconds:F1} 秒");
        Check(switchMs.Count == batches * (visits - 1) && engines.Count == visits * batches,
            "八次打开及关闭，四十次解码和三十二次连续切换均完成，切换保留原视频句柄与暂停状态");
        Check(resources[^1] is { Windows: <= 1, Players: <= 1, Engines: <= 1 },
            "经历多轮换片与关闭后，旧窗口、播放器和内核没有逐轮残留");
        var warm = resources[1];
        var end = resources[^1];
        Check(end.Handles <= warm.Handles + 36 && end.User <= warm.User + 12 && end.Gdi <= warm.Gdi + 12,
            "与第二轮预热后相比，进程句柄和窗口绘制资源未出现持续大量增长");
    }

    private static Resources InspectPlayerResources(List<WeakReference> windows, List<WeakReference> players,
        List<WeakReference> engines)
    {
        // 仅测试进程进行回收。专用内存含显卡驱动与系统分配器的高水位，记录趋势而不硬编码机型相关阈值。
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        int Living(List<WeakReference> items) => items.Count(item => item.IsAlive);
        using var process = Process.GetCurrentProcess();
        return new Resources(Living(windows), Living(players), Living(engines), process.HandleCount,
            GetGuiResources(process.Handle, 0), GetGuiResources(process.Handle, 1), process.PrivateMemorySize64,
            GC.GetTotalMemory(false));
    }

    private static async Task RunPlaybackBatch(string file, int visits, List<WeakReference> windows,
        List<WeakReference> players, List<WeakReference> engines, List<double> switchMs)
    {
        var view = new PlayerView(new LocalSelection(Enumerable.Repeat(file, visits).ToArray())) { Silent = true };
        view.ApplySettings(new ViewerSettings(Speed: 1.25));
        var host = view.Standalone();
        windows.Add(new WeakReference(host));
        players.Add(new WeakReference(view));
        Show(host);
        try
        {
            await Ready(view);
            Click(view.PlayButton);
            await Until(() => view.LastSample is { Paused: true }, "连续测试初次暂停失败");
            var handle = view.Video.Handle;
            engines.Add(new WeakReference(view.Engine!));
            for (int i = 1; i < visits; i++)
            {
                view.Seek(i * 3.5);
                await Until(() => view.LastSample is { Paused: true } at && Math.Abs(at.Position - i * 3.5) < .08,
                    "换片前的精确定位失败");
                SendKey(view, Key.W);
                if (!view.OptionsPanel.IsVisible) Click(view.More);
                await Until(() => view.OptionsPanel.IsVisible, "播放设置未打开");
                var old = view.Engine!;
                var timer = Stopwatch.StartNew();
                Click(view.NextItemButton);
                await Observe(() => view.FileIndex == i && view.LastSample is { Paused: true, Position: < .4 } &&
                    view.Controls.IsEnabled, "切换后未在下一文件的开头保持暂停");
                switchMs.Add(timer.Elapsed.TotalMilliseconds);
                if (view.Error != null || view.Engine == null || view.Engine == old || old.Get("mpv-version") != null ||
                    view.Engine.Video != old.Video || view.Video.Handle != handle ||
                    view.LastSample!.Rate != 1.25 || view.LocalStillCount != 0 ||
                    view.HistoryFrames.Count != 0 || view.JumpNotice?.Showing == true)
                    throw new InvalidOperationException("连续切换时出现旧内核、画面、提示或速度残留");
                engines.Add(new WeakReference(view.Engine));
            }
        }
        finally { await Close(view); }
        await Until(() => !host.IsVisible, "会话结束后窗口未关闭");
        if (view.Engine != null || view.BarsOpen || view.OverlayBars || view.ReadingLocal ||
            view.Error != null || host.TaskbarItemInfo != null)
            throw new InvalidOperationException("关闭后残留播放状态或任务栏绑定");
    }
}
