using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Lumora.Windows;
using Lumora.Windows.Playback;

internal static partial class Program
{
    private static void CheckFrameBounds()
    {
        var pixels = new int[] { 0x00234567, 0x21456789, 0x01123456, 0, 0x00030927, 0x11123456, 0x00111315, 0 };
        var pinned = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try
        {
            var address = pinned.AddrOfPinnedObject();
            var small = MpvEngine.Downsample(address, 32, 3, 2, 16)!;
            var copy = new int[6];
            small.CopyPixels(copy, 12, 0);
            Check(small.PixelWidth == 3 && small.PixelHeight == 2 && small.IsFrozen &&
                copy.Select(p => p & 0xffffff).SequenceEqual(pixels.Where((_, i) => i % 4 != 3).Select(p => p & 0xffffff)),
                "正确读取带行尾填充的 BGR 并忽略未定义的第四分量");
            Check(MpvEngine.Downsample(0, 32, 3, 2, 16) == null && MpvEngine.Downsample(address, 27, 3, 2, 16) == null &&
                MpvEngine.Downsample(address, 32, 3, 2, -16) == null && MpvEngine.Downsample(address, 32, 3, 2, 8) == null &&
                MpvEngine.Downsample(address, 32, 0, 2, 16) == null && MpvEngine.Downsample(address, nuint.MaxValue, 3, 2, 16) == null &&
                MpvEngine.Downsample(address, 32, long.MaxValue, long.MaxValue, long.MaxValue) == null,
                "拒绝空指针、短缓冲区、负或过短步长及超大尺寸，不读取无效内存");
            var history = new PlayedFrames();
            for (int i = 1; i < 80; i++) history.Add(i * 10, small);
            Check(history.Count == 64 && history.Nearby(150) == null && history.Nearby(160)?.Position == 160 &&
                history.Nearby(785) == null && history.Nearby(787)?.Position == 790,
                "最多保留 64 张，仅显示邻近 3.5 秒内的已播画面");
        }
        finally { pinned.Free(); }
    }

    private static async Task CheckFramesAsync(string folder)
    {
        CheckFrameBounds();
        var initial = new ViewerSettings();
        ViewerSettings? edited = null;
        var form = new SettingsPane(initial, null, next => edited = next, null);
        form.PreviewFrames.IsChecked = true;
        Click(form.Save);
        Check(!initial.PreviewFrames && edited is { PreviewFrames: true }, "回看预览默认关闭，离线也可主动开启");
        var file = Path.Combine(folder, "回看练习.mp4");
        var player = new PlayerView(new LocalSelection([file, file])) { Silent = true };
        player.ApplySettings(edited!);
        Show(player);
        try
        {
            await Ready(player);
            await Until(() => player.HistoryFrames.Count > 0, "预览没有取得纯视频帧", 19000);
            Click(player.PlayButton);
            await Until(() => player.LastSample is { Paused: true }, "暂停失败");
            double actual = player.LastSample!.Position;
            var frame = player.HistoryFrames.Nearby(actual)!;
            var dpi = VisualTreeHelper.GetDpi(player.Video);
            var width = player.Video.ActualWidth * dpi.DpiScaleX;
            var height = player.Video.ActualHeight * dpi.DpiScaleY;
            var engine = player.Engine!;
            var sourceWidth = engine.Number("width");
            var sourceHeight = engine.Number("height");
            var picture = frame.Picture;
            Console.WriteLine($"画面 · 片源 {sourceWidth} × {sourceHeight}，视口 {width} × {height}，缩略图 {picture.PixelWidth} × {picture.PixelHeight}");
            if (width < sourceWidth && height < sourceHeight)
            {
                // scaled 包含视口黑边，按物理像素验证宽高比，允许 DPI 取整带来一像素差异。
                var scale = Math.Min(224 / width, 126 / height);
                Check(picture.IsFrozen && picture.PixelWidth <= 224 && picture.PixelHeight <= 126 &&
                    (picture.PixelWidth == 224 || picture.PixelHeight == 126) &&
                    Math.Abs(picture.PixelWidth - width * scale) <= 1 &&
                    Math.Abs(picture.PixelHeight - height * scale) <= 1, "缩放预览保持视口比例并完整放入 224 × 126");
            }
            else
                Check(picture is { PixelWidth: 224, PixelHeight: 126, IsFrozen: true }, "实际解码帧缩成 224 × 126");
            int stride = picture.PixelWidth * 4;
            var pixels = new byte[stride * picture.PixelHeight];
            picture.CopyPixels(pixels, stride, 0);
            Check(pixels.Where((_, i) => i % 4 != 3).Distinct().Take(25).Count() > 20, "缩略图来自有细节的真实画面");
            player.SetPreview(actual, 0);
            Check(player.ChapterStill.Source == frame.Picture && player.ChapterCaption.Text.Contains("已播画面") &&
                player.SeekHint.HorizontalOffset == 0, "命中已播画面并在时间轴左端对齐");
            player.SetPreview(55, player.Timeline.ActualWidth);
            Check(player.ChapterStill.Source == null && player.PreviewPicture.Visibility == Visibility.Collapsed &&
                player.PositionHint.Text.Contains("00:55"), "未播位置清除旧图，保留目标时间");
            player.Seek(29);
            await Until(() => player.LastSample.Position is > 28.9 and < 29.2, "定位失败");
            await Task.Delay(2870);
            Check(player.HistoryFrames.Count == 1 && player.HistoryFrames.Nearby(29) == null, "暂停跳转不取帧");
            Click(player.PlayButton);
            await Until(() => player.HistoryFrames.Nearby(29) != null, "恢复播放后未更新缩略图");
            Click(player.PlayButton);
            await Until(() => player.LastSample.Paused, "暂停失败");
            player.Seek(50);
            await Until(() => player.LastSample.Position is > 49.9 and < 50.2, "定位到 50 秒失败");
            player.SetPreview(29, 6 + 29 * (player.Timeline.ActualWidth - 12) / player.Timeline.Maximum);
            player.SeekHint.IsOpen = true;
            await Task.Delay(800);
            PrintFrameBounds(player);
            await CapturePlayer(player, "played-preview");
            Check(player.ChapterStill.Source != null && player.LastSample.Position is > 49.9 and < 50.2 &&
                player.PreviewCard.ActualWidth is >= 239 and <= 245 && player.PreviewCard.ActualHeight >= 155 &&
                player.SeekHint.VerticalOffset < -154 && player.PreviewPicture.ActualWidth >= 223,
                "回看 29 秒处完整显示图片、时间和标签，不改变当前播放位置");
            DeactivateWindow(Window.GetWindow(player));
            await Until(() => !player.SeekHint.IsOpen && player.ChapterStill.Source == null, "失焦后回看预览没有收起");
            HoverPlayer(player, 29);
            await Until(() => player.SeekHint.IsOpen && player.ChapterStill.Source != null, "重新悬停后未显示已播画面");
            Check(player.ChapterStill.Source == player.HistoryFrames.Nearby(29)?.Picture &&
                player.LastSample is { Paused: true, Position: > 49.9 and < 50.2 },
                "窗口停用时收起回看，重新悬停仍显示已播帧并保留原暂停位置");
            player.SeekHint.IsOpen = false;
            Click(player.More);
            var disable = player.OptionRows.Children.OfType<Panel>().SelectMany(row => row.Children.OfType<Button>())
                .Single(b => Equals(b.Tag, "关闭采集"));
            player.UpdateLayout();
            await Task.Delay(250);
            player.OptionScroll.ScrollToVerticalOffset(disable.TranslatePoint(new Point(), player.OptionRows).Y - 92);
            await Task.Delay(220);
            await CapturePlayer(player, "played-options");
            Click(disable);
            Check(player.HistoryFrames.Count == 0 && player.ChapterStill.Source == null, "关闭回看预览立即清空旧图");
            await EnableHistoryFrames(player);
            SendKey(player, Key.Escape);
            Click(player.PlayButton);
            await Until(() => player.HistoryFrames.Count > 0, "重新启用未生成预览");
            Click(player.PlayButton);
            await Until(() => player.LastSample.Paused, "换片前暂停失败");
            Click(player.NextItemButton);
            await Until(() => player.FileIndex == 1 && player.LastSample is { Paused: true }, "原窗换片未完成");
            Check(player.HistoryFrames.Count == 0 && player.ChapterStill.Source == null, "换片即清空已播缩略图，即使文件内容相同");
        }
        finally { await Close(player); }
    }

