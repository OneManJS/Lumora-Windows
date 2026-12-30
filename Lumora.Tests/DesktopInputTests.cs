using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using Lumora.Windows;
using Lumora.Windows.Playback;

internal static partial class Program
{
    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendMedia(nint window, int message, nint sender, nint payload);

    private static bool Wheel(PlayerView player, int delta)
    {
        var wheel = new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, delta)
            { RoutedEvent = UIElement.MouseWheelEvent };
        player.Video.RaiseEvent(wheel);
        return wheel.Handled;
    }

    private static async Task CheckDesktopInputAsync(string folder)
    {
        var temp = Directory.CreateTempSubdirectory("lumora-input-");
        try
        {
            var config = Path.Combine(temp.FullName, "viewer.json");
            File.WriteAllText(config, """{"Volume":53}""");
            var defaults = ViewerSettings.Read(config);
            Check(defaults.Input == null && defaults.Volume == 53, "旧偏好沿用原先的键鼠和窗口行为");
            new ViewerSettings(Volume: 53, Input: new InputProfile(-1, 900, 0, (WheelAction)99, (MinimizeAction)82, false))
                .Write(config);
            var invalid = ViewerSettings.Read(config);
            Check(invalid.Input == new InputProfile(MediaKeys: false) && invalid.Volume == 53,
                "越界值独立降级，有效设置不丢失");
            defaults.Write(config);
            var main = new MainWindow(Path.Combine(temp.FullName, "windows.json"));
            Show(main);
            try
            {
                Click(main.Welcome.LocalSettings);
                var page = (SettingsPane)main.GuestPanel.Content;
                Click(page.Operations);
                await Until(() => page.StepChoice.IsVisible, "操作页未显示");
                void Edit(Button button, string label)
                {
                    Click(button);
                    ClickEntry(button.ContextMenu, label);
                    button.ContextMenu.IsOpen = false;
                }
                Edit(page.StepChoice, "15 秒");
                Edit(page.WheelChoice, "前进或后退");
                Edit(page.PictureChoice, "仅长按加速");
                Edit(page.MinimizeChoice, "暂停，还原继续");
                page.MediaKeys.IsChecked = false;
                page.TaskbarControls.IsChecked = false;
                page.HideWindowBars.IsChecked = true;
                await Task.Delay(150);
                Capture(main, "input-settings");
                main.Width = main.MinWidth;
                main.Height = main.MinHeight;
                await Task.Delay(150);
                Capture(main, "input-small");
                Check(page.Operations.TranslatePoint(new Point(page.Operations.ActualWidth, 0), main).X < main.ActualWidth &&
                      page.StepChoice.ActualWidth > 150, "最小窗口操作页和选择按钮完整");
                Click(page.Save);
                var chosen = ViewerSettings.Read(config);
                Check(chosen.Input == new InputProfile(15, 60, 5, WheelAction.Seek, MinimizeAction.PauseAndResume, false,
                        PictureInput.HoldOnly, false, true) && chosen.Volume == 53,
                    "保存步长、滚轮、手势、媒体键、任务栏、控制栏显隐和最小化偏好并独立读回");
            }
            finally { main.Close(); }
            var file = Path.Combine(folder, "回看练习.mp4");
            var copy = Path.Combine(temp.FullName, "练习 二.mp4");
            File.Copy(file, copy);
            await CheckMediaCommandsAsync(file, copy);
            await CheckMinimizeModesAsync(file);
        }
        finally { temp.Delete(true); }
    }

    private static async Task CheckMediaCommandsAsync(string file, string copy)
    {
        var clock = new TimerClock();
        var player = new PlayerView(new LocalSelection([file, copy])) { Silent = true, SleepClock = clock };
        player.ApplySettings(new ViewerSettings(Volume: 51, Input:
            new InputProfile(15, 30, 2, WheelAction.Volume, MinimizeAction.PauseAndResume)));
        var window = player.Standalone();
        Show(window);
        var handle = new WindowInteropHelper(window).Handle;
        bool Media(int id) => SendMedia(handle, 0x0319, handle, id << 16) == 1;
        try
        {
            await Ready(player);
            Check(player.AheadTen.Content as string == "15" && player.BackTen.Content as string == "15" &&
                  AutomationProperties.GetName(player.BackTen) == "后退 15 秒" &&
                  player.AheadTen.ToolTip!.ToString()!.Contains("15 秒"), "跳转按钮、提示和辅助功能读数同步步长");
            Check(Wheel(player, 30) && Wheel(player, 30) && Wheel(player, 30) && player.Volume.Value == 51 &&
                  Wheel(player, 30) && player.Volume.Value == 53 && Wheel(player, -240) && player.Volume.Value == 49,
                "触控板四个小滚动累积一格，反向两格正确");
            SendKey(player, Key.Up);
            await Until(() => player.LastSample?.Volume == 51, "键盘调整音量没有生效");
            player.Volume.Value = 99;
            SendKey(player, Key.Up);
            Check(player.Volume.Value == 100, "自定义音量步长在上限截断");
            SendKey(player, Key.Down);
            await Until(() => player.LastSample?.Volume == 98, "自定义音量步长没有送达内核");
            Check(SendKey(player, Key.MediaPlayPause) && Media(14), "同时收到键盘和窗口发来的同一次切换");
            await Until(() => player.LastSample?.Paused == true, "媒体键双通道导致重复切换");
            double still = player.LastSample!.Position;
            Media(47);
            Media(47);
            await Task.Delay(220);
            Check(player.LastSample is { Paused: true } && still == player.LastSample.Position,
                "重复暂停命令不会变成播放");
            SendKey(player, Key.D5);
            await Until(() => player.LastSample.Position is > 32.4 and < 32.6, "数字键 5 跳转失败");
            Click(player.AheadTen);
            await Until(() => player.LastSample.Position is > 47.4 and < 47.6, "自定义按钮步长失效");
            SendKey(player, Key.Left);
            SendKey(player, Key.Left, true);
            await Until(() => player.LastSample.Position is > 32.4 and < 32.6, "方向键自定义步长失效");
            player.SeekKey(Key.Left, ModifierKeys.Shift);
            await Until(() => player.LastSample.Position is > 2.4 and < 2.6, "自定义大步后退未生效");
            player.SeekKey(Key.Right, ModifierKeys.Shift);
            await Until(() => player.LastSample.Position is > 32.4 and < 32.6, "自定义大步前进未生效");
            Check(!player.SeekKey(Key.D1, ModifierKeys.Shift), "大步跳转使用独立步长，组合数字键不抢占");
            SendKey(player, Key.NumPad9);
            await Until(() => player.LastSample.Position is > 58.4 and < 58.6, "小键盘跳转错误");
            SendKey(player, Key.D0);
            await Until(() => player.LastSample.Position < .1, "百分比回到开头失败");
            Check(player.LastSample.Paused && !player.Completed, "数字键跳转、按钮与方向键步长均保持暂停");
            window.WindowState = WindowState.Minimized;
            window.WindowState = WindowState.Normal;
            await Task.Delay(280);
            Check(player.LastSample.Paused, "还原窗口不恢复手动暂停的影片");
            Check(Media(46) && Media(46), "接收重复播放命令");
            await Until(() => !player.LastSample.Paused, "媒体键启动播放失败");
            SendKey(player, Key.L);
            await Until(() => player.LastSample.Rate == 2, "最小化前加速未生效");
            window.WindowState = WindowState.Minimized;
            await Until(() => player.LastSample is { Paused: true, Rate: 1 }, "最小化没有暂停并还原倍速");
            SendKey(player, Key.L, true);
            window.WindowState = WindowState.Normal;
            await Until(() => player.LastSample is { Paused: false, Rate: 1 }, "还原未继续播放");
            window.WindowState = WindowState.Minimized;
            window.WindowState = WindowState.Normal;
            await Task.Delay(350);
            Check(!player.LastSample.Paused, "还原原本在播放的影片，快速连续最小化和还原也能生效");
            window.WindowState = WindowState.Minimized;
            await Until(() => player.LastSample.Paused, "再次最小化后没有暂停");
            Media(47);
            window.WindowState = WindowState.Normal;
            await Task.Delay(320);
            Check(player.LastSample.Paused, "最小化时明确要求暂停，窗口恢复不会覆盖用户选择");
            Media(46);
            await Until(() => !player.LastSample.Paused, "继续指令无效");
            SendKey(player, Key.F);
            window.WindowState = WindowState.Minimized;
            await Until(() => player.LastSample.Paused, "全屏最小化暂停无效");
            window.WindowState = WindowState.Maximized;
            await Until(() => !player.LastSample.Paused, "全屏还原播放无效");
            Check(player.IsFullScreen, "全屏最小化、还原后保留全屏");
            SendKey(player, Key.F);
            await OpenTimer(player, "15 分钟");
            await Until(() => player.LastSample.SleepTimerMode == "AtTime", "设定定时失败");
            window.WindowState = WindowState.Minimized;
            await Until(() => player.LastSample.Paused, "定时期间最小化未暂停");
            still = player.LastSample.Position;
            clock.Advance(TimeSpan.FromMinutes(16));
            window.WindowState = WindowState.Normal;
            await Until(() => player.LastSample.SleepTimerMode == "None", "到期后未取消计时");
            await Task.Delay(250);
            Check(player.LastSample.Paused && player.LastSample.Position == still, "还原早于轮询也先检查定时到点，不误播");
            SendKey(player, Key.Escape);
            Check(Media(11), "窗口接收下一项播放命令");
            await Until(() => player.FileIndex == 1 && player.LastSample is { Paused: true }, "媒体键没有切换到第二个文件");
            SendKey(player, Key.MediaPreviousTrack);
            await Until(() => player.FileIndex == 0 && player.LastSample is { Paused: true }, "媒体键没有回到第一个文件");
            Check(Media(12) && !player.IsStopping && player.FileIndex == 0, "媒体上一项和下一项可切换队列，在开头不越界");
            SendKey(player, Key.MediaStop);
            await player.Finished.WaitAsync(TimeSpan.FromSeconds(5));
            Check(!player.Completed && player.Error == null, "媒体停止正常关闭，不误报完播");
        }
        finally { await Close(player); }
    }

    private static async Task CheckMinimizeModesAsync(string file)
    {
        foreach (var action in Enum.GetValues<MinimizeAction>())
        {
            var player = new PlayerView(file) { Silent = true };
            var wheel = action == MinimizeAction.Pause ? WheelAction.Seek : WheelAction.Ignore;
            player.ApplySettings(new ViewerSettings(Input: new InputProfile(5, 60, 5, wheel, action, false)));
            var window = player.Standalone();
            Show(window);
            window.WindowState = WindowState.Minimized;
            try
            {
                await Until(() => player.LastSample != null, "最小化启动未就绪");
                await Task.Delay(420);
                bool playing = action == MinimizeAction.Continue;
                Check(player.LastSample!.Paused != playing && (playing ? player.LastSample.Position > .1 : player.LastSample.Position < .06),
                    $"以最小化状态打开文件遵循策略 {action}");
                window.WindowState = WindowState.Normal;
                await Task.Delay(480);
                bool paused = action == MinimizeAction.Pause;
                Check(player.LastSample.Paused == paused, $"还原后遵循策略 {action}");
                if (paused)
                {
                    Check(Wheel(player, 240), "进度滚轮接收两格");
                    await Until(() => player.LastSample.Position is > 9.9 and < 10.1, "滚轮前进失败");
                    Wheel(player, -120);
                    await Until(() => player.LastSample.Position is > 4.9 and < 5.1, "滚轮后退失败");
                    Check(player.LastSample.Paused && player.Volume.Value == 75, "进度滚轮不修改音量或暂停状态");
                }
                else Check(!Wheel(player, 120) && player.Volume.Value == 75, "忽略画面滚轮时不接管事件");
                Check(!SendKey(player, Key.MediaPlayPause), "关闭媒体键后不接管键盘");
                var handle = new WindowInteropHelper(window).Handle;
                // 停用时直接验证钩子返回，避免未处理的系统指令被转给其他播放器。
                bool handled = false;
                player.MediaMessage(handle, 0x0319, handle, 14 << 16, ref handled);
                await Task.Delay(200);
                Check(!handled && player.LastSample.Paused == paused, "关闭媒体键后窗口指令也不改变状态");
            }
            finally { await Close(player); }
        }
    }
}
