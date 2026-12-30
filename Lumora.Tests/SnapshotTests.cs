using System.IO;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Lumora.Windows.Playback;

internal static partial class Program
{
    private static async Task CheckScreenshotsAsync(PlayerView player, string temp)
    {
        string folder = Path.Combine(temp, "截图 验收");
        player.ScreenshotFolder = folder;
        var mpv = player.Engine!;
        var time = mpv.Number("time-pos");
        Click(player.SnapshotButton);
        player.SaveFrame(true);
        await Until(() => player.LastScreenshot != null || player.SnapshotButton.IsEnabled, "截图命令没有完成");
        Check(player.LastScreenshot != null && Directory.GetFiles(folder).Length == 1, "截图写入中合并连点，内核确认后再提示成功");
        await Until(() => mpv.Number("osd-margin-y") == 108, "截图提示未避开顶部副字幕");
        var withText = player.LastScreenshot!;
        player.SaveFrame(false);
        await Until(() => player.LastScreenshot != null, "未完成纯画面截图");
        string plain = player.LastScreenshot!;
        Check(plain != withText && Path.GetExtension(plain) == ".png" && Directory.GetFiles(folder).Length == 2 &&
            !Path.GetFileName(plain).Contains(player.Movie.Text), "截图文件名唯一，保存在独立目录且不含片名");
        File.Copy(plain, Path.Combine(_output, "plain.png"), true);
        File.Copy(withText, Path.Combine(_output, "with-captions.png"), true);

        static byte[] Pixels(string file)
        {
            using var stream = File.OpenRead(file);
            var codec = new PngBitmapDecoder(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            var frame = new FormatConvertedBitmap(codec.Frames[0], PixelFormats.Bgra32, null, 0);
            if (frame.PixelWidth != 640 || frame.PixelHeight != 360) throw new InvalidOperationException("未使用原片分辨率");
            var bytes = new byte[frame.PixelWidth * 4 * frame.PixelHeight];
            frame.CopyPixels(bytes, frame.PixelWidth * 4, 0);
            return bytes;
        }
        var a = Pixels(plain);
        var b = Pixels(withText);
        int Changes(int y, int rows)
        {
            int count = 0;
            for (int i = y * 640 * 4; i < (y + rows) * 640 * 4; i += 4)
                if (Math.Abs(a[i] - b[i]) > 32) count++;
            return count;
        }
        int top = Changes(0, 65), middle = Changes(65, 230), bottom = Changes(295, 65);
        Console.WriteLine($"截图差异像素 · 上 {top}，中 {middle}，下 {bottom}");
        Check(top > 100 && bottom > 100 && middle == 0 && mpv.Get("pause") == "yes" &&
            Math.Abs(mpv.Number("time-pos") - time) < .02, "两份 640 × 360 PNG 只有双字幕区域差异，不含窗口控件，暂停帧未变化");
        Click(player.More);
        Click(player.CaptionTab);
        Button Setting(string tag) => player.OptionRows.Children.OfType<Panel>().SelectMany(row => row.Children.OfType<Button>())
            .Single(button => Equals(button.Tag, tag));
        Click(Setting("60%"));
        Click(Setting("120 尼特"));
        await Until(() => mpv.Get("sub-color") == "#99FFFFFF" && mpv.Get("sub-outline-color") == "#99000000" &&
            mpv.Number("sub-hdr-peak") == 120, "字幕外观参数未生效");
        player.OptionScroll.ScrollToBottom();
        await Task.Delay(280);
        await CapturePlayer(player, "caption-style");
        player.SaveFrame(true);
        await Until(() => player.LastScreenshot != null, "未取得不透明度调整后的截图");
        var dim = Pixels(player.LastScreenshot!);
        File.Copy(player.LastScreenshot!, Path.Combine(_output, "subtitles-60.png"), true);
        long Delta(byte[] picture, int from, int to)
        {
            long sum = 0;
            for (int i = from * 640 * 4; i < to * 640 * 4; i++) sum += Math.Abs(picture[i] - a[i]);
            return sum;
        }
        double Ratio(int from, int to) => (double)Delta(dim, from, to) / Delta(b, from, to);
        Console.WriteLine($"不透明度调整后字幕区与原画差异之比 · 上 {Ratio(0, 65):P1}，下 {Ratio(295, 360):P1}");
        Check(Ratio(0, 65) is > .3 and < .95 && Ratio(295, 360) is > .3 and < .95 &&
            Delta(dim, 65, 295) == 0 && Math.Abs(mpv.Number("time-pos") - time) < .02,
            "调整文字不透明度后主副字幕同时变淡，暂停画面其余区域像素完全相同");
        Click(Setting("标准 203"));
        await Until(() => mpv.Get("sub-hdr-peak") == "sdr", "HDR 字幕亮度未恢复标准值");
        Click(Setting("300 尼特"));
        Click(Setting("80%"));
        await Until(() => mpv.Get("sub-color") == "#CCFFFFFF" && mpv.Number("sub-hdr-peak") == 300,
            "字幕外观切换未完成");
        Click(player.More);
        player.ScreenshotFolder = plain;
        player.SaveFrame(false);
        await Until(() => player.SnapshotButton.IsEnabled && player.Info.Text.Contains("截图失败"), "不可写目录没有错误提示");
        Check(player.LastScreenshot == null && !player.Recovery.IsVisible && player.Engine == mpv, "截图写入失败不会中断视频或误报保存");
        player.ScreenshotFolder = folder;
    }
}
