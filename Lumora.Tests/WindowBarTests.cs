using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using Lumora.Windows;
using Lumora.Windows.Playback;

internal static partial class Program
{
    private static void CaptureDetachedBars(PlayerView player, string source = "window-clear", string target = "window-overlay")
    {
        // 用同一幅视频和正式浮动栏离屏合成，避免为了截图而激活用户桌面上的窗口。
        using var input = File.OpenRead(Path.Combine(_output, source + ".png"));
        var frame = new PngBitmapDecoder(input, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
        var bitmap = new RenderTargetBitmap(frame.PixelWidth, frame.PixelHeight, 96, 96, PixelFormats.Pbgra32);
        var content = new DrawingVisual();
        const double edge = 6;
        var width = frame.PixelWidth - 2 * edge;
        using (var draw = content.RenderOpen())
        {
            draw.DrawImage(frame, new Rect(player.RenderSize));
            foreach (FrameworkElement child in new FrameworkElement[] { player.PlayerBar, player.Controls })
            {
                var border = (Border)child.Parent;
                border.Measure(new Size(width, double.PositiveInfinity));
                double height = border.DesiredSize.Height;
                border.Arrange(new Rect(0, 0, width, height));
                border.UpdateLayout();
                Console.WriteLine($"控件尺寸 · {child.Name} 容器 {border.RenderSize}，控件 {child.RenderSize}，" +
                    $"标题 {player.Movie.RenderSize}，播放 {player.PlayButton.RenderSize}，可用宽度 {width}");
                var rect = new Rect(edge, child == player.PlayerBar ? edge : frame.PixelHeight - edge - height, width, height);
                var bar = new RenderTargetBitmap((int)width, (int)height, 96, 96, PixelFormats.Pbgra32);
                bar.Render(border);
                draw.DrawImage(bar, rect);
            }
        }
        bitmap.Render(content);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using var output = File.Create(Path.Combine(_output, target + ".png"));
        png.Save(output);
        Check(player.PlayerBar.ActualWidth == width && player.Controls.ActualWidth == width &&
            player.Movie.ActualWidth > 50 && player.PlayButton.ActualHeight == 48 &&
            player.PlayerBar.ActualHeight == 56 && player.Controls.ActualHeight == 92,
            "复用正式浮层绘制窗口上下栏，保留标题、播放按钮及四周缩放区域");
    }

    private static async Task WindowBarChecksAsync(string folder)
    {
        Check(PlayerView.CanShowOverlays(DisplayPlacement.Inside, false) &&
            PlayerView.CanShowOverlays(DisplayPlacement.Inside, true) &&
            !PlayerView.CanShowOverlays(DisplayPlacement.Partial, false) &&
            PlayerView.CanShowOverlays(DisplayPlacement.Partial, true) &&
            !PlayerView.CanShowOverlays(DisplayPlacement.Outside, false) &&
            !PlayerView.CanShowOverlays(DisplayPlacement.Outside, true),
            "跨屏窗口改用固定栏，全屏允许边界取整误差，完全离屏均隐藏浮层");
        var file = Path.Combine(folder, "回看练习.mp4");
        var player = new PlayerView(new LocalSelection([file, file])) { Silent = true };
        player.AllowMini();
        player.ApplySettings(new ViewerSettings());
        var host = player.Standalone();
        var chrome = WindowChrome.GetWindowChrome(host);
        Show(host);
        try
        {
            await Ready(player);
            var original = player.Video.RenderSize;
            var engine = player.Engine!;
            var handle = player.Video.Handle;
            var window = host.RenderSize;
            bool Fits() => player.Video.RenderSize == player.RenderSize &&
                player.Video.ActualWidth >= 800 && !player.Stage.Children.Contains(player.Controls);
            bool Docked() => !player.OverlayBars && player.Stage.Children.Contains(player.PlayerBar) &&
                player.Stage.Children.Contains(player.Controls);
            Check(Docked() && !player.AutoHideWindowBars && original.Height < window.Height - 120,
                "普通窗口默认固定显示上下控制栏");
            Click(player.PlayButton);
            await Until(() => player.LastSample?.Paused == true, "未暂停");
            player.Seek(16);
            await Until(() => player.LastSample?.Position is > 15.9 and < 16.1, "定位示例画面失败");
            var paused = player.LastSample!.Position;
            Check(SendKey(player, Key.W), "W 切换窗口控制栏");
            await Until(() => player.OverlayBars && Fits(), $"浮动控制栏未填满窗口，活动状态 {host.IsActive}");
            Check(player.AutoHideWindowBars && !player.IsFullScreen && host.WindowState == WindowState.Normal &&
                host.RenderSize == window && player.LockButton.Visibility == Visibility.Collapsed &&
                WindowChrome.GetWindowChrome(host) == chrome, "窗口大小及拖动边框不变，不展示全屏专属锁定");
            Check(MaximizedFrame.Placement(host) != DisplayPlacement.Outside || !player.BarsOpen,
                "窗口处于屏幕之外时不在其他应用上方弹出控制栏");
            Console.WriteLine($"窗口模式 · 同一窗口 {original.Width} × {original.Height} 到 " +
                $"{player.Video.ActualWidth} × {player.Video.ActualHeight}");
            await Task.Delay(960);
            await CapturePlayer(player, "window-clear");
            CaptureDetachedBars(player);
            Click(player.Screen);
            await Until(() => player.IsFullScreen && player.OverlayBars && player.LockButton.Visibility == Visibility.Visible,
                "窗口自动隐藏切全屏失败");
            Click(player.LockButton);
            SendKey(player, Key.W);
            Check(player.ControlsLocked && player.AutoHideWindowBars, "全屏锁定时 W 无法改变窗口设置");
            SendKey(player, Key.Escape);
            SendKey(player, Key.Escape);
            await Until(() => Fits() && !player.IsFullScreen && player.LockButton.Visibility == Visibility.Collapsed,
                "退出全屏后未恢复窗口浮动控制栏");
            Check(player.OverlayBars && player.Video.Handle == handle && WindowChrome.GetWindowChrome(host) == chrome,
                "返回窗口仍是同一个原生句柄");
            player.SetMini(true);
            Check(player.IsDocked && Docked() && !player.BarsOpen && player.MiniDock.IsVisible,
                "边看边选不残留浮动栏");
            player.SetMini(false);
            await Until(() => player.OverlayBars && Fits(), "退出边看边选后未恢复自动隐藏");
            player.SetFloating(true);
            Check(player.IsFloating && Docked() && !player.BarsOpen, "桌面小窗不另挂全尺寸浮层");
            player.SetFloating(false);
            await Until(() => player.OverlayBars && Fits(), "还原桌面小窗后未恢复自动隐藏");
            for (int i = 0; i < 6; i++)
            {
                SendKey(player, Key.W);
                await Until(Docked, "控制栏未还原");
                SendKey(player, Key.W);
                await Until(() => player.OverlayBars && Fits(), "反复显隐后浮层未恢复");
            }
            Check(player.Engine == engine && player.Video.Handle == handle && player.LastSample!.Paused &&
                Math.Abs(player.LastSample.Position - paused) < .03, "多次切换保持暂停位置、内核和画面");
            host.WindowState = WindowState.Minimized;
            await Task.Delay(220);
            Check(!player.BarsOpen && !player.SeekHint.IsOpen, "最小化不留下浮层");
            host.WindowState = WindowState.Normal;
            host.Width = host.MinWidth;
            host.Height = host.MinHeight;
            await Until(Fits, "最小窗口视频未铺满");
            Click(player.NextItemButton);
            await Until(() => player.FileIndex == 1 && player.LastSample?.Paused == true && Fits(),
                "换片时未保持窗口模式");
            Check(player.AutoHideWindowBars && player.OverlayBars, "换片后不恢复常驻栏");
            SendKey(player, Key.Escape);
            await Until(Docked, "Esc 未能还原窗口控件");
            Check(!player.IsStopping && !player.AutoHideWindowBars && player.Controls.IsVisible &&
                player.SidePanel.Margin == default(Thickness), "Esc 先恢复常驻，移除浮层布局边距");
            Click(player.More);
            var show = player.OptionRows.Children.OfType<Panel>().SelectMany(p => p.Children.OfType<Button>())
                .Single(b => b.Tag as string == "自动隐藏（W）");
            await Until(() => show.IsVisible, "画面设置找不到自动隐藏选项");
            Click(show);
            Check(player.OverlayBars && player.SidePanel.IsVisible, "也可以从右键画面设置切换");
            await Close(player);
            Check(Docked() && !player.BarsOpen && !player.IsFullScreen, "关闭会话回收窗口控制栏和所有弹层");
        }
        finally { if (!player.IsStopping) await Close(player); }

        var auto = new PlayerView(file) { Silent = true };
        auto.ApplySettings(new ViewerSettings(Input: new InputProfile(AutoHideBars: true)));
        Show(auto);
        try
        {
            await Ready(auto);
            await Until(() => auto.OverlayBars && auto.Video.RenderSize == auto.RenderSize, "偏好未自动生效");
            Check(!auto.IsMini && !auto.IsFullScreen, "默认自动隐藏在首帧生效，不强制全屏");
        }
        finally { await Close(auto); }
    }
}