    private static void PrintFrameBounds(PlayerView player)
    {
        foreach (var element in new[] { player.PreviewCard, (FrameworkElement)player.PreviewPicture.Parent,
            player.PreviewPicture, player.ChapterStill, player.PositionHint })
            Console.WriteLine($"预览 · {element.Name} / {element.Visibility} / 实际 {element.RenderSize} / 期望 {element.DesiredSize}");
        Console.WriteLine($"偏移 · {player.SeekHint.HorizontalOffset} / {player.SeekHint.VerticalOffset}");
    }

    private static async Task EnableHistoryFrames(PlayerView player)
    {
        var enable = player.OptionRows.Children.OfType<Panel>().SelectMany(row => row.Children.OfType<Button>())
            .Single(b => Equals(b.Tag, "增加已播画面"));
        player.UpdateLayout();
        enable.BringIntoView();
        await Until(() => enable.IsVisible && enable.ActualWidth > 0 &&
            enable.TranslatePoint(new Point(), player.OptionScroll).Y >= 0 &&
            enable.TranslatePoint(new Point(0, enable.ActualHeight), player.OptionScroll).Y <= player.OptionScroll.ActualHeight,
            "开启已播画面的按钮没有完整进入视口");
        Click(enable);
    }

    private static async Task FrameWithChapters(PlayerView player, ImageSource chapter)
    {
        Click(player.More);
        await EnableHistoryFrames(player);
        SendKey(player, Key.Escape);
        player.Seek(36);
        await Until(() => player.LastSample is { Paused: true, Position: > 35.9 and < 36.2 }, "章节内定位失败");
        Click(player.PlayButton);
        await Until(() => player.HistoryFrames.Count > 0, "服务器点播未取到回看画面", 19000);
        Click(player.PlayButton);
        await Until(() => player.LastSample?.Paused == true, "点播暂停失败");
        var at = player.LastSample!.Position;
        player.SetPreview(70, 730);
        player.SetPreview(at, 495);
        var image = player.ChapterStill.Source;
        await Task.Delay(500);
        Check(image != null && image != chapter && player.ChapterStill.Source == image && player.ChapterCaption.Text.Contains("已播画面"),
            "真实点播优先显示更近的已播帧，晚返回的章节图不能覆盖它");
        player.SetPreview(24.1, 301);
        Check(player.ChapterStill.Source == chapter && player.ChapterCaption.Text.Contains("章节起点"),
            "章节起点附近回退服务端缓存图");
    }
}
