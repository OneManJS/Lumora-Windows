using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Lumora.Windows;
using Lumora.Windows.Playback;

internal static partial class Program
{
    private static async Task CheckHdrMappingAsync(string directory)
    {
        var rows = new List<object>();
        var presets = await CurvePreferenceAsync();
        var reference = new Dictionary<(int, SdrCurve), double[]>();
        foreach (var decoder in new[] { DecoderMode.Auto, DecoderMode.Software })
        {
            string[] names = ["PQ-1000.mkv", "PQ-4000.mkv", "Angle-AVC.mkv"];
            var player = new PlayerView(new LocalSelection(names.Select(n =>
                Path.GetFullPath(Path.Combine(directory, n))).ToArray())) { Silent = true };
            player.ApplySettings(presets with { Decoder = decoder, LocalPreview = false });
            var host = player.Standalone();
            host.Width = 1312;
            host.Height = 888;
            Show(host);
            try
            {
                await Ready(player);
                Click(player.PlayButton);
                await Until(() => player.LastSample is { Paused: true }, "灰阶测试无法暂停");
                var surface = player.Engine!.Video;
                for (int i = 0; i < 2; i++)
                {
                    if (i > 0)
                    {
                        Click(player.NextItemButton);
                        await Until(() => player.FileIndex == i && player.LastSample is { Paused: true }, "亮度测试换片失败");
                    }
                    int peak = i == 0 ? 1000 : 4000;
                    var engine = player.Engine!;
                    await Until(() => engine.Number("video-params/max-cll") == peak && engine.Number("video-params/max-fall") == 400 &&
                        engine.Number("video-target-params/max-luma") == 203, "未读取到片源和渲染目标亮度");
                    Check(PlayerView.HdrInput(engine) && engine.Video == surface && engine.Get("video-params/gamma") == "pq" &&
                        engine.Get("video-target-params/primaries") == "bt.709" &&
                        engine.Get("tone-mapping") == "hable", $"{decoder} · {peak} 尼特灰阶进入已保存的高光细节模式");
                    Click(player.More);
                    Button Action(string name) => player.OptionRows.Children.OfType<Panel>()
                        .SelectMany(p => p.Children.OfType<Button>()).Single(b => Equals(b.Tag, name));
                    var link = Action("高光细节");
                    await Until(() => link.IsVisible && link.ActualWidth > 60 && link.IsArrangeValid && player.OptionScroll.ScrollableHeight > 0,
                        "HDR 曲线选项没有完成布局");
                    var heading = player.OptionRows.Children.OfType<TextBlock>().Single(t => t.Text == "屏幕与色彩");
                    double offset = player.OptionScroll.VerticalOffset + heading.TranslatePoint(new Point(), player.OptionScroll).Y;
                    player.OptionScroll.ScrollToVerticalOffset(Math.Max(0, offset - 110));
                    await Until(() => link.TranslatePoint(new Point(), player.OptionScroll).Y >= 0 &&
                        link.TranslatePoint(new Point(0, link.ActualHeight), player.OptionScroll).Y < player.OptionScroll.ActualHeight,
                        "HDR 曲线选项滚动后仍被遮挡");
                    await Task.Delay(780);
                    Check(link.IsVisible && link.ActualWidth > 60, "HDR 输入、SDR 输出时可以调整曲线");
                    if (i == 0 && decoder == DecoderMode.Auto)
                    {
                        await CapturePlayer(player, "hdr-map");
                        Click(player.InfoButton);
                        await Until(() => player.StatsPanel.IsVisible, "没有打开亮度信息");
                        await CapturePlayer(player, "hdr-signal");
                        Click(player.More);
                    }
                    double position = player.LastSample!.Position;
                    var readings = new Dictionary<SdrCurve, double[]>();
                    foreach (var curve in new[] { SdrCurve.Balanced, SdrCurve.Highlights, SdrCurve.Midtones })
                    {
                        Click(Action(OutputProfile.Name(curve)));
                        string alg = curve switch { SdrCurve.Balanced => "bt.2390", SdrCurve.Highlights => "hable", _ => "mobius" };
                        await Until(() => engine.Get("tone-mapping") == alg && player.Output.Curve == curve, "HDR 曲线切换未生效");
                        // 等待内核操作提示淡出，取窗口渲染结果而不是原始解码帧。
                        await Task.Delay(965);
                        var path = Path.Combine(_output, $"{peak}-{decoder}-{curve}.png");
                        var values = readings[curve] = await ReadHdrPixelsAsync(engine, path);
                        var rounded = values.Select(n => Math.Round(n, 1)).ToArray();
                        Console.WriteLine($"HDR 灰阶 · {peak} · {engine.Get("hwdec-current")} · {alg} · {string.Join(", ", rounded)}");
                        rows.Add(new { peak, decoder = decoder.ToString(), actual = engine.Get("hwdec-current"), alg, values = rounded });
                        Check(values[0] < 2 && values[^1] >= 248 && values.Zip(values.Skip(1)).All(p => p.Second - p.First > .3) &&
                            player.Engine == engine && player.LastSample is { Paused: true } sample &&
                            Math.Abs(sample.Position - position) < .08, $"{decoder} · {peak} · {alg} 的 20 档灰阶保持递增，无错位或跳播");
                        if (decoder == DecoderMode.Auto) reference[(peak, curve)] = values;
                        else
                        {
                            double difference = values.Zip(reference[(peak, curve)]).Max(p => Math.Abs(p.First - p.Second));
                            Check(difference < 4, $"硬件优先与强制软解的渲染灰阶最大差异 {difference:F2} / 255");
                        }
                    }
                    var balanced = readings[SdrCurve.Balanced];
                    var high = readings[SdrCurve.Highlights];
                    var mid = readings[SdrCurve.Midtones];
                    Check(high[^1] - high[^2] > balanced[^1] - balanced[^2] + 5 &&
                        mid[11] > high[11] + 10, "高光档拉开亮部差值，明亮档提高 100 尼特输入的中间亮度");
                    Click(Action("跟随显示器"));
                    await Until(() => engine.Get("tone-mapping") == "auto" && !Action("明亮中调").IsVisible, "自动输出没有停用自定映射");
                    player.SelectCurve(SdrCurve.Highlights);
                    Check(player.Output.Curve == SdrCurve.Midtones, "自动输出不接受已失效的曲线操作");
                    Click(Action("SDR 屏幕"));
                    await Until(() => engine.Get("tone-mapping") == "mobius", "未恢复上次选择的曲线");
                    Click(Action("高光细节"));
                    await Until(() => engine.Get("tone-mapping") == "hable", "换片准备未完成");
                    Click(player.More);
                }
                Click(player.NextItemButton);
                await Until(() => player.FileIndex == 2 && player.LastSample is { Paused: true }, "无法换回普通画面");
                Click(player.More);
                Check(!PlayerView.HdrInput(player.Engine!) &&
                    !player.OptionRows.Children.OfType<TextBlock>().Any(t => t.Text == "HDR 转 SDR" && t.IsVisible),
                    "回到普通画面后不沿用 HDR 专用入口");
            }
            finally { await Close(player); }
            File.WriteAllText(Path.Combine(_output, "HDR灰阶.json"), JsonSerializer.Serialize(rows,
                new JsonSerializerOptions { WriteIndented = true }));
        }
    }

