using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using Lumora.Windows;
using Lumora.Windows.Playback;

internal static partial class Program
{
    private static async Task ScreenLockChecksAsync(string folder)
    {
        var file = Path.Combine(folder, "回看练习.mp4");
        var clock = new TimerClock();
        var player = new PlayerView(new LocalSelection([file, file])) { Silent = true, SleepClock = clock };
        player.ApplySettings(new ViewerSettings(Volume: 49));
        var host = player.Standalone();
        Show(host);
        var hwnd = new WindowInteropHelper(host).Handle;
        bool Media(int id) => SendMedia(hwnd, 0x0319, hwnd, id << 16) == 1;
        try
        {
            await Ready(player);
            var engine = player.Engine!;
            var handle = player.Video.Handle;
            Check(!player.ScreenLockKey(Key.L, ModifierKeys.Control) && player.LockButton.Visibility == Visibility.Collapsed,
                "普通窗口不占用 Ctrl+L，也不展示全屏锁定按钮");
            await OpenTimer(player, "15 分钟");
            await Until(() => player.LastSample?.SleepTimerMode == "AtTime", "定时未生效");
            Click(player.Screen);
            await Until(() => player.IsFullScreen && player.ActualWidth == player.Video.ActualWidth + player.SidePanel.ActualWidth,
                "全屏布局未稳定");
            Check(player.LockButton.Visibility == Visibility.Visible && player.SidePanel.IsVisible, "全屏提供锁定入口");
            SendKey(player, Key.L);
            await Until(() => player.LastSample!.Rate == 2, "临时加速失败");
            Click(player.LockButton);
            await Until(() => player.ControlsLocked && player.LastSample!.Rate == 1 && !player.SidePanel.IsVisible,
                "锁定没有关闭侧栏或结束加速");
            Check(player.IsFullScreen && !player.PlayerBar.IsVisible && !player.Controls.IsVisible &&
                player.Video.Handle == handle && player.Engine == engine, "锁定直接复用正片，收起控制栏");
            Check(!player.UnlockPrompt.IsOpen || host.IsActive, "后台不弹解锁浮层");
            player.BeginScrub(new Point(380, 10), true);
            Check(!player.SeekHint.IsOpen && !player.Timeline.IsMouseCaptured, "全屏锁定时进度条不响应精调");
            Check(player.ScreenLockKey(Key.L, ModifierKeys.Control, true) && player.ControlsLocked &&
                !player.ScreenLockKey(Key.System, ModifierKeys.Alt), "忽略重复锁定键并保留系统组合键");
            var before = player.LastSample!.Position;
            var started = Environment.TickCount64;
            foreach (var key in new[] { Key.Space, Key.F, Key.F11, Key.Left, Key.D9, Key.S, Key.M, Key.L, Key.N,
                         Key.R, Key.T, Key.E, Key.G, Key.D, Key.MediaNextTrack, Key.MediaStop, Key.Up })
                if (!SendKey(player, key)) throw new InvalidOperationException($"未处理 {key}");
            player.BeginPicture(new Point(40, 100), 1);
            player.MovePicture(new Point(620, 100));
            player.EndPicture(new Point(620, 100));
            player.BeginPicture(new Point(40, 100), 2);
            var back = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.XButton1)
                { RoutedEvent = Mouse.PreviewMouseDownEvent };
            player.Video.RaiseEvent(back);
            Check(back.Handled && Wheel(player, 240) && !player.VideoArea.IsMouseCaptured && player.ControlsLocked,
                "侧键、滚轮、拖动和双击不改变窗口状态");
            Check(Media(11) && Media(13) && Media(14) && Media(47) &&
                host.TaskbarItemInfo.ThumbButtonInfos.All(b => !b.IsEnabled), "暂停、停止、下一项与任务栏按钮受锁定保护");
            TaskbarClick(host, 2);
            TaskbarClick(host, 4);
            Check(LocalFiles.FileEffect(DragDropEffects.Copy | DragDropEffects.Link, true) == DragDropEffects.None,
                "不接受资源管理器拖入文件");
            await Task.Delay(620);
            Check(!player.IsStopping && player.ControlsLocked && player.FileIndex == 0 && player.IsFullScreen &&
                !player.SidePanel.IsVisible && player.LastSample is { Rate: 1, Paused: false, Volume: 49, Muted: false } &&
                player.LastSample.Position > before && player.LastSample.Position - before < (Environment.TickCount64 - started) / 1000d + .5,
                "所有误触后仍以原速度和音量正常播放，未跳转、切片或关闭");
            await CapturePlayer(player, "locked");
            Check(player.UnlockPrompt.HorizontalOffset >= 20 && player.UnlockPrompt.VerticalOffset > 50 &&
                player.UnlockButton.ActualWidth >= 100 && player.UnlockButton.ActualHeight >= 48,
                "解锁提示避开顶栏，有独立的大点击区");
            host.WindowState = WindowState.Minimized;
            await Task.Delay(160);
            Check(player.ControlsLocked && !player.UnlockPrompt.IsOpen, "最小化隐藏提示，保留锁定");
            host.WindowState = WindowState.Maximized;
            clock.Advance(TimeSpan.FromMinutes(16));
            await Until(() => player.LastSample?.Paused == true, "锁定影响了定时暂停");
            Check(player.ControlsLocked && player.IsFullScreen && player.LastSample!.SleepTimerMode == "None",
                "到点暂停不依赖控制栏可见性");
            Check(SendKey(player, Key.Escape) && !player.ControlsLocked && player.IsFullScreen, "第一次 Esc 只解锁");
            await Until(() => host.TaskbarItemInfo.ThumbButtonInfos[2].IsEnabled, "任务栏按钮未重新启用");
            Check(SendKey(player, Key.Escape) && !player.IsFullScreen && !player.IsStopping, "第二次 Esc 才退出全屏");
            Click(player.Screen);
            Check(player.ScreenLockKey(Key.L, ModifierKeys.Control) && player.ControlsLocked, "Ctrl+L 可锁定");
            Click(player.UnlockButton);
            Check(!player.ControlsLocked && player.IsFullScreen && !player.UnlockPrompt.IsOpen, "点击浮层解锁并保留全屏");
            player.Seek(63.3);
            await Until(() => player.LastSample!.Position > 63, "定位片尾失败");
            SendKey(player, Key.Space);
            Click(player.LockButton);
            await Until(() => player.FileIndex == 1 && player.LastSample is { Paused: false }, "锁定中队列没有正常连播");
            Check(!player.ControlsLocked && player.IsFullScreen && player.NextNotice?.Showing != true,
                "自然播完正常换片，新片自动解锁且无上个文件的提示");
            Click(player.LockButton);
            await Close(player);
            Check(!player.ControlsLocked && !player.UnlockPrompt.IsOpen && !player.IsFullScreen,
                "锁定状态下通过系统关闭也能清理浮层");
        }
        finally { if (!player.IsStopping) await Close(player); }
    }
}
