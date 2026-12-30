using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Lumora.Windows;
using Lumora.Windows.Playback;

internal static partial class Program
{
    private static async Task PictureControlsAsync(string folder)
    {
        Check(PlayerView.PictureLabel(0, 0) == "原画" && PlayerView.PictureLabel(1080, 1920) == "1080P" &&
            PlayerView.PictureLabel(3840, 1608) == "4K" && PlayerView.PictureLabel(7680, 4320) == "8K" &&
            PlayerView.PictureLabel(double.NaN, 1080) == "原画", "按视频尺寸显示清晰度，支持竖屏和宽幅片源");
        var file = Path.Combine(folder, "回看练习.mp4");
        var player = new PlayerView(new LocalSelection([file, file])) { Silent = true };
        player.AllowMini();
        player.ApplySettings(new ViewerSettings(Speed: 1.25));
        var host = player.Standalone();
        Show(host);
        try
        {
            await Ready(player);
            Click(player.PlayButton);
            await Until(() => player.LastSample?.Paused == true && player.Quality.IsVisible, "未显示单一片源的画面入口");
            var sourceHeight = player.Engine!.Number("height");
            Check(sourceHeight is 360 or 720 && player.Quality.Content as string == $"{sourceHeight:0}P" &&
                !player.VersionButton.IsVisible,
                "单一片源显示解码尺寸，不提供不存在的版本");
            Click(player.CommentButton);
            Check(player.OptionsPanel.IsVisible && player.LiveSignal.Text.Contains("XML"), "未载入弹幕时底栏打开弹幕设置");
            Click(player.CommentButton);
            Check(!player.OptionsPanel.IsVisible, "再次点击收起弹幕侧栏");
            await Task.Delay(1050);
            await CapturePlayer(player, "transport");
            Click(player.Quality);
            var engine = player.Engine!;
            var at = player.LastSample!.Position;
            IEnumerable<FrameworkElement> Entries() => player.OptionRows.Children.OfType<Panel>()
                .SelectMany(panel => panel.Children.OfType<FrameworkElement>());
            Button Action(string tag) => Entries().OfType<Button>().Single(b => b.Tag?.ToString() == tag);
            Slider SliderFor(string tag) => Entries().OfType<Slider>().Single(b => b.Tag?.ToString() == tag);
            var jump = Action("画面调色");
            await Until(() => jump.IsVisible && jump.ActualHeight > 0 && player.OptionScroll.ScrollableHeight > 0,
                "未显示画面快捷入口");
            await CapturePlayer(player, "picture-links");
            Click(jump);
            await Until(() => player.OptionScroll.VerticalOffset > 0, "没有跳到调色设置");
            var vivid = Action("鲜明");
            double y = vivid.TranslatePoint(new Point(), player.OptionScroll).Y;
            Check(y >= 0 && y + vivid.ActualHeight <= player.OptionScroll.ViewportHeight, "调色预设在视口内完整可见");
            await CapturePlayer(player, "picture-natural");
            Click(Action("鲜明"));
            await Until(() => engine.Number("saturation") == 14 && engine.Number("contrast") == 7, "鲜明调色未生效");
            await CapturePlayer(player, "picture-vivid");
            DiffPicture("picture-natural", "picture-vivid", true);
            var slider = SliderFor("brightness");
            var oldReset = Action("原色");
            for (int i = -35; i <= 25; i++) slider.Value = i;
            await Until(() => engine.Number("brightness") == 25, "连续拖动未应用最终值");
            Click(Action("brightness-reset"));
            await Until(() => engine.Number("brightness") == 0, "单项还原未到达内核");
            Check(engine.Number("saturation") == 14, "拖动亮度并单独还原，不影响其他调色参数");
            Click(Action("原色"));
            await Until(() => engine.Number("saturation") == 0 && engine.Number("contrast") == 0, "原色未还原");
            await CapturePlayer(player, "picture-restored");
            DiffPicture("picture-natural", "picture-restored", false);
            Check(SendKey(player, Key.R), "接收旋转快捷键");
            await Until(() => engine.Number("video-rotate") == 90, "旋转没有送达内核");
            await Task.Delay(970);
            await CapturePlayer(player, "picture-rotated");
            DiffPicture("picture-natural", "picture-rotated", true);
            for (int i = 0; i < 3; i++) Click(Action("旋转 90°"));
            await Until(() => engine.Number("video-rotate") == 0, "连续按三次未回到原方向");
            for (int i = 0; i < 4; i++) Click(Action("放大画面"));
            await Until(() => Math.Abs(Math.Pow(2, engine.Number("video-zoom")) - 1.4) < .001, "140% 缩放错误");
            Click(Action("裁切铺满"));
            await Until(() => engine.Number("panscan") == 1 && engine.Number("video-zoom") == 0, "铺满与手动缩放叠加");
            Click(Action("还原画面"));
            await Until(() => engine.Number("panscan") == 0 && engine.Number("video-rotate") == 0, "还原画面无效");
            Check(player.Engine == engine && player.LastSample!.Position == at && player.LastSample.Paused,
                "四次旋转、缩放、裁切、还原均保留原内核和暂停帧");
            Click(Action("提亮暗部"));
            await Until(() => engine.Number("gamma") == 12, "提亮暗部失败");
            Click(Action("放大画面"));
            Click(Action("旋转 90°"));
            Click(player.NextItemButton);
            await Until(() => player.FileIndex == 1 && player.LastSample?.Paused == true && player.Engine?.Number("gamma") == 12,
                "切换文件未保留当前调色");
            Check(player.Engine?.Number("video-rotate") == 0 && player.Engine.Number("video-zoom") == 0,
                "本次播放保留调色，换文件不继承旋转与缩放");
            slider.Value = 31;
            Click(oldReset);
            await Task.Delay(240);
            Check(player.Engine!.Number("brightness") == 2 && player.Engine.Number("gamma") == 12 &&
                SliderFor("brightness") != slider, "旧滑块和已失效的预设按钮不能覆盖新文件的画面");
            Click(player.More);
            await CheckActionWidths(player, host);
            SendKey(player, Key.W);
            await Until(() => player.OverlayBars, "未切换为浮动栏");
            await CheckActionWidths(player, host);
        }
        finally { await Close(player); }
    }

