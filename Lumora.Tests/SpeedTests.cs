using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Lumora.Windows;
using Lumora.Windows.Playback;

internal static partial class Program
{
    private static async Task CheckCustomSpeedAsync(string folder)
    {
        var temp = Directory.CreateTempSubdirectory("lumora-speeds-");
        try
        {
            Check(SpeedPad.Valid(2.35) && SpeedPad.Valid(.5) && SpeedPad.Valid(3) && !SpeedPad.Valid(.3) &&
                !SpeedPad.Valid(double.NaN) && !SpeedPad.Valid(1.267) && SpeedPad.Snap(1.253) == 1.25,
                "倍速支持 0.5 到 3 倍共五十一档，拒绝无效设置");
            var settings = Path.Combine(temp.FullName, "viewer.json");
            new ViewerSettings(Speed: 1.267).Write(settings);
            Check(ViewerSettings.Read(settings).Speed == 1, "无法表示的偏好值回退到一倍速");
            var main = new MainWindow(Path.Combine(temp.FullName, "windows.json"));
            Show(main);
            static SpeedPad Pad(ContextMenu menu) => (SpeedPad)((MenuItem)menu.Items[0]).Header;
            static Button RateButton(SpeedPad pad, double value) =>
                pad.Rates.Children.OfType<Button>().Single(button => Equals(button.Tag, value));
            try
            {
                Click(main.Welcome.LocalSettings);
                var pane = (SettingsPane)main.GuestPanel.Content;
                Click(pane.SpeedChoice);
                var menu = pane.SpeedChoice.ContextMenu!;
                var pad = Pad(menu);
                await Until(() => pad.IsVisible && pad.ActualWidth > 200, "默认倍速面板未显示");
                pad.Rail.Value = 1.35;
                Check(menu.IsOpen && pad.Current.Text == "1.35×" && ViewerSettings.Read(settings).Speed == 1,
                    "偏好中的调速不会立即改写配置");
                menu.IsOpen = false;
                Click(pane.Save);
                Check(ViewerSettings.Read(settings).Speed == 1.35, "默认自定义倍速保存后可恢复");
            }
            finally { main.Close(); }
            var first = Path.Combine(temp.FullName, "月光下的航程.mp4");
            var second = Path.Combine(temp.FullName, "岸边的灯塔.mp4");
            File.Copy(Path.Combine(folder, "回看练习.mp4"), first);
            File.Copy(first, second);
            var player = new PlayerView(new LocalSelection([first, second])) { Silent = true };
            player.ApplySettings(ViewerSettings.Read(settings));
            var host = player.Standalone();
            Show(host);
            try
            {
                await Ready(player);
                await Until(() => player.LastSample?.Rate == 1.35, "未按自定义默认倍速开播");
                var engine = player.Engine!;
                Click(player.Rate);
                var menu = player.ActiveMenu!;
                var pad = Pad(menu);
                await Until(() => pad.IsVisible && pad.IsArrangeValid, "播放倍速面板没有就绪");
                Check(pad.Rates.Children.Count == 12 && pad.Current.Text == "1.35×" && pad.Slower.IsEnabled &&
                    pad.Faster.IsEnabled && pad.Rail.IsHitTestVisible && menu.Items.OfType<MenuItem>().Count() == 4,
                    "十二个常用档与微调滑杆共存，保留单集循环、列表循环和定时");
                Click(pad.Faster);
                Click(pad.Faster);
                Click(pad.Slower);
                await Until(() => player.LastSample?.Rate == 1.4, "快速点击未正确累计微调");
                Check(menu.IsOpen && pad.Current.Text == "1.4×", "微调不关闭面板且避免浮点误差");
                Check(SendKey(menu, Key.Left), "面板支持方向键微调");
                await Until(() => player.LastSample?.Rate == 1.35, "方向键没有调整 0.05 倍");
                var thumb = VisualElements<Thumb>(pad.Rail).Single();
                thumb.RaiseEvent(new DragStartedEventArgs(0, 0) { RoutedEvent = Thumb.DragStartedEvent });
                pad.Rail.Value = 2.15;
                pad.Rail.Value = 2.35;
                await Task.Delay(200);
                Check(player.LastSample!.Rate == 1.35 && pad.Current.Text == "2.35×", "拖动时只预览，不逐个发送中间倍速");
                thumb.RaiseEvent(new DragCompletedEventArgs(0, 0, true) { RoutedEvent = Thumb.DragCompletedEvent });
                Check(pad.Current.Text == "1.35×", "取消拖动还原原先速度");
                thumb.RaiseEvent(new DragStartedEventArgs(0, 0) { RoutedEvent = Thumb.DragStartedEvent });
                pad.Rail.Value = 1.65;
                thumb.RaiseEvent(new DragCompletedEventArgs(0, 0, false) { RoutedEvent = Thumb.DragCompletedEvent });
                await Until(() => player.LastSample?.Rate == 1.65, "松手后未应用目标速度");
                pad.Rail.Value = 3;
                Check(!pad.Faster.IsEnabled && pad.Slower.IsEnabled, "最快档禁止继续加速");
                pad.Rail.Value = .5;
                Check(pad.Faster.IsEnabled && !pad.Slower.IsEnabled, "最慢档禁止继续减速");
                Click(pad.Reset);
                await Until(() => player.LastSample?.Rate == 1, "恢复正常倍速失败");
                Click(RateButton(pad, 1.2));
                await Until(() => !menu.IsOpen && player.LastSample?.Rate == 1.2, "选择常用档后面板未关闭或未生效");
                for (int i = 0; i < 3; i++) player.SpeedKey(Key.OemCloseBrackets, ModifierKeys.Shift);
                await Until(() => player.LastSample?.Rate == 1.35, "微调快捷键没有累计");
                SendKey(player, Key.L);
                await Until(() => engine.Number("speed") == 2, "自定义速度下临时加速失败");
                SendKey(player, Key.L, true);
                await Until(() => player.LastSample?.Rate == 1.35, "临时加速后未恢复自定义速度");
                Click(player.PlayButton);
                await Until(() => player.LastSample!.Paused, "微调前暂停失败");
                Click(player.Rate);
                menu = player.ActiveMenu!;
                pad = Pad(menu);
                await Until(() => pad.IsVisible && pad.IsArrangeValid, "再次打开倍速面板失败");
                pad.Rail.Value = 1.55;
                await Until(() => player.LastSample is { Paused: true, Rate: 1.55 }, "微调导致误播或未生效");
                Check(pad.Estimate.Text.Contains(PlayerView.Clock(Math.Ceiling(
                    (player.Timeline.Maximum - player.LastSample!.Position) / 1.55))), "调速面板根据片长、位置和所选速度预估剩余时间");
                await Task.Delay(900);
                await CaptureSpeed(player, menu, "speed-pad");
                Check(menu.ActualHeight < 358 && pad.ActualHeight > 150 && pad.Rail.ActualWidth >= 170,
                    "常用档、调速条和连播功能一屏可见");
                host.Width = host.MinWidth;
                host.Height = host.MinHeight;
                menu.IsOpen = false;
                await Task.Delay(210);
                Click(player.Rate);
                menu = player.ActiveMenu!;
                pad = Pad(menu);
                await Until(() => pad.IsVisible && pad.IsArrangeValid, "最小窗口没有打开倍速面板");
                await CaptureSpeed(player, menu, "speed-small");
                Click(player.NextItemButton);
                await Until(() => player.FileIndex == 1 && player.LastSample is { Paused: true, Rate: 1.55 }, "切片未沿用自定义速度");
                Click(pad.Reset);
                Click(RateButton(pad, 2.25));
                await Task.Delay(220);
                Check(!menu.IsOpen && player.LastSample?.Rate == 1.55, "旧倍速面板不能改变下一项");
                SendKey(player, Key.Back);
                await Until(() => player.LastSample?.Rate == 1 && Equals(player.Rate.Content, "1.0×"), "退格键没有恢复一倍速");
                Check(ViewerSettings.Read(settings).Speed == 1.35, "播放中的调整不改变启动偏好");
            }
            finally { await Close(player); }
        }
        finally { temp.Delete(true); }
    }

