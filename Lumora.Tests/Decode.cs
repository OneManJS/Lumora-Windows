using System.Diagnostics;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Lumora.Windows;
using Lumora.Windows.Playback;

internal static partial class Program
{
    private static async Task DecodeAsync(string folder)
    {
        List<(string File, DecoderMode Mode)> cases =
        [
            ("HEVC10-HDR10.mkv", DecoderMode.Auto), ("AV1-10.mkv", DecoderMode.Auto),
            ("VP9.webm", DecoderMode.Auto), ("AVC-10.mkv", DecoderMode.Auto),
            ("HEVC.mkv", DecoderMode.Auto), ("MPEG2i.ts", DecoderMode.Auto),
            ("ProRes.mov", DecoderMode.Auto), ("AVC.mp4", DecoderMode.Auto),
            ("AVC.mp4", DecoderMode.Software), ("AVC.mp4", DecoderMode.CopyBack),
            ("HEVC10-HDR10.mkv", DecoderMode.CopyBack), ("HEVC10-HDR10.mkv", DecoderMode.Software)
        ];
        if (File.Exists(Path.Combine(folder, "HEVC10-HLG.mkv"))) cases.Add(("HEVC10-HLG.mkv", DecoderMode.Auto));
        if (File.Exists(Path.Combine(folder, "HEVC10-DV81.mp4")))
        {
            foreach (var policy in Enum.GetValues<DecoderMode>())
                cases.Add(("HEVC10-DV81.mp4", policy));
            cases.Add(("HEVC10-DV81-TrueHD.mkv", DecoderMode.Auto));
        }
        var rows = new List<string> { "样片,策略,分辨率,视频解码器,硬件路径,像素格式,传递函数,音频解码器,声道,就绪毫秒,定位后秒数,片源,矩阵,渲染目标,音频输出" };
        for (int i = 0; i < cases.Count; i++)
        {
            var (file, mode) = cases[i];
            var policy = mode switch
            {
                DecoderMode.Software => "强制软件", DecoderMode.CopyBack => "兼容硬解", _ => "自动"
            };
            var window = new PlayerView(Path.Combine(folder, file)) { Silent = true };
            window.ApplySettings(new ViewerSettings(Decoder: mode));
            var sw = Stopwatch.StartNew();
            Show(window);
            await Ready(window);
            var mpv = window.Engine!;
            await Until(() => mpv.Get("vo-configured") == "yes" && mpv.Number("audio-params/samplerate") > 0,
                file + " 无法同时解码音视频", 3400);
            var ready = sw.ElapsedMilliseconds;
            var start = mpv.Number("time-pos");
            window.Seek(2.25);
            await Until(() => mpv.Get("seeking") == "no" && mpv.Number("time-pos") >= 2.2, file + " 定位未完成", 3500);
            mpv.Command("set", "pause", "yes");
            var frame = Path.Combine(_output, $"decode-{i}.png");
            if (File.Exists(frame)) File.Delete(frame);
            mpv.Command("screenshot-to-file", frame, "video");
            await Until(() => DecodedFrame(frame), file + " 无有效视频帧", 6500);
            var hw = mpv.Get("hwdec-current") ?? "no";
            var audio = mpv.Get("audio-codec-name") ?? mpv.Get("audio-codec");
            string?[] values = [file, policy, $"{mpv.Get("width")}x{mpv.Get("height")}",
                mpv.Get("video-format"), hw, mpv.Get("video-params/hw-pixelformat") ?? mpv.Get("video-params/pixelformat"),
                mpv.Get("video-params/gamma"), audio, mpv.Get("audio-params/channel-count"),
                ready.ToString(), mpv.Get("time-pos"), SignalLabels.Video(mpv, null), mpv.Get("video-params/colormatrix"),
                mpv.Get("video-target-params/gamma"), SignalLabels.AudioOut(mpv)];
            bool validMode = mode switch
            {
                DecoderMode.Software => hw == "no",
                DecoderMode.CopyBack => hw is "no" or "d3d11va-copy" or "dxva2-copy" or "nvdec-copy",
                _ => hw is "no" or "d3d11va" or "d3d11va-copy" or "nvdec-copy"
            };
            Check(start < 2.2 && audio != null && validMode, string.Join(" · ", values));
            if (file == "HEVC10-HDR10.mkv")
                Check(mpv.Number("width") == 3840 && mpv.Number("height") == 2160 &&
                    mpv.Get("video-params/gamma") == "pq" && mpv.Get("video-params/primaries") == "bt.2020",
                    "识别 UHD、BT.2020 色域和 PQ 传递函数");
            if (file == "HEVC10-HLG.mkv")
                Check(mpv.Get("video-params/gamma") == "hlg", "识别 HLG 传递函数");
            if (file == "AV1-10.mkv" && mode == DecoderMode.Auto)
            {
                Click(window.InfoButton);
                await Until(() => window.SignalSummary?.IsVisible == true, "未显示 AV1 播放信息");
                Click(window.SignalSummary!.Adjust);
                await Until(() => window.OptionsPanel.IsVisible && window.OptionScroll.VerticalOffset > 0,
                    "AV1 画面设置未定位到解码区");
                var card = window.OptionRows.Children.OfType<DecoderCard>().Single();
                Check(window.Decoder == DecoderMode.Auto && card.Format.Text.Contains("AV1") &&
                    card.Route.Text == SignalOverview.DecodePath(hw, mode, false) &&
                    (hw != "no" || card.Advice.Text.Contains("CPU") && card.Route.Text == "自动转为软解"),
                    $"AV1 · {hw} · 解码设置同时显示硬件偏好与本机实际路径");
                await CapturePlayer(window, "av1-route");
            }
            if (file.Contains("DV81"))
            {
                Check(MpvEngine.Field(mpv.VideoTrack, "dolby-vision-profile") == 8 &&
                    MpvEngine.Field(mpv.VideoTrack, "dolby-vision-level") == 6 &&
                    mpv.Get("video-params/colormatrix") == "dolbyvision" && mpv.Get("video-params/gamma") == "pq" &&
                    mpv.Number("width") == 3840 && mpv.Number("audio-params/channel-count") == 6 &&
                    audio == (file.Contains("TrueHD") ? "truehd" : "eac3"), "实际读取杜比视界 P8 L6 及六声道音轨");
                if (mode == DecoderMode.Auto && file.EndsWith(".mp4"))
                {
                    Click(window.InfoButton);
                    await CapturePlayer(window, "dovi-stats");
                }
            }
            rows.Add(string.Join(",", values));
            await Close(window);
        }
        File.WriteAllLines(Path.Combine(_output, "decode.csv"), rows, System.Text.Encoding.UTF8);
    }

    private static bool DecodedFrame(string file)
    {
        if (!File.Exists(file)) return false;
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.UriSource = new Uri(file);
            image.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            image.DecodePixelWidth = 64;
            image.EndInit();
            var pixels = new FormatConvertedBitmap(image, PixelFormats.Gray8, null, 0);
            byte[] values = new byte[pixels.PixelWidth * pixels.PixelHeight];
            pixels.CopyPixels(values, pixels.PixelWidth, 0);
            return values.Max() - values.Min() > 60;
        }
        catch (Exception) { return false; } // mpv 可能仍在写入截图。
    }
}
