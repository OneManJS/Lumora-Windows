using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Lumora.Windows;
using Lumora.Windows.Playback;

internal static partial class Program
{
    private static async Task LegacyVvcAsync(string folder)
    {
        CheckLegacyVvcHeader();
        string[] labels = ["AnnexB", "Record", "Long-AnnexB", "Long-Record"];
        var baseFile = Path.Combine(folder, "H266-Std.mkv");
        if (!File.Exists(baseFile)) baseFile = Path.Combine(folder, "H266.mp4");
        var names = labels.Select(name => Path.Combine(folder, $"H266-Legacy-{name}.mkv")).ToArray();
        if (names.All(f => !File.Exists(f)))
        {
            Console.WriteLine("未生成 --legacy-vvc 样片，本次只验证旧封装解析与边界。");
            return;
        }
        if (names.Skip(2).All(f => !File.Exists(f)))
        {
            names = names[..2];
            Console.WriteLine("未生成长样片，重跑 --legacy-vvc 可补测跨缓冲区定位。");
        }
        var destination = Directory.CreateDirectory(Path.Combine(_output, "旧版封装")).FullName;
        var files = new List<string> { baseFile };
        var originals = new Dictionary<string, byte[]>();
        foreach (var source in names)
        {
            var bytes = await File.ReadAllBytesAsync(source);
            string file = Path.Combine(destination, "同名字幕 影片 " + Path.GetFileName(source));
            originals.Add(file, bytes);
            await File.WriteAllBytesAsync(file, bytes);
            await File.WriteAllTextAsync(Path.ChangeExtension(file, ".srt"),
                "1\n00:00:00,010 --> 00:00:03,750\n旧版封装 字幕\n\n");
            var sample = bytes.AsSpan(0, Math.Min(LegacyVvcHeader.Limit, bytes.Length)).ToArray();
            var header = LegacyVvcHeader.Read(sample, bytes.Length) ?? throw new InvalidDataException("未命中旧封装");
            if (sample[header.Offset] == 0xBF)
            {
                sample[header.Offset + 2] ^= 1;
                Check(LegacyVvcHeader.Read(sample, bytes.Length) == null, "原 Tracks 校验错误时不替换轨道描述");
            }
            files.Add(file);
        }
        files.Add(Path.Combine(folder, "AVC-444.mkv"));
        files.Add(files[1]);
        files.Add(baseFile);
        var reference = new Dictionary<double, byte[]>();
        var player = new PlayerView(new LocalSelection([.. files])) { Silent = true };
        player.ApplySettings(new ViewerSettings(LocalPreview: true, PreviewFrames: false));
        Show(player);
        try
        {
            await Ready(player);
            Click(player.PlayButton);
            await Until(() => player.LastSample?.Paused == true, "标准封装暂停失败");
            var output = player.Engine!.Video;
            for (int i = 0; i < files.Count; i++)
            {
                string file = files[i], label = Path.GetFileName(file);
                var prior = player.Engine;
                if (i > 0)
                {
                    Click(player.NextItemButton);
                    await Until(() => player.Error != null || player.FileIndex == i &&
                        player.Engine != null && player.Engine != prior && player.Controls.IsEnabled &&
                        player.LastSample is { Paused: true }, $"未切换至 {label}");
                }
                if (player.Error != null) throw new InvalidOperationException($"{label} · {player.Error}");
                var mpv = player.Engine!;
                bool legacy = originals.ContainsKey(file);
                bool longFile = label.Contains("Legacy-Long-", StringComparison.Ordinal);
                Check(mpv.Video == output && mpv.LegacyVvc == legacy && mpv.Get("path") == file &&
                    MpvEngine.VvcStreams == (legacy ? 1 : 0), $"{label} · 区分旧封装与普通文件，同一输出只占用当前文件");
                if (!legacy && file != baseFile)
                {
                    Check(mpv.Get("video-format") == "h264" && mpv.Tracks("sub").Count == 0, "切换普通 MKV 没有旧字幕或编码残留");
                    continue;
                }
                string? pixels = mpv.Get("video-params/hw-pixelformat") ?? mpv.Get("video-params/pixelformat");
                Check(mpv.Get("video-format") == "vvc" && SignalOverview.Depth(pixels) == "10 bit" &&
                    mpv.Number("width") == 640 && mpv.Number("height") == 360 &&
                    mpv.Get("audio-codec-name") == "aac" && !PlayerView.MissingVideoFrame(mpv),
                    $"{label} · {pixels} · H.266 画面与 AAC 音轨");
                if (legacy)
                {
                    await Until(() => mpv.Tracks("sub").Any(t => t.ExternalFile != null &&
                        Path.GetFileName(t.ExternalFile) == Path.GetFileNameWithoutExtension(file) + ".srt"),
                        $"同名字幕未载入，{mpv.Get("path")} · {mpv.Get("stream-open-filename")}", 2500);
                    Check(true, $"{label} · 保留中文文件名和同名 SRT");
                    double previewTarget = longFile ? 255.60 : 2.25;
                    var preview = await Task.Run(() => MpvEngine.ReadLocalFrame(file, previewTarget, StillMode.Ordinary, None));
                    Check(preview?.Picture is { PixelWidth: 224, PixelHeight: 126 } &&
                        Math.Abs(preview.Position - previewTarget) < .1 && MpvEngine.VvcStreams == 1 &&
                        player.LastSample?.Paused == true, $"{label} · 独立悬停预览与正片互不干扰");
                }
                // 长样片循环复用同一批视频包。每次循环还包含 AAC 编码延迟，取实际包时间而非整四秒。
                (double Start, double Offset)[] seeks = longFile
                    ? [(253.344, 1.35), (4.021, 2.4), (168.896, 2.4), (80.427, 1.35), (253.344, 2.4), (0, 1.35)]
                    : [(0, 2.4), (0, 1.35)];
                if (longFile) Check(mpv.Number("duration") is > 257 and < 258 &&
                    originals[file].Length > 4 * 1024 * 1024, $"{label} · 跨缓冲区读取 64 个片段");
                foreach (var (start, offset) in seeks)
                {
                    double target = start + offset;
                    player.Seek(target);
                    await Until(() => player.LastSample is { Paused: true } s && Math.Abs(s.Position - target) <= .09 &&
                        mpv.Get("seeking") == "no", $"{label} 定位至 {target} 秒失败");
                    var path = await SaveDecodedPixelsAsync(player, $"legacy-vvc-{i}-{(int)(target * 1000)}");
                    using var input = File.OpenRead(path);
                    var image = new PngBitmapDecoder(input, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
                    var rgb = new FormatConvertedBitmap(image, PixelFormats.Bgr24, null, 0);
                    byte[] content = new byte[rgb.PixelWidth * rgb.PixelHeight * 3];
                    rgb.CopyPixels(content, rgb.PixelWidth * 3, 0);
                    if (i == 0) reference.Add(offset, content);
                    else Check(reference[offset].SequenceEqual(content),
                        $"{label} · {target:F2} 秒 · 逐像素对照标准封装一致，含前跳和回退");
                }
                if (legacy)
                {
                    Click(player.PlayButton);
                    await Until(() => player.LastSample is { Paused: false, Position: > 1.88 } &&
                        mpv.Get("sub-text")?.Contains("旧版封装") == true, $"{label} 恢复播放没有字幕或时钟未推进");
                    Click(player.PlayButton);
                    await Until(() => player.LastSample?.Paused == true, "兼容播放暂停失败");
                    Check(mpv.Get("audio-out-params/format") != null, $"{label} · 音频输出、字幕与时钟恢复");
                }
            }
        }
        finally { await Close(player); }
        Check(!reference[2.4].SequenceEqual(reference[1.35]), "两个时间点的画面不同，排除固定首帧");
        await CheckLegacyEarlyCloseAsync(files[1]);
        foreach (var (file, original) in originals)
        {
            using var check = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None);
            byte[] current = new byte[check.Length];
            await check.ReadExactlyAsync(current);
            Check(current.SequenceEqual(original) && MpvEngine.VvcStreams == 0, "关闭后能独占原文件，内容逐字节未改变");
        }
    }

    private static async Task CheckLegacyEarlyCloseAsync(string file)
    {
        var surface = new VideoSurface();
        var window = new Window { Width = 480, Height = 270, Content = surface };
        Show(window);
        try
        {
            var settings = new MpvEngine.Settings(surface.Handle, 0, true, file, DecoderMode.Auto, null,
                true, false, new OutputProfile(), NetworkMode.Balanced, new RenderProfile());
            for (int step = 0; step < 3; step++)
            {
                var engine = await Task.Run(() => MpvEngine.Open(settings, null));
                try
                {
                    Check(MpvEngine.VvcStreams == 1, "准备旧版兼容读取只登记本次文件");
                    if (step > 0)
                    {
                        if (!engine.Command("loadfile", file, "replace")) throw new InvalidOperationException("载入失败");
                        await Task.Delay(65);
                    }
                    if (step == 2)
                        await Until(() => { _ = engine.Events().ToList(); return engine.LegacyVvc; }, "未调用载入钩子");
                }
                finally { await engine.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(7)); }
                Check(MpvEngine.VvcStreams == 0, $"提前关闭阶段 {step} · 没有遗留待读和已打开的输入");
            }
        }
        finally { window.Close(); }
    }
}