    private static void DiffPicture(string before, string after, bool different)
    {
        byte[] Read(string name)
        {
            using var file = File.OpenRead(Path.Combine(_output, name + "-video.png"));
            var source = new PngBitmapDecoder(file, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            var image = new FormatConvertedBitmap(source.Frames[0], PixelFormats.Bgr24, null, 0);
            var data = new byte[image.PixelWidth * image.PixelHeight * 3];
            image.CopyPixels(data, image.PixelWidth * 3, 0);
            return data;
        }
        var a = Read(before);
        var b = Read(after);
        Check(a.Length == b.Length, "对比画面尺寸一致");
        int count = 0;
        for (int i = 0; i < a.Length; i += 3)
            if (Math.Abs(a[i] - b[i]) + Math.Abs(a[i + 1] - b[i + 1]) + Math.Abs(a[i + 2] - b[i + 2]) > 6) count++;
        Console.WriteLine($"画面核对 · {before} / {after}，明显差异 {count} / {a.Length / 3} 像素");
        Check(different ? count > a.Length / 30 : count < 100, different ? "原生画面实际变化" : "原色还原后接近原始画面");
    }

    private static async Task CheckActionWidths(PlayerView player, Window host)
    {
        // 同时构造最长的底栏组合，检查真正的 WPF 排版和边界，不能只按文本长度估算。
        player.Chapters.Visibility = Visibility.Visible;
        player.SubtitleButton.Content = "双字幕";
        player.VersionButton.Visibility = Visibility.Visible;
        player.CommentState.Text = "弹幕开";
        int issues = 0;
        bool floating = player.OverlayBars;
        var kind = floating ? "窗口浮动栏" : "固定底栏";
        int[] widths = [820, 879, 880, 959, 960, 1000, 1024, 1040, 1050, 1060, 1120, 1160, 1180, 1190, 1220, 1310, 1366, 1700];
        var cases = floating ? widths.Concat(widths.Select(w => w + 12)).Distinct().Order().ToArray() : widths;
        foreach (int width in cases)
        {
            host.Width = width;
            await Task.Delay(55);
            int available = width - (floating ? 12 : 0);
            if (available >= 1000) player.VersionName.Text = "1080P";
            host.UpdateLayout();
            var bar = player.Controls;
            if (floating)
            {
                // 在离屏窗口里排版正式弹层，检查四周留出缩放热区后的实际可用宽度。
                var border = (Border)bar.Parent;
                border.Measure(new Size(available, double.PositiveInfinity));
                border.Arrange(new Rect(0, 0, available, border.DesiredSize.Height));
                border.UpdateLayout();
            }
            var left = player.PlaybackActions.TranslatePoint(new Point(), bar).X;
            var end = player.Screen.TranslatePoint(new Point(player.Screen.ActualWidth, 0), bar).X;
            var transport = player.AheadTen.TranslatePoint(new Point(player.AheadTen.ActualWidth, 0), bar).X;
            Console.WriteLine($"{kind} · {width}，前进结束 {transport:0.#}，操作区起点 {left:0.#}，全屏结束 {end:0.#}");
            bool fits = Math.Abs(bar.ActualWidth - available) < 1 && left >= transport + 3 &&
                end <= available - 7 && player.CommentButton.ActualWidth >= 28 &&
                player.PlaybackActions.RenderSize.Width >= player.PlaybackActions.Children.OfType<FrameworkElement>()
                    .Where(e => e.Visibility == Visibility.Visible).Sum(e => e.ActualWidth + e.Margin.Left + e.Margin.Right) - 1;
            if (!fits) { issues++; Console.WriteLine($"底栏发生遮挡 · {width}"); }
        }
        Check(issues == 0, $"{kind}在 {cases.Length} 种宽度下同时显示双字幕、章节和版本按钮，无重叠");
    }
}
