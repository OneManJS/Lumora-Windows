using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Lumora.Windows;
using Lumora.Windows.Playback;

internal static partial class Program
{
    private static bool SendKey(UIElement view, Key key, bool up = false)
    {
        var args = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(view),
            Environment.TickCount, key) { RoutedEvent = up ? Keyboard.PreviewKeyUpEvent : Keyboard.PreviewKeyDownEvent };
        view.RaiseEvent(args);
        return args.Handled;
    }

    private static async Task ControlChecksAsync(string folder)
    {
        var player = new PlayerView(Path.Combine(folder, "回看练习.mp4")) { Silent = true };
        var settings = new ViewerSettings(Speed: 1.25, HoldRate: 2.5);
        player.ApplySettings(settings);
        var window = player.Standalone();
        Show(window);
        await Ready(player);
        var engine = player.Engine!;
        try
        {
            await Until(() => player.LastSample?.Rate == 1.25, "起始倍速错误");
            Check(SendKey(player, Key.L), "接收长按加速键");
            await Until(() => player.LastSample?.Rate == 2.5, "加速没有到达内核");
            SendKey(player, Key.L);
            Check(SendKey(player, Key.L, true), "松手且重复按下不覆盖起始速度");
            await Until(() => player.LastSample?.Rate == 1.25, "未恢复原倍速");
            SendKey(player, Key.L);
            await Until(() => engine.Number("speed") == 2.5, "再次加速失败");
            Click(player.PlayButton);
            await Until(() => player.LastSample is { Rate: 1.25, Paused: true }, "加速时暂停未恢复");
            SendKey(player, Key.L, true);
            SendKey(player, Key.L);
            await Task.Delay(280);
            Check(player.LastSample is { Rate: 1.25, Paused: true }, "暂停时按住不误播");
            SendKey(player, Key.L, true);
            Click(player.PlayButton);
            await Until(() => player.LastSample?.Paused == false, "恢复播放失败");
            SendKey(player, Key.L);
            await Until(() => engine.Number("speed") == 2.5, "加速失败");
            SendKey(player, Key.OemCloseBrackets);
            SendKey(player, Key.L, true);
            await Until(() => player.LastSample?.Rate == 1.5, "按住时手调倍速被覆盖");
            Check(settings.Speed == 1.25 && settings.HoldRate == 2.5, "调速保持偏好不变");
            for (int i = 0; i < 4; i++) SendKey(player, Key.OemCloseBrackets);
            await Until(() => player.LastSample?.Rate == 2.5, "快速调速没有累计");
            SendKey(player, Key.OemCloseBrackets);
            await Until(() => player.LastSample?.Rate == 2.75, "普通倍速错误");
            SendKey(player, Key.L);
            await Task.Delay(280);
            Check(player.LastSample?.Rate == 2.75, "高于加速档位时不减速");
            SendKey(player, Key.L, true);
            for (int i = 0; i < 7; i++) SendKey(player, Key.OemOpenBrackets);
            await Until(() => player.LastSample?.Rate == 1, "快速恢复倍速失败");
            SendKey(player, Key.L);
            await Until(() => player.LastSample?.Rate == 2.5, "切出前加速未生效");
            DeactivateWindow(window);
            await Until(() => player.LastSample?.Rate == 1, "窗口停用时未恢复原倍速");
            Check(player.Engine == engine && player.Error == null, "切出后恢复 1 倍，同一播放内核仍正常");
            await CheckRateMouseAsync(player);
            await CheckPrecisionAsync(player);
        }
        finally { await Close(player); }
        await CheckCustomSpeedAsync(folder);
        await CheckActionHintsAsync(folder);
    }

    // 通过 WPF 的窗口停用路径模拟系统切走，不抢占当前桌面焦点。
    private static void DeactivateWindow(Window window) =>
        typeof(Window).GetMethod("OnDeactivated", System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.NonPublic)!.Invoke(window, [EventArgs.Empty]);

    private static async Task CheckRateMouseAsync(PlayerView player)
    {
        void Pointer(RoutedEvent phase)
        {
            var args = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                { RoutedEvent = phase };
            player.Rate.RaiseEvent(args);
        }
        Pointer(UIElement.PreviewMouseLeftButtonDownEvent);
        await Task.Delay(160);
        Check(player.Rate.IsMouseCaptured && player.LastSample?.Rate == 1, "未到长按门限不提前加速");
        await Until(() => player.LastSample?.Rate == 2.5, "长按倍速按钮未生效");
        Pointer(UIElement.PreviewMouseLeftButtonUpEvent);
        await Until(() => player.LastSample?.Rate == 1, "松开倍速按钮未恢复");
        Check(!player.Rate.IsMouseCaptured, "长按松手释放鼠标");
        Pointer(UIElement.PreviewMouseLeftButtonDownEvent);
        await Until(() => player.LastSample?.Rate == 2.5, "第二次按住未生效");
        player.Rate.ReleaseMouseCapture();
        await Until(() => player.LastSample?.Rate == 1, "丢失鼠标捕获后持续加速");
        Check(!player.IsStopping && player.Error == null, "意外失去鼠标捕获后自动恢复");
    }
}
