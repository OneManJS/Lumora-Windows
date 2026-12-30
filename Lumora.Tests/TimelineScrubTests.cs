using System.IO;
using System.Windows;
using System.Windows.Input;
using Lumora.Windows;
using Lumora.Windows.Playback;

internal static partial class Program
{
    // 测试窗口放在屏幕外，不移动用户指针。按下和释放使用相同坐标，中间不发送移动事件。
    private static void ClickTimeline(PlayerView player, double seconds)
    {
        var bar = player.Timeline;
        var point = new Point(6 + seconds / bar.Maximum * (bar.ActualWidth - 12), bar.ActualHeight / 2);
        player.BeginScrub(point, false);
        player.FinishScrub(point, false);
    }

    private static async Task TimelineScrubChecksAsync(string folder)
    {
        static bool Near(double a, double b) => Math.Abs(a - b) < .0001;
        var drag = new TimelineScrub(7200, 1012, 0, new Point(506, 15), false);
        Check(drag.Target == 3600 && !drag.Fine, "两小时影片在进度条中点按下，先定位到一小时");
        drag.Move(new Point(506, -50), false);
        drag.Move(new Point(546, -38), false);
        Check(drag.Fine && drag.Target == 3601 && drag.SecondsPerTick == 1,
            "上提后进入精调，40 个逻辑像素只走一秒，轻微抖动不退出");
        drag.Move(new Point(546, 0), false);
        Check(!drag.Fine && drag.Target == 3601, "回落时不跳回鼠标正下方");
        drag.Move(new Point(-5, 0), false);
        Check(drag.Target == 0, "退回普通拖动后仍能拖至开头");
        drag.Move(new Point(1500, 0), false);
        Check(drag.Target == 7199, "进度条右侧保留真实出画时间");
        var thumb = new TimelineScrub(7200, 1012, 1800, new Point(260, 15), true);
        Check(thumb.Target == 1800, "从滑块边缘起拖不因取整偏移几十秒");
        thumb.Move(new Point(250, 15), true);
        thumb.Move(new Point(250, 15), false);
        Check(!thumb.Fine && Near(thumb.Target, 1799.75), "按住 Ctrl 精调后先抬键保留精确目标");
        var random = new Random(71);
        int inputs = 0;
        foreach (double length in new[] { .3, 1.5, 15, 65, 2720, 9000, 45000 })
        {
            foreach (double width in new[] { 322, 818, 1148, 1900, 3120 })
            {
                var at = new Point(width / 2, 10);
                var state = new TimelineScrub(length, width, 0, at, false);
                for (int i = 0; i < 500; i++)
                {
                    var press = random.Next(0, 2) == 0;
                    at = new Point((random.NextDouble() * 2 - .5) * width, random.Next(-150, 60));
                    state.Move(at, press);
                    double before = state.Target;
                    state.Move(at, !press);
                    inputs++;
                    if (!Near(before, state.Target) || before < 0 || before >= length ||
                        state.SecondsPerTick / TimelineScrub.TickWidth > length / (width - 12) / 4 + .00001)
                        throw new InvalidOperationException("模式切换不连续或精调越界");
                }
            }
        }
        Check(inputs == 17500, "长短片和五种宽度下 17500 次移动及原地按键切换均连续、无越界");

        var file = Path.Combine(folder, "回看练习.mp4");
        var player = new PlayerView(new LocalSelection([file, file])) { Silent = true };
        player.ApplySettings(new ViewerSettings());
        var host = player.Standalone();
        Show(host);
        try
        {
            await Ready(player);
            Click(player.PlayButton);
            await Until(() => player.LastSample?.Paused == true, "等待暂停");
            player.Seek(6);
            await Observe(() => player.LastSample is { Position: > 5.95 and < 6.05, Paused: true }, "未到参照时间");
            var before = player.LastSample!.Position;
            double X(double time) => 6 + time / player.Timeline.Maximum * (player.Timeline.ActualWidth - 12);
            var origin = new Point(X(42.15), 15);
            player.BeginScrub(origin, false);
            Check(player.Timeline.IsMouseCaptured && player.SeekHint.IsOpen &&
                player.ScrubScale.Hint.Contains("向上拖") && Near(player.Timeline.Value, 42.15), "普通拖动预览提示精调入口");
            var first = new Point(origin.X, -58);
            player.MoveScrub(first, false);
            await Observe(() => player.ChapterStill.Source != null && player.ChapterCaption.Text.StartsWith("预览帧"),
                "精调未显示真实取帧时间");
            var still = player.ChapterStill.Source;
            int count = player.LocalReads;
            player.SeekKey(Key.Right, ModifierKeys.Control);
            TaskbarClick(host, 3);
            var step = new TimelineScrub(player.Timeline.Maximum, player.Timeline.ActualWidth, before, origin, true).SecondsPerTick;
            var second = new Point(origin.X + .45 * TimelineScrub.TickWidth / step, -58);
            player.MoveScrub(second, false);
            await Observe(() => player.ChapterStill.Source != null && player.ChapterStill.Source != still, "精调重复使用同一秒的过期图像");
            Check(player.LocalReads == count + 1 && player.PositionHint.Text == "00:42.600" &&
                player.ScrubScale.IsVisible && player.ScrubScale.Hint.Contains("每大格") &&
                player.LastSample.Position == before && Near(player.Timeline.Value, 42.6),
                "同秒内精调重新取图，主内核未被按键和任务栏指令改变，显示毫秒与刻度");
            await CapturePlayer(player, "precise-scrub");
            Check(player.PreviewCard.ActualHeight >= 190 && player.PreviewCard.ActualWidth >= 224 &&
                player.SeekHint.VerticalOffset <= -player.PreviewCard.ActualHeight, "精细刻度和取图未盖住进度条");
            SendKey(player, Key.Escape);
            player.FinishScrub(second, false);
            Check(!player.IsStopping && !player.Timeline.IsMouseCaptured && !player.SeekHint.IsOpen &&
                Near(player.Timeline.Value, before) && !player.ScrubScale.IsVisible, "Esc 后迟到的松手不再定位");
            player.BeginScrub(origin, true);
            player.MoveScrub(new Point(second.X, 15), true);
            player.FinishScrub(new Point(second.X, 15), false);
            await Observe(() => player.LastSample is { Paused: true, Position: > 42.52 and < 42.67 }, "松开未定位至精调预览时间");
            Check(!player.SeekHint.IsOpen && player.Timeline.IsEnabled && player.JumpNotice?.Showing == true,
                "松手跳转一次，保留暂停和大幅跳转撤销");
            player.SeekKey(Key.Right, ModifierKeys.Control);
            await Observe(() => player.LastSample is { Position: > 43.5 and < 43.69 }, "Ctrl 加右键未前进一秒");
            player.SeekKey(Key.Left, ModifierKeys.Control);
            await Observe(() => player.LastSample is { Position: > 42.49 and < 42.7 }, "Ctrl 加左键未后退一秒");
            var keep = player.LastSample!.Position;
            player.BeginScrub(new Point(X(11), 10), true);
            DeactivateWindow(host);
            player.FinishScrub(first, false);
            Check(!player.Timeline.IsMouseCaptured && !player.SeekHint.IsOpen && Near(player.Timeline.Value, keep),
                "切出窗口后还原真实位置和控件");
            player.BeginScrub(new Point(X(7), 10), false);
            player.Timeline.ReleaseMouseCapture();
            player.FinishScrub(first, true);
            Check(!player.SeekHint.IsOpen && Near(player.Timeline.Value, keep), "丢失捕获立即取消");
            player.BeginScrub(first, true);
            Click(player.NextItemButton);
            await Observe(() => player.FileIndex == 1 && player.LastSample is { Position: < .3, Paused: true },
                "换片保留了失效的预览目标");
            player.FinishScrub(second, false);
            Check(player.Error == null && !player.Timeline.IsMouseCaptured && !player.SeekHint.IsOpen &&
                player.ChapterStill.Source == null && player.Timeline.Value < .3, "换片取消精调、取图及捕获，旧目标不写入新文件");
            foreach (var time in new[] { 36, 8, 48, 0 })
            {
                ClickTimeline(player, time);
                await Observe(() => player.LastSample is { Paused: true } sample && Math.Abs(sample.Position - time) < .12 &&
                    player.Engine?.Get("seeking") == "no" && Math.Abs(player.Engine.Number("time-pos") - time) < .12,
                    $"单击没有定位到 {time} 秒");
                Check(!player.Timeline.IsMouseCaptured && Math.Abs(player.Timeline.Value - time) < .12,
                    $"无需拖动，单击定位至 {time} 秒，滑块、内核和暂停状态一致");
            }
            Click(player.PlayButton);
            await Observe(() => player.LastSample is { Paused: false, Position: > .1 }, "等待恢复播放");
            ClickTimeline(player, 30);
            await Observe(() => player.LastSample is { Paused: false, Position: > 29.9 and < 33 }, "播放时单击快进失败");
            ClickTimeline(player, 12);
            await Observe(() => player.LastSample is { Paused: false, Position: > 12.1 and < 15 }, "播放时单击后退失败");
            Check(!player.SeekHint.IsOpen && !player.Timeline.IsMouseCaptured, "播放时先点到 30 秒再点回 12 秒，继续播放");

            // 从模板实际命中的元素发送 WPF 隧道路由事件，防止 Slider 自带的点选抢先处理。
            var down = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                { RoutedEvent = Mouse.PreviewMouseDownEvent };
            var hit = (UIElement)player.Timeline.InputHitTest(new Point(X(32), 15));
            hit.RaiseEvent(down);
            Check(down.Handled && player.Timeline.IsMouseCaptured && player.SeekHint.IsOpen,
                "单击轨道任意位置时，播放器必须收到按下事件并接管定位");
            player.Timeline.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                { RoutedEvent = Mouse.PreviewMouseUpEvent });
            Check(!player.Timeline.IsMouseCaptured && !player.SeekHint.IsOpen, "松手后播放器释放捕获");
        }
        finally { await Close(player); }
    }
}
