using System.IO;
using System.Windows;
using System.Windows.Shell;
using Lumora.Windows;
using Lumora.Windows.Playback;

internal static partial class Program
{
    private static async Task DesktopChecksAsync(string clips)
    {
        var player = new PlayerView(Path.Combine(clips, "AVC.mp4")) { Silent = true };
        var host = player.Standalone();
        Show(host);
        await Ready(player);
        Click(player.PlayButton);
        await Until(() => player.LastSample?.Paused == true, "全屏测试暂停失败");
        var start = player.LastSample!.Position;
        var engine = player.Engine;
        var handle = player.Video.Handle;
        var chrome = WindowChrome.GetWindowChrome(host);
        var normal = host.RenderSize;
        var original = host.WindowStyle;
        var resize = host.ResizeMode;
        int restores = 0;
        host.StateChanged += (_, _) => { if (host.WindowState == WindowState.Normal) restores++; };
        async Task<Size> Toggle(bool full)
        {
            Click(player.Screen);
            await Task.Delay(140);
            host.UpdateLayout();
            if (full)
            {
                Check(player.IsFullScreen && host.WindowState == WindowState.Maximized &&
                    player.Video.RenderSize == player.RenderSize && !player.Stage.Children.Contains(player.PlayerBar) &&
                    !player.Stage.Children.Contains(player.Controls), "全屏保留视频宿主，控制栏移至浮层");
            }
            else
            {
                Check(!player.IsFullScreen && original == host.WindowStyle && host.ResizeMode == resize &&
                    WindowChrome.GetWindowChrome(host) == chrome && player.Stage.Children.Contains(player.PlayerBar) &&
                    player.Stage.Children.Contains(player.Controls), "退出全屏还原窗口外观与两组控制栏");
            }
            return host.RenderSize;
        }
        var fullSize = await Toggle(true);
        var restored = await Toggle(false);
        Console.WriteLine($"桌面尺寸 · 普通 {normal}，全屏 {fullSize}，还原 {restored}");
        Check(normal == restored && host.WindowState == WindowState.Normal, "普通窗口全屏后恢复尺寸");
        host.WindowState = WindowState.Maximized;
        await Task.Delay(200);
        var maximized = host.RenderSize;
        restores = 0;
        for (int i = 0; i < 3; i++)
        {
            var full = await Toggle(true);
            var back = await Toggle(false);
            Console.WriteLine($"最大化切换 {i + 1} · 初始 {maximized}，全屏 {full}，返回 {back}，累计还原 {restores}");
            Check(host.WindowState == WindowState.Maximized && full == fullSize && back == maximized,
                "最大化进出全屏与普通窗口的全屏尺寸一致，返回后保留工作区");
        }
        Check(restores == 0 && player.Engine == engine && player.Video.Handle == handle &&
            Math.Abs(engine!.Number("time-pos") - start) < .05, "反复全屏不切回普通窗口，播放暂停帧和视频句柄不变");
        host.WindowState = WindowState.Normal;
        await Task.Delay(180);
        Check(host.RenderSize == normal, "全屏与最大化均不改写用户原来的窗口大小");
        await Close(player);

        var main = new MainWindow(Path.Combine(_output, "desktop.json"));
        Show(main);
        main.WindowState = WindowState.Maximized;
        await Task.Delay(200);
        var work = main.RenderSize;
        var margin = main.Root.Margin;
        var embedded = new PlayerView(Path.Combine(clips, "AVC.mp4")) { Silent = true };
        var session = main.PresentAsync(embedded);
        await Ready(embedded);
        Click(embedded.PlayButton);
        await Until(() => embedded.LastSample?.Paused == true, "内嵌播放暂停失败");
        int normalStates = 0;
        main.StateChanged += (_, _) => { if (main.WindowState == WindowState.Normal) normalStates++; };
        Click(embedded.Screen);
        await Until(() => embedded.Video.RenderSize == fullSize, "内嵌全屏未覆盖整屏");
        Check(main.Root.Margin == default && embedded.RenderSize == fullSize, "内嵌全屏清除主窗口的最大化边距");
        main.WindowState = WindowState.Minimized;
        await Task.Delay(180);
        main.WindowState = WindowState.Maximized;
        await Task.Delay(200);
        Check(embedded.IsFullScreen && embedded.Video.RenderSize == fullSize, "最小化还原后仍然全屏");
        Click(embedded.Screen);
        await Until(() => main.Root.Margin == margin && main.RenderSize == work, "退出后未恢复主窗口工作区");
        Click(embedded.Screen);
        await Until(() => embedded.Video.RenderSize == fullSize, "再次全屏失败");
        await Close(embedded);
        await session.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(160);
        Check(main.ActivePlayer == null && main.Root.Margin == margin && main.RenderSize == work &&
            main.WindowState == WindowState.Maximized && normalStates == 0, "全屏直接返回选片，原最大化布局完整保留");
        main.Close();
        await CheckEndSeekAsync(Path.Combine(clips, "AVC.mp4"));
    }

    private static async Task CheckEndSeekAsync(string file)
    {
        Check(SeekCadence.Destination(0, 85, 85) == 84 && SeekCadence.Destination(84.8, 94.8, 85) == null &&
            SeekCadence.Destination(3, 1.2, 4) == 1.2 && SeekCadence.Destination(0, 10, .5) == .4,
            "长片留最后一秒，短片按比例缩短，已在片尾继续快进不会倒退");
        var live = new PlayerView(file) { Silent = true };
        Show(live);
        await Ready(live);
        live.Engine!.SetNumber("speed", 3);
        await Until(() => live.LastSample?.Rate == 3, "三倍速未生效");
        live.Seek(live.Timeline.Maximum);
        await Until(() => live.Finished.IsCompleted || live.Recovery.IsVisible, "拖动到末尾后既未播放也未结束", 4000);
        Console.WriteLine($"末尾定位 · 上次出画 {live.LastSample?.Position:F3} / {live.Timeline.Maximum:F3}，结束 {live.Completed}，错误 {live.Error}");
        Check(live.Completed && live.Error == null, "三倍速拖到末尾仍能正确出画和自然结束");

        var paused = new PlayerView(file) { Silent = true };
        Show(paused);
        await Ready(paused);
        Click(paused.PlayButton);
        await Until(() => paused.LastSample?.Paused == true, "暂停失败");
        for (int n = 0; n < 5; n++) paused.Seek(10, true);
        await Until(() => paused.LastSample is { Position: >= 3 and < 4, Paused: true } || paused.Error != null,
            "暂停时连续向前未停在最后一秒", 3500);
        await Task.Delay(450);
        Check(!paused.Completed && !paused.IsStopping && paused.Error == null && paused.Engine!.Get("pause") == "yes",
            "暂停后连续快进到末尾仍保留可播放画面");
        paused.Seek(1);
        await Until(() => paused.LastSample is { Position: >= .9 and < 1.2, Paused: true }, "片尾未能拖回重看");
        await Close(paused);
        Check(!paused.Completed, "从末尾拖回并退出不计为自然结束");
    }
}