    private static async Task CaptureSpeed(PlayerView player, ContextMenu menu, string name)
    {
        // 测试窗口在屏幕外，系统会把弹出菜单移入工作区。按播放器里按钮的锚点合成真实面板。
        await CapturePlayer(player, name);
        var path = Path.Combine(_output, name + ".png");
        BitmapSource source;
        using (var input = File.OpenRead(path))
            source = BitmapFrame.Create(input, BitmapCreateOptions.IgnoreImageCache, BitmapCacheOption.OnLoad);
        var bmp = new RenderTargetBitmap(source.PixelWidth, source.PixelHeight, 96, 96, PixelFormats.Pbgra32);
        var image = new RenderTargetBitmap((int)Math.Ceiling(menu.ActualWidth), (int)Math.Ceiling(menu.ActualHeight),
            96, 96, PixelFormats.Pbgra32);
        image.Render(menu);
        var layer = new DrawingVisual();
        var at = player.Rate.TranslatePoint(new Point(), (FrameworkElement)player.Content);
        using (var g = layer.RenderOpen())
        {
            g.DrawImage(source, new Rect(0, 0, bmp.Width, bmp.Height));
            var offset = menu.CustomPopupPlacementCallback(menu.RenderSize, player.Rate.RenderSize, new Point())[0].Point;
            var rect = new Rect(at.X + offset.X, at.Y + offset.Y, menu.ActualWidth, menu.ActualHeight);
            Check(rect.Left >= 0 && rect.Right <= bmp.Width && rect.Top >= 0 && rect.Bottom < at.Y,
                "调速面板位于按钮上方、播放器边界以内");
            g.DrawImage(image, rect);
        }
        bmp.Render(layer);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bmp));
        using var file = File.Create(path);
        png.Save(file);
    }
}