    private static async Task<FormatConvertedBitmap> RenderedPixelsAsync(MpvEngine engine, string path)
    {
        var reply = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.CommandWithReply(ok => reply.TrySetResult(ok), "screenshot-to-file", path, "window");
        if (!await reply.Task.WaitAsync(TimeSpan.FromSeconds(6))) throw new Exception("视频窗口截图失败");
        using var file = File.OpenRead(path);
        var frame = new PngBitmapDecoder(file, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
        return new FormatConvertedBitmap(frame, PixelFormats.Bgr24, null, 0);
    }

    private static async Task<double[]> ReadHdrPixelsAsync(MpvEngine engine, string path)
    {
        var bitmap = await RenderedPixelsAsync(engine, path);
        int w = bitmap.PixelWidth, h = bitmap.PixelHeight;
        double scale = Math.Min(w / 1280d, h / 720d);
        var tile = new byte[12 * 12 * 3];
        double[] Measure(int i, int y)
        {
            int left = (int)Math.Round(w / 2d + scale * (64 * i + 32 - 640)) - 6;
            int top = (int)Math.Round(h / 2d + scale * (y - 360)) - 6;
            bitmap.CopyPixels(new Int32Rect(left, top, 12, 12), tile, 36, 0);
            var sums = new double[3];
            for (int p = 0; p < tile.Length; p++) sums[2 - p % 3] += tile[p] / 144d;
            return sums;
        }
        var levels = Enumerable.Range(0, 20).Select(i => Measure(i, 180)).ToArray();
        if (levels.Any(row => row.Max() - row.Min() > 3)) throw new InvalidOperationException("灰阶出现色偏");
        for (int primary = 0; primary < 3; primary++)
        {
            var rgb = Measure(primary, 540);
            if (rgb[primary] < 90 || rgb[primary] - rgb.Where((_, i) => i != primary).Max() < 80)
                throw new InvalidOperationException("HDR 原色位置或通道错误");
        }
        return levels.Select(values => values.Average()).ToArray();
    }

    private static async Task<ViewerSettings> CurvePreferenceAsync()
    {
        var temp = Directory.CreateTempSubdirectory("lumora-hdr-");
        try
        {
            var file = Path.Combine(temp.FullName, "viewer.json");
            File.WriteAllText(file, """{"Volume":46,"Curve":99}""");
            Check(ViewerSettings.Read(file) is { Volume: 46, Curve: SdrCurve.Balanced }, "无效曲线回到默认均衡");
            var main = new MainWindow(Path.Combine(temp.FullName, "windows.json"));
            Show(main);
            try
            {
                Click(main.Welcome.LocalSettings);
                var page = (SettingsPane)main.GuestPanel.Content;
                Click(page.Picture);
                await Until(() => page.DisplayChoice.IsVisible, "缺少显示偏好");
                void Choose(Button action, string value)
                {
                    Click(action);
                    ClickEntry(action.ContextMenu, value);
                    action.ContextMenu.IsOpen = false;
                }
                Check(!page.CurveChoice.IsEnabled, "跟随显示器时不应用手动映射");
                Choose(page.DisplayChoice, "SDR 屏幕");
                Check(page.CurveChoice.IsEnabled, "可设置 SDR 屏幕的曲线");
                Choose(page.CurveChoice, "高光细节");
                Choose(page.BackendChoice, "软件呈现");
                Check(!page.CurveChoice.IsEnabled, "软件呈现不启用额外映射设置");
                Choose(page.BackendChoice, "自动选择");
                await Task.Delay(120);
                Capture(main, "hdr-prefs");
                Click(page.Save);
            }
            finally { main.Close(); }
            return ViewerSettings.Read(file);
        }
        finally { temp.Delete(true); }
    }
}
