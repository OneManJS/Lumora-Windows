using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Lumora.Windows;
using Lumora.Windows.Playback;

internal static partial class Program
{
    private sealed record PressurePoint(double Time, double Position, double? AvSync, double Decode, double Render,
        string? Timecode, string? Hardware, string Issue, string Action, double? Slow, double ReadMs, double DelayMs);

    // 手工指定 pressure 才运行。仅限制独立验收进程，退出前还原。慢速样片也允许回退到软件解码。
    private static async Task PressureAsync(string file)
    {
        using var process = Process.GetCurrentProcess();
        nint original = process.ProcessorAffinity;
        long mask = original;
        var bits = Enumerable.Range(0, 63).Where(i => (mask & (1L << i)) != 0).Select(i => 1L << i).ToArray();
        if (bits.Length < 2) throw new InvalidOperationException("限核专项需要至少两个可用逻辑处理器。");
        long selected = bits[0] | bits[Math.Min(2, bits.Length - 1)];
        try
        {
            process.ProcessorAffinity = (nint)selected;
            Check(process.ProcessorAffinity == (nint)selected, $"仅验收进程使用两个逻辑处理器，掩码 {selected:X}");
            for (int round = 1; round <= 3; round++) await PressureRoundAsync(file, round, selected);
        }
        finally { process.ProcessorAffinity = original; }
    }

    private static async Task PressureRoundAsync(string file, int round, long mask)
    {
        var player = new PlayerView(file) { Silent = true };
        player.ApplySettings(new ViewerSettings(Decoder: DecoderMode.Software, Render: new RenderProfile(ScaleMode.Fast),
            LocalPreview: false, PreviewFrames: false));
        var host = player.Standalone();
        var trace = new List<PressurePoint>();
        Show(host);
        try
        {
            await Ready(player);
            var engine = player.Engine!;
            await Until(() => player.LastSample?.Position > .85, "高负载下画面未启动", 25_000);
            Check(engine.Get("hwdec-current") == "no" && engine.Number("width") == 7680 && engine.Number("height") == 4320,
                "8K 合成片使用强制软件解码开播");
            Click(player.InfoButton);
            var card = player.SignalSummary!;
            var timer = Stopwatch.StartNew();
            async Task ObserveFor(double duration)
            {
                var end = timer.Elapsed.TotalSeconds + duration;
                do
                {
                    var wait = Stopwatch.GetTimestamp();
                    await Task.Delay(116);
                    double delay = Stopwatch.GetElapsedTime(wait).TotalMilliseconds;
                    if (player.IsStopping || player.Engine != engine || player.Error != null)
                        throw new InvalidOperationException($"第 {round} 轮实播意外结束。");
                    double ms = engine.Number("avsync", double.NaN) * 1000;
                    double seconds = timer.Elapsed.TotalSeconds;
                    long read = Stopwatch.GetTimestamp();
                    var frame = engine.Get("video-frame-info/estimated-smpte-timecode");
                    double spent = Stopwatch.GetElapsedTime(read).TotalMilliseconds;
                    trace.Add(new PressurePoint(seconds, engine.Number("time-pos", -1),
                        double.IsFinite(ms) ? ms : null, engine.Number("decoder-frame-drop-count", -1),
                        engine.Number("frame-drop-count", -1), frame,
                        engine.Get("hwdec-current"), player.Flow.Issue.ToString(), card.Advice.Action.ToString(),
                        player.Flow.SlowPace, spent, delay));
                } while (timer.Elapsed.TotalSeconds < end);
            }
            await ObserveFor(5.5);
            var before = trace.ToArray();
            if (round == 1) await CapturePlayer(player, "pressure-before");
            bool offered = card.Relief.IsVisible && card.Advice.Action == FlowAction.Hardware;
            double position = engine.Number("time-pos");
            double action = timer.Elapsed.TotalSeconds;
            if (offered) Click(card.Relief);
            else player.ChangeDecoder(DecoderMode.Auto);
            await ObserveFor(7);
            var after = trace.Where(s => s.Time >= action + 1.75).ToArray();
            var series = trace.Where(s => s.Time > action).ToArray();
            var actual = series.FirstOrDefault(s => s.Hardware is not (null or "no" or ""));
            double? switched = actual == null ? null : actual.Time - action;
            var record = new { mask, position, action, offered, switched, trace };
            await File.WriteAllTextAsync(Path.Combine(_output, $"受限播放-{round}.json"), JsonSerializer.Serialize(record));
            Console.WriteLine($"第 {round} 轮 · 点击前位置 {position:F3} · " +
                $"观测到硬件路径用时 {(switched == null ? "未启用" : $"{switched.Value:F3} 秒")} · " +
                $"操作后最长采样等待 {series.Max(x => x.DelayMs):F1} ms · 最长读取时码 {series.Max(x => x.ReadMs):F1} ms");
            Print("开头", before);
            if (after.Length != 0) Print("切换后", after);
            // 采样线程长时间失去响应时，不能把恢复后仅有的几次采样当成整个观测期的表现。
            Check(after.Length >= 10 && after[^1].Time - after[0].Time >= 4 &&
                after[^1].Position - after[0].Position >= 1 && series.Max(x => x.DelayMs + x.ReadMs) < 2500,
                $"第 {round} 轮切换后有效观测覆盖至少 4 秒，播放继续且无长时间采样中断");
            Check(player.Decoder == DecoderMode.Auto && engine.Get("hwdec") == MpvEngine.DecoderOption(DecoderMode.Auto) &&
                after[^1].Position > position && !PlayerView.MissingVideoFrame(engine) &&
                before.Select(p => p.Timecode).OfType<string>().Distinct().Count() >= 3 &&
                after.Select(p => p.Timecode).OfType<string>().Distinct().Count() >= 3,
                $"第 {round} 轮保持原会话，切换前后仍输出画面，{(offered ? "点击硬件优先建议" : "未触发建议，手动切换")}");
            if (round == 1) await CapturePlayer(player, "pressure-after");
        }
        finally { await Close(player); }

        static void Print(string stage, PressurePoint[] rows)
        {
            var diffs = rows.Where(v => v.AvSync.HasValue).Select(v => Math.Abs(v.AvSync!.Value)).Order().ToArray();
            var p95 = diffs.Length == 0 ? "—" : $"{diffs[(int)Math.Ceiling(diffs.Length * .95) - 1]:F2}";
            Console.WriteLine($"受限播放 · {stage} · {rows[^1].Hardware} · 墙钟 {rows[^1].Time - rows[0].Time:F2} 秒 · " +
                $"播放前进 {rows[^1].Position - rows[0].Position:F2} 秒 · 音画差绝对值 P95 {p95} ms · " +
                $"解码/渲染丢帧增量 {rows[^1].Decode - rows[0].Decode}/{rows[^1].Render - rows[0].Render}");
        }
    }
}
