using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Lumora.Windows;
using Lumora.Windows.Playback;

internal static partial class Program
{
    private static async Task AdaptiveVideoAsync(string folder)
    {
        var file = Path.GetFullPath(Path.Combine(folder, "Adaptive-Video.ts"));
        CheckTransportGap();
        Check(!MpvEngine.CanRetainTransport(@"\\example.invalid\media\movie.ts") &&
            !MpvEngine.CanRetainTransport("https://example.invalid/movie.ts") && !MpvEngine.CanRetainTransport("movie.mp4"),
            "媒体库、网络路径和普通文件不额外保留 TS 回看包");
        foreach (var mode in new[] { DecoderMode.Auto, DecoderMode.Software })
        {
            var player = new PlayerView(new LocalSelection([file, Path.Combine(folder, "Angle-AVC.mkv")])) { Silent = true };
            player.ApplySettings(new ViewerSettings(Decoder: mode, LocalPreview: false));
            Show(player);
            try
            {
                await Ready(player);
                var engine = player.Engine!;
                var output = engine.Video;
                Check(engine.Transport != null && engine.Get("demuxer-seekable-cache") == "yes" &&
                    engine.Number("demuxer-max-back-bytes") == 48 * 1048576 && engine.Get("cache-on-disk") == "no" &&
                    engine.Get("demuxer-donate-buffer") == "no", "TS 回看只用有上限的内存缓存，不借用前向配额");
                Click(player.InfoButton);
                var stages = new[]
                {
                    (960, 540, "8 bit", "4:2:0", "SDR"),
                    (1920, 1080, "10 bit", "4:2:0", "HDR"),
                    (1280, 720, "10 bit", "4:2:2", "SDR"),
                    (1280, 720, "10 bit", "4:2:0", "HLG"),
                    (960, 540, "8 bit", "4:2:0", "SDR")
                };
                double last = 0, recoveryStep = 0, recoveryDelay = 0, reverse = 0;
                double fallbackStep = 0, fallbackDelay = 0;
                bool hardware = false, fallback = false;
                var clock = Stopwatch.StartNew();
                var readings = new List<object>();
                double at = 0;
                string? prior = null;
                for (int i = 0; i < stages.Length; i++)
                {
                    var (w, h, depth, chroma, range) = stages[i];
                    double target = i * 4 + 2.7;
                    while (clock.Elapsed < TimeSpan.FromSeconds(35) && !player.IsStopping && player.Error == null)
                    {
                        await Task.Delay(33);
                        double pos = engine.Number("time-pos");
                        double now = clock.Elapsed.TotalSeconds;
                        string? path = engine.Get("hwdec-current");
                        var stamp = engine.Get("video-frame-info/estimated-smpte-timecode");
                        readings.Add(new
                        {
                            Wall = now, Position = pos, Stamp = stamp, Path = path,
                            ReadMs = (clock.Elapsed.TotalSeconds - now) * 1000,
                            Width = engine.Number("width"), Height = engine.Number("height"),
                            Fps = engine.Number("estimated-vf-fps"), Sync = engine.Number("avsync"),
                            Decode = engine.Number("decoder-frame-drop-count"), Render = engine.Number("frame-drop-count")
                        });
                        if (pos is > 12.3 and < 15.9 && pos > last)
                        {
                            recoveryStep = Math.Max(recoveryStep, pos - last);
                            recoveryDelay = Math.Max(recoveryDelay, now - at);
                        }
                        if (last is > 7.5 and < 9.5 && pos > last)
                        {
                            fallbackStep = Math.Max(fallbackStep, pos - last);
                            fallbackDelay = Math.Max(fallbackDelay, now - at);
                        }
                        if (last > 12.3 && last < 15.9) reverse = Math.Max(reverse, last - pos);
                        if (prior != path)
                        {
                            Console.WriteLine($"路径变化 · {mode} · {pos:F3} 秒 · {prior} → {path} · 定位序号 {engine.SeekSerial}");
                            prior = path;
                        }
                        if (pos > last) { last = pos; at = now; }
                        if (pos >= target) break;
                    }
                    var card = player.SignalSummary!;
                    var actual = engine.Get("hwdec-current");
                    Console.WriteLine($"录像 · {mode} · {last:F3} 秒 · {engine.Get("file-format")} · " +
                        $"{engine.Number("width")} × {engine.Number("height")} · {card.Codec.Text} · {card.Range.Text} · " +
                        $"{actual} · {engine.Number("estimated-vf-fps"):F1} fps · 定位序号 {engine.SeekSerial} · " +
                        $"重试 {engine.Transport!.Requested} · 回看 {engine.Cache?.RewindSeconds:F2} 秒");
                    Check(last >= target && last < (i + 1) * 4 && player.Engine == engine && player.Error == null &&
                        !PlayerView.MissingVideoFrame(engine) && engine.Number("width") == w && engine.Number("height") == h &&
                        card.Codec.Text.Contains(depth) && card.Codec.Text.Contains(chroma) &&
                        card.Range.Text.Contains(range) && card.Definition.Text == PlayerView.PictureLabel(w, h),
                        $"{mode} 第 {i + 1} 段在原窗口更新尺寸、色深、采样方式和动态范围");
                    if (i == 1) hardware = actual == "d3d11va";
                    if (i == 2)
                    {
                        fallback = actual == "no";
                        Console.WriteLine($"回退路径最大采样步长 {fallbackStep:F3} 秒，最大观测间隔 {fallbackDelay:F3} 秒，" +
                            $"补定位 {engine.Transport!.Gap.Retried}，用户设置 {player.Decoder}");
                        Check(fallbackStep < .35 && fallbackDelay < .85 && player.Decoder == mode &&
                            engine.Get("hwdec") == MpvEngine.DecoderOption(mode) &&
                            (mode == DecoderMode.Auto || !engine.Transport.Gap.Retried),
                            "4:2:2 开头没有跳过首组图像，不改动解码偏好");
                    }
                    if (i == 3 && hardware && fallback && mode == DecoderMode.Auto)
                    {
                        Console.WriteLine($"恢复路径最大采样步长 {recoveryStep:F3} 秒，最大观测间隔 {recoveryDelay:F3} 秒");
                        Check(actual == "d3d11va" && recoveryStep < .35 && recoveryDelay < .48 && reverse < .05,
                            "原来成功硬解的 4:2:0 恢复后继续硬解，没有跳到下一关键帧");
                    }
                    if (mode == DecoderMode.Software)
                        Check(actual == "no" && !engine.Transport.Requested && !engine.Transport.Gap.Retried,
                            "不干预用户指定的软件解码");
                    if (mode == DecoderMode.Auto && i is 2 or 3) await CapturePlayer(player, $"adaptive-{i}");
                }
                Click(player.PlayButton);
                await Until(() => player.LastSample is { Paused: true }, "无法暂停 TS");
                await File.WriteAllTextAsync(Path.Combine(_output, $"变格式采样-{mode}.json"),
                    JsonSerializer.Serialize(readings));
                player.Seek(12.605);
                await Until(() => player.LastSample is { Paused: true, Position: > 12.56 and < 12.65 } &&
                    engine.Get("video-params/gamma") == "hlg", "TS 回看落到了错误的关键帧");
                var before = engine.Number("time-pos");
                player.ChangeDecoder(mode == DecoderMode.Software ? DecoderMode.Auto : DecoderMode.Software);
                await Until(() => engine.Get("hwdec") == MpvEngine.DecoderOption(player.Decoder), "暂停换解码模式无效");
                await Task.Delay(720);
                var after = engine.Number("time-pos");
                Check(Math.Abs(before - after) < .05 && player.LastSample?.Paused == true,
                    $"TS 片段暂停换解码模式保留进度 {before:F4} → {after:F4}");
                Click(player.NextItemButton);
                await Until(() => player.FileIndex == 1 && player.Engine is { } next && next != engine &&
                    next.Get("video-format") == "h264", "TS 切回普通文件失败");
                Check(player.Engine!.Video == output && player.Engine.Transport == null &&
                    player.Engine.Get("demuxer-seekable-cache") == "auto" &&
                    player.Engine.Get("demuxer-donate-buffer") == "yes", "复用同一视频输出播放 MKV 时恢复默认缓存策略");
            }
            finally { await Close(player); }
        }
    }
}
