using System.Diagnostics;
using System.IO;
using System.Windows.Threading;
using Lumora.Windows;
using Lumora.Windows.Playback;

internal static partial class Program
{
    private static async Task CheckResponsesAsync(string folder)
    {
        string file = Path.Combine(folder, "回看练习.mp4");
        var start = new List<double>();
        var pause = new List<double>();
        var resume = new List<double>();
        var seek = new List<double>();
        var quiet = new List<double>();
        // 只在 WPF 任务结束时读界面已经采集的属性。测量过程不向 mpv 发同步查询或额外唤醒计时器。
        static async Task<double> Measure(PlayerView view, Action send, Func<bool> completed)
        {
            var watch = new Stopwatch();
            var result = new TaskCompletionSource<double>(TaskCreationOptions.RunContinuationsAsynchronously);
            void Done(object? s, DispatcherHookEventArgs e)
            {
                if (view.Error != null) result.TrySetException(new InvalidOperationException(view.Error));
                else if (completed()) result.TrySetResult(watch.Elapsed.TotalMilliseconds);
            }
            view.Dispatcher.Hooks.OperationCompleted += Done;
            try
            {
                watch.Start();
                send();
                return await result.Task.WaitAsync(TimeSpan.FromSeconds(8));
            }
            finally { view.Dispatcher.Hooks.OperationCompleted -= Done; }
        }
        static void Output(string name, List<double> values)
        {
            var ordered = values.Order().ToArray();
            int n = values.Count;
            double median = (ordered[(n - 1) / 2] + ordered[n / 2]) / 2;
            Console.WriteLine($"{name} · {n} 次，首次 {values[0]:F1} 毫秒，中位数 {median:F1} 毫秒，" +
                $"P95 {ordered[(int)Math.Ceiling(n * .95) - 1]:F1} 毫秒，最大 {ordered[^1]:F1} 毫秒");
        }

        for (int run = 0; run < 6; run++)
        {
            var player = new PlayerView(file) { Silent = true };
            player.ApplySettings(new ViewerSettings());
            var host = player.Standalone();
            try
            {
                start.Add(await Measure(player, () => Show(host), () => player.Video.IsVisible &&
                    player.Timeline.IsEnabled && player.LastSample is { Paused: false }));
                for (int i = 0; i < 3; i++)
                {
                    pause.Add(await Measure(player, () => Click(player.PlayButton), () => player.LastSample!.Paused));
                    if (run == 0 && i == 0)
                    {
                        await Task.Delay(1250);
                        var previous = player.LastSample;
                        int changes = 0;
                        void Count(object? s, DispatcherHookEventArgs e)
                        {
                            if (ReferenceEquals(previous, player.LastSample)) return;
                            previous = player.LastSample;
                            changes++;
                        }
                        using var process = Process.GetCurrentProcess();
                        var cpu = process.TotalProcessorTime;
                        long allocated = GC.GetAllocatedBytesForCurrentThread();
                        var duration = Stopwatch.StartNew();
                        player.Dispatcher.Hooks.OperationCompleted += Count;
                        try { await Task.Delay(4000); }
                        finally { player.Dispatcher.Hooks.OperationCompleted -= Count; }
                        var elapsed = duration.Elapsed.TotalSeconds;
                        Console.WriteLine($"暂停静置 · {elapsed:F2} 秒内更新 {changes} 次，" +
                            $"界面线程分配 {(GC.GetAllocatedBytesForCurrentThread() - allocated) / 1024d:F1} KiB，" +
                            $"进程 CPU 时间 {(process.TotalProcessorTime - cpu).TotalMilliseconds:F1} 毫秒");
                        Check(changes is > 0 and < 20 && player.LastSample!.Paused && player.Engine!.Notifying,
                            "暂停仍保留必要的进度心跳，静置时避免频繁轮询");
                    }
                    double position = 10.25 + i * 12.5;
                    seek.Add(await Measure(player, () => player.Seek(position),
                        () => player.LastSample!.Paused && Math.Abs(position - player.LastSample.Position) < .08));
                    if (i == 2)
                    {
                        await Task.Delay(600);
                        var engine = player.Engine!;
                        quiet.Add(await Measure(player, () => engine.SetNumber("sub-delay", .4), () => engine.Number("sub-delay") == .4));
                    }
                    resume.Add(await Measure(player, () => Click(player.PlayButton), () => !player.LastSample!.Paused));
                    await Task.Delay(80);
                }
                Check(!player.Engine!.Notifying, "稳定播放时不按解码帧频给窗口投递消息");
            }
            finally { await Close(player); }
        }
        Output("窗口显示至首帧可操作", start);
        Output("暂停确认", pause);
        Output("继续确认", resume);
        Output("暂停中精确定位", seek);
        Output("静置后收到字幕校时", quiet);
        Check(start.Count == 6 && pause.Count == 18 && resume.Count == 18 && seek.Count == 18 && quiet.Count == 6,
            "反复打开、定位、暂停、继续和静置变更均收到内核确认");
    }
}
