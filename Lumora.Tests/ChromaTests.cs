using System.IO;
using System.Windows.Media.Imaging;
using Lumora.Windows;
using Lumora.Windows.Playback;

internal static partial class Program
{
    private static async Task CheckChroma444Async(string folder)
    {
        foreach (int depth in new[] { 8, 10, 12 })
        {
            string name = $"HEVC-444-{depth}";
            string file = Path.Combine(folder, name + ".mkv");
            if (!File.Exists(file)) throw new FileNotFoundException("请用 --chroma 生成全部 4:4:4 样片。", name);
            FormatConvertedBitmap? reference = null;
            foreach (var mode in new[] { DecoderMode.Software, DecoderMode.Auto, DecoderMode.CopyBack })
            {
                var player = new PlayerView(file) { Silent = true };
                player.ApplySettings(new ViewerSettings(Decoder: mode));
                Show(player);
                try
                {
                    await Ready(player);
                    var engine = player.Engine!;
                    await Until(() => engine.Number("time-pos") >= .6, "4:4:4 未连续出画");
                    Click(player.PlayButton);
                    await Until(() => player.LastSample is { Paused: true }, "未能暂停 4:4:4 样片");
                    player.Seek(2.2);
                    await Until(() => player.LastSample is { Paused: true, Position: > 2.17 and < 2.26 } &&
                        engine.Get("seeking") == "no", "4:4:4 精确定位未完成");
                    string? path = engine.Get("hwdec-current");
                    string? pix = engine.Get("video-params/hw-pixelformat") ?? engine.Get("video-params/pixelformat");
                    bool fallback = path == "no";
                    bool container = !fallback && depth > 8 && SignalOverview.Depth(pix) == "16 bit";
                    string details = $"{name} · {mode} · {path} · {pix}";
                    Check((fallback || mode != DecoderMode.Software && path != null &&
                            MpvEngine.DecoderOption(mode).Split(',').Contains(path)) &&
                        engine.Get("video-format") == "hevc" && SignalOverview.Chroma(pix) == "4:4:4" &&
                        (container || SignalOverview.Depth(pix) == $"{depth} bit") &&
                        engine.Get("audio-codec-name") == "aac" && !PlayerView.MissingVideoFrame(engine),
                        $"{details} · 取帧格式与解码偏好正确");
                    var image = await RenderedPixelsAsync(engine, Path.Combine(_output, $"{name}-{mode}.png"));
                    if (reference == null) reference = image;
                    else CompareChroma(reference, image, details);
                    Click(player.InfoButton);
                    await Until(() => player.SignalSummary?.Codec.Text.Contains("4:4:4") == true, "播放信息未显示 4:4:4");
                    var signal = player.SignalSummary!;
                    Check(signal.Codec.Text.Contains(container ? "16 位存储" : $"{depth} bit") &&
                        (path != "nvdec-copy" || signal.PathName.Text.Contains("NVDEC")),
                        $"{details} · 区分原始精度与解码后的存储格式");
                    if (depth == 10 && mode == DecoderMode.Auto)
                    {
                        await CapturePlayer(player, "chroma-444");
                        Click(signal.Adjust);
                        await Until(() => player.OptionsPanel.IsVisible && player.OptionScroll.VerticalOffset > 0,
                            "无法从 4:4:4 的播放信息打开解码卡片");
                        var card = player.OptionRows.Children.OfType<DecoderCard>().Single();
                        Check(card.Format.Text == signal.Codec.Text && card.Route.Text == signal.PathName.Text &&
                            (!container || card.Format.ToolTip?.ToString()?.Contains("16 位存储") == true),
                            "解码卡片和播放信息一致，区分 4:4:4 存储位数与源色深");
                        await CapturePlayer(player, "chroma-route");
                    }
                }
                finally { await Close(player); }
            }
        }
    }

    // 与同一位置的软件解码画面逐通道对照。对齐时间戳后比较渲染器最终输出，能发现通道错位、偏色和亮度截断。
    private static void CompareChroma(FormatConvertedBitmap expected, FormatConvertedBitmap actual, string description)
    {
        int w = expected.PixelWidth, h = expected.PixelHeight;
        if (w != actual.PixelWidth || h != actual.PixelHeight || w < 300 || h < 200)
            throw new InvalidOperationException($"{description} 的画面尺寸不一致");
        var a = new byte[w * h * 3];
        var b = new byte[a.Length];
        expected.CopyPixels(a, w * 3, 0);
        actual.CopyPixels(b, w * 3, 0);
        long sum = 0;
        int outliers = 0;
        int[] primaries = [0, 0, 0];
        for (int i = 0; i < b.Length; i++)
        {
            int delta = Math.Abs(b[i] - a[i]);
            sum += delta;
            if (delta > 12) outliers++;
            if (b[i] > 200 && b[i / 3 * 3 + (i + 1) % 3] < 55 && b[i / 3 * 3 + (i + 2) % 3] < 55)
                primaries[i % 3]++;
        }
        double error = sum / (double)b.Length;
        double ratio = outliers * 100d / b.Length;
        Check(primaries.Min() > w * h / 100 && error < 3 && ratio < 2,
            $"{description} · 对照软解，通道平均绝对误差 {error:F3} / 255，差值超过 12 的占比 {ratio:F3}%");
    }
}
