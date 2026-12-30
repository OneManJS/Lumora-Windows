using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Shell;
using Lumora.Windows;
using Lumora.Windows.Playback;

internal static partial class Program
{
    private static async Task DesktopVideoAsync(string folder)
    {
        var file = Path.Combine(folder, "回看练习.mp4");
        var monitor = new Rect(-1920, 28, 1920, 1052);
        var rect = PlayerView.FloatBounds(monitor, new Rect(1350, 602, 420, 255));
        Check(monitor.Contains(rect) && rect.Right == -22 && rect.Bottom == 1058 &&
            PlayerView.FloatBounds(monitor, rect) == rect, "副屏使用所在工作区，保留上次位置，屏幕变化后重新停靠");

        var player = new PlayerView(new LocalSelection([file, file])) { Silent = true };
        player.ApplySettings(new ViewerSettings(Volume: 59, Speed: 1.25));
        var host = player.Standalone();
        Show(host);
        try
        {
            await Ready(player);
            var engine = player.Engine!;
            var handle = player.Video.Handle;
            var chrome = WindowChrome.GetWindowChrome(host);
            var normal = host.RenderSize;
            var origin = new Point(host.Left, host.Top);
            var before = player.LastSample!.Position;
            Click(player.FloatButton);
            await Until(() => player.IsFloating && host.ActualWidth < 550 && player.MiniDock.IsVisible &&
                player.LastSample!.Position > before + .1, "未进入桌面小窗");
            Check(host.Topmost && !player.IsDocked && player.MiniPin.IsVisible && !player.MiniSwap.IsVisible &&
                player.MiniNext.IsVisible && player.Video.Handle == handle && player.Engine == engine &&
                engine.Number("volume") == 59 && player.LastSample!.Rate == 1.25,
                "桌面小窗保持解码器、宿主、音量、倍速和时间推进");
            await CapturePlayer(player, "floating");
            Click(player.MiniPlay);
            Click(player.MiniMute);
            await Until(() => player.LastSample is { Paused: true, Muted: true }, "小窗暂停或静音无效");
            var paused = player.LastSample!.Position;
            Click(player.MiniPin);
            Check(!host.Topmost, "可取消置顶");
            host.Width = 348;
            host.Height = 248;
            await Until(() => player.ActualWidth <= 350, "小窗没有缩至最窄");
            await CapturePlayer(player, "floating-small");
            Check(player.MiniTitle.ActualWidth >= 90 && player.MiniClose.ActualWidth >= 28 &&
                player.MiniMute.ActualWidth >= 26 && player.Video.ActualHeight > 160, "最窄小窗仍能操作，片名有足够的拖动范围");
            Click(player.MiniRestore);
            await Until(() => host.RenderSize == normal && !player.IsMini, "普通窗口大小未恢复");
            Check(!host.Topmost && new Point(host.Left, host.Top) == origin && host.MinWidth == 820 &&
                WindowChrome.GetWindowChrome(host) == chrome && player.Engine == engine && player.Video.Handle == handle &&
                Math.Abs(engine.Number("time-pos") - paused) < .05, "还原原窗口、置顶状态、边框、句柄及同一暂停帧");
            Click(player.FloatButton);
            await Until(() => player.IsFloating && host.ActualWidth < 550, "未再次进入桌面小窗");
            Check(!host.Topmost && host.ActualWidth == 348, "本次播放再次打开时沿用尺寸和置顶选择");
            Click(player.MiniNext);
            await Until(() => player.FileIndex == 1 && player.LastSample is { Paused: true, Muted: true },
                "小窗暂停切换文件后暂停和音量状态变化");
            Check(player.IsFloating && player.Video.Handle == handle && player.Engine != engine &&
                !player.MiniNext.IsVisible, "小窗切换文件正常换内核，最后一项收起下一项按钮");
            SendKey(player, Key.Escape);
            await Until(() => host.RenderSize == normal && !player.IsMini, "Esc 未还原");
            host.WindowState = WindowState.Maximized;
            await Task.Delay(230);
            var maximized = host.RenderSize;
            Click(player.FloatButton);
            await Until(() => host.WindowState == WindowState.Normal && player.IsFloating, "从最大化进入桌面小窗失败");
            SendKey(player, Key.Escape);
            await Until(() => host.WindowState == WindowState.Maximized && host.RenderSize == maximized,
                "从小窗还原最大化失败");
            Click(player.Screen);
            await Until(() => player.IsFullScreen, "全屏失败");
            Click(player.FloatButton);
            await Until(() => player.IsFloating && !player.IsFullScreen && host.WindowState == WindowState.Normal,
                "从全屏进入桌面小窗失败");
            Click(player.MiniRestore);
            await Until(() => player.IsFullScreen && !player.IsMini && player.Video.RenderSize == player.RenderSize,
                "还原全屏失败");
            Click(player.Screen);
            host.WindowState = WindowState.Normal;
            await Until(() => host.RenderSize == normal, "全屏和小窗往返后丢失初始窗口大小");
            Check(player.Video.Handle == handle && !player.IsFullScreen && !player.IsMini,
                "最大化、全屏与桌面小窗往返保留还原尺寸和原生视频句柄");
        }
        finally { await Close(player); }

        var main = new MainWindow(Path.Combine(_output, "pip.json"));
        Show(main);
        var initial = main.RenderSize;
        var embedded = new PlayerView(file) { Silent = true };
        var session = main.PresentAsync(embedded);
        try
        {
            await Ready(embedded);
            embedded.AllowMini();
            Click(embedded.MiniButton);
            await Until(() => embedded.IsDocked, "未进入内嵌小窗");
            var handle = embedded.Video.Handle;
            embedded.SetFloating(true);
            await Until(() => embedded.IsFloating && !main.Welcome.IsHitTestVisible && main.ActualWidth <= 550,
                "内嵌小窗切换到桌面小窗后未关闭浏览交互");
            Check(embedded.Video.Handle == handle && embedded.ActualWidth == main.ActualWidth,
                "两种小窗切换时保持原生句柄，桌面模式铺满主窗");
            main.WindowState = WindowState.Minimized;
            await Task.Delay(80);
            Click(embedded.MiniClose);
            await session.WaitAsync(TimeSpan.FromSeconds(12));
            Check(main.WindowState == WindowState.Minimized, "最小化的小窗在结束播放时不会突然弹回桌面");
            main.WindowState = WindowState.Normal;
            await Until(() => main.RenderSize == initial && main.ActivePlayer == null, "关闭小窗未恢复原页面大小");
            Check(!main.Topmost && main.Welcome.IsHitTestVisible && main.MinHeight == 565,
                "结束播放还原主窗口可操作状态、最小尺寸和置顶状态");
        }
        finally { if (!embedded.IsStopping) await Close(embedded); main.Close(); }
    }
}
