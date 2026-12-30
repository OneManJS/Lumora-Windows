using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Lumora.Windows;
using Lumora.Windows.Playback;

internal static partial class Program
{
    private static async Task CheckCaptionClearanceAsync(string folder)
    {
        var temp = Directory.CreateTempSubdirectory("lumora-caption-area-");
        try
        {
            var video = Path.Combine(temp.FullName, "海上微光.mp4");
            File.Copy(Path.Combine(folder, "回看练习.mp4"), video);
            void WriteSub(string language, string words) =>
                File.WriteAllText(Path.ChangeExtension(video, language + ".srt"),
                    $"1\n00:00:00,000 --> 00:01:02,000\n{words}\n\n");
            WriteSub("zh-Hans", "远处的海面亮起了点点灯光。");
            WriteSub("en", "Lights appeared\nacross the bay.");
            var player = new PlayerView(video) { Silent = true };
            var host = player.Standalone();
            player.ApplySettings(new ViewerSettings(Input: new(AutoHideBars: true),
                SubtitleLanguage: "chs", SecondaryLanguage: "en"));
            Show(host);
            try
            {
                await Ready(player);
                var mpv = player.Engine!;
                await Until(() => player.OverlayBars && mpv.Get("sub-text")?.Contains("海面") == true &&
                    mpv.Get("secondary-sub-text")?.Contains("bay") == true, "没有读到两条文字字幕");
                Click(player.PlayButton);
                await Until(() => player.LastSample?.Paused == true, "双字幕参照帧没有暂停");
                player.Seek(12.25);
                await Until(() => player.LastSample is { Position: >= 12.2 and < 12.3 }, "双字幕未到达参照位置");
                var time = player.LastSample!.Position;
                await Task.Delay(1000);
                foreach (var (width, height, scale) in new[] { (1180, 760, 1d), (820, 480, .75),
                             (820, 480, 1.5), (1600, 900, 2), (820, 480, 3) })
                {
                    host.Width = width;
                    host.Height = height;
                    var name = $"visible-captions-{width}-{scale:0.##}";
                    await Until(() => player.Video.ActualHeight == height && player.Video.ActualWidth == width,
                        $"视频尺寸未就绪 {width} × {height}");
                    await Task.Delay(260);
                    void Display(bool show)
                    {
                        mpv.Command("set", "sub-visibility", show ? "yes" : "no");
                        mpv.Command("set", "secondary-sub-visibility", show ? "yes" : "no");
                    }
                    mpv.SetNumber("sub-scale", scale);
                    Display(false);
                    await CapturePlayer(player, name + "-plain");
                    Display(true);
                    if (width == 1180)
                    {
                        await CapturePlayer(player, name + "-before");
                        var before = SubtitleEdges(name + "-plain", name + "-before");
                        Check(before.First < 62 && before.Last > height - 98,
                            "不留边距时，顶部副字幕和底部主字幕都会落入悬浮控制栏内");
                    }
                    // 测试窗口在屏幕外，按真实上下栏和 6 DIP 缩放热区应用同一套布局。
                    player.ReserveBarSpace(62, 98);
                    await Until(() => mpv.Number("sub-pos") < 100 && mpv.Number("secondary-sub-pos") > 0,
                        "浮动栏未临时调整两条字幕");
                    await CapturePlayer(player, name);
                    var edges = SubtitleEdges(name + "-plain", name);
                    Check(edges.First >= 62 && edges.Last <= height - 98 && mpv.Setting("sub-pos") == 100 &&
                        mpv.Setting("secondary-sub-pos") == 0,
                        $"{width} × {height} · {scale:0.##} 倍字幕，正文在按钮之外，设置中的原位置不变");
                    if (width == 1180) CaptureDetachedBars(player, name, "caption-safe-area");
                    if (scale == 3) CaptureDetachedBars(player, name, "caption-safe-large");
                    Check(mpv.ActionInset(true) > mpv.Number("secondary-sub-pos") * 7.2 &&
                        mpv.ActionInset(false) >= 62d / height * 720, "操作提示按实际栏高与副字幕下沿留空");
                    mpv.SetNumber("sub-pos", 74);
                    mpv.SetNumber("secondary-sub-pos", 56);
                    await Until(() => mpv.Number("sub-pos") == 74 && mpv.Number("secondary-sub-pos") == 56,
                        "控制栏外的手动位置不应继续调整");
                    mpv.SetNumber("sub-pos", 98);
                    mpv.SetNumber("secondary-sub-pos", 4);
                    await Until(() => mpv.Number("sub-pos") < 98 && mpv.Number("secondary-sub-pos") > 4,
                        "手动位置落入栏内未自动保护");
                    DeactivateWindow(host);
                    await Until(() => mpv.Number("sub-pos") == 98 && mpv.Number("secondary-sub-pos") == 4,
                        "控制栏收起后没有使用刚设定的位置");
                    mpv.SetNumber("sub-pos", 100);
                    mpv.SetNumber("secondary-sub-pos", 0);
                    await Until(() => mpv.Number("sub-pos") == 100 && mpv.Number("secondary-sub-pos") == 0,
                        "没有还原默认位置");
                }
                Check(player.Engine == mpv && player.LastSample!.Paused && Math.Abs(time - player.LastSample.Position) < .02,
                    "显隐控制栏与调节字号不改变当前暂停帧");
                var script = Path.Combine(temp.FullName, "定位字幕.ass");
                File.WriteAllText(script, """
                    [Script Info]
                    ScriptType: v4.00+
                    PlayResX: 640
                    PlayResY: 360

                    [V4+ Styles]
                    Format: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding
                    Style: Default,Arial,20,&H00FFFFFF,&H000000FF,&H00000000,&H00000000,0,0,0,0,100,100,0,0,1,2,0,2,10,10,10,1

                    [Events]
                    Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text
                    Dialogue: 0,0:00:00.00,0:00:50.00,Default,,0,0,0,,{\pos(320,190)}独立定位测试
                    """);
                player.AddLocalSubtitle(script);
                await Until(() => mpv.Get("sub-text")?.Contains("独立定位测试") == true, "未打开测试 ASS 字幕");
                player.ReserveBarSpace(56, 92);
                await Until(() => mpv.Number("secondary-sub-pos") > 0, "副字幕没有使用全屏预留区");
                Check(mpv.Number("sub-pos") == 100 && mpv.Get("sub-text")?.Contains("独立定位测试") == true,
                    "保留 ASS 的独立排版，另一条普通文字仍避让控制栏");
                SendKey(player, Key.W);
                await Until(() => !player.OverlayBars && mpv.Number("secondary-sub-pos") == 0, "还原固定栏后仍有临时位置");
                Check(mpv.Setting("sub-pos") == 100 && mpv.Setting("secondary-sub-pos") == 0,
                    "回到固定栏后不保留临时偏移");
            }
            finally { await Close(player); }
        }
        finally { temp.Delete(true); }
    }

    private static (int First, int Last) SubtitleEdges(string plain, string captions)
    {
        (int Width, int Height, byte[] Values) Read(string name)
        {
            using var file = File.OpenRead(Path.Combine(_output, name + "-video.png"));
            var bitmap = new PngBitmapDecoder(file, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
            var gray = new FormatConvertedBitmap(bitmap, PixelFormats.Gray8, null, 0);
            byte[] pixels = new byte[gray.PixelWidth * gray.PixelHeight];
            gray.CopyPixels(pixels, gray.PixelWidth, 0);
            return (gray.PixelWidth, gray.PixelHeight, pixels);
        }
        var (w, h, a) = Read(plain);
        var (width, height, b) = Read(captions);
        if (w != width || h != height) throw new InvalidOperationException("字幕参照画面尺寸不一致");
        int first = height, last = 0, top = 0, bottom = 0;
        for (int i = 0; i < a.Length; i++)
        {
            if (Math.Abs(a[i] - b[i]) < 32) continue;
            int row = i / width;
            first = Math.Min(first, row);
            last = Math.Max(last, row + 1);
            if (row < height / 2) top++;
            else bottom++;
        }
        Console.WriteLine($"双字幕 · {width} × {height}，上半区差异 {top}，下半区差异 {bottom}，纵向范围 {first} 至 {last}");
        if (top < 100 || bottom < 100) throw new InvalidOperationException("未检测到上下两组真实字幕像素");
        return (first, last);
    }
}
