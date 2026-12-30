using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Windows.Controls;
using Lumora.Windows;
using Lumora.Windows.Playback;
using Lumora.Windows.Server;

internal static partial class Program
{
    /// <summary>在隔离测试中对真实的文件流限速和断流。内核仍通过 Kestrel 发起真实 HTTP Range 请求。</summary>
    private sealed class NetworkFixture(string path) : HttpMessageHandler
    {
        internal volatile bool Stall;
        internal volatile bool HoldHeaders;
        internal int RejectNext;
        internal bool ServerTag;
        internal int BreakOnce, Recovered;
        internal long EndedAt;
        internal readonly TaskCompletionSource Waiting = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Aborted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal long Bytes;
        internal int Ranges;
        internal int SessionWrites;
        internal readonly Stopwatch Latency = new();
        private readonly long _size = new FileInfo(path).Length;

        private async Task<HttpResponseMessage> WaitHeadersAsync(CancellationToken ct)
        {
            Waiting.TrySetResult();
            try { await Task.Delay(TimeSpan.FromSeconds(20), ct); }
            catch (OperationCanceledException) { Aborted.TrySetResult(); throw; }
            return new HttpResponseMessage(HttpStatusCode.GatewayTimeout);
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/AuthenticateByName"))
                return Task.FromResult(new HttpResponseMessage
                {
                    Content = JsonContent.Create(new { User = new Account("a", "本地测试"), AccessToken = "example" })
                });
            if (request.RequestUri.AbsolutePath.Contains("/Sessions/Playing"))
                Interlocked.Increment(ref SessionWrites);
            bool cloud = request.RequestUri.Host == "edge.invalid" && request.RequestUri.AbsolutePath == "/file";
            if (cloud && Interlocked.Exchange(ref RejectNext, 0) > 0)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
            if (!cloud && !request.RequestUri.AbsolutePath.EndsWith("/stream"))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
            if (HoldHeaders) return WaitHeadersAsync(cancellationToken);
            var range = request.Headers.Range?.Ranges.Single();
            Console.WriteLine($"请求 · {Latency.ElapsedMilliseconds} ms · {range} · 累计 {Bytes / 1048576d:0.#} MiB");
            if (range != null) Interlocked.Increment(ref Ranges);
            long start = range?.From ?? 0, end = Math.Min(range?.To ?? _size - 1, _size - 1);
            if (start > 0 && start == Interlocked.Read(ref EndedAt) && range?.To == _size - 1)
                Interlocked.Increment(ref Recovered);
            if (start > end) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.RequestedRangeNotSatisfiable));
            var response = new HttpResponseMessage(range == null ? HttpStatusCode.OK : HttpStatusCode.PartialContent);
            response.Headers.AcceptRanges.Add("bytes");
            if (cloud || ServerTag) response.Headers.ETag = new EntityTagHeaderValue("\"4k-file-a\"");
            response.Content = new LimitedFile(path, this, start, end - start + 1);
            response.Content.Headers.ContentType = new MediaTypeHeaderValue("video/x-matroska");
            if (range != null) response.Content.Headers.ContentRange = new ContentRangeHeaderValue(start, end, _size);
            return Task.FromResult(response);
        }
    }

    private sealed class LimitedFile(string path, NetworkFixture fixture, long start, long bytes) : HttpContent
    {
        protected override bool TryComputeLength(out long length) { length = bytes; return true; }
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken ct)
        {
            await using var input = File.OpenRead(path);
            input.Position = start;
            var buffer = new byte[384 * 1024];
            var clock = Stopwatch.StartNew();
            long sent = 0;
            while (sent < bytes)
            {
                while (fixture.Stall) await Task.Delay(16, ct);
                int size = await input.ReadAsync(buffer.AsMemory(0, (int)Math.Min(bytes - sent, buffer.Length)), ct);
                if (size == 0) break;
                await stream.WriteAsync(buffer.AsMemory(0, size), ct);
                Interlocked.Add(ref fixture.Bytes, size);
                sent += size;
                if (bytes - sent > 32 * 1048576 && Interlocked.Exchange(ref fixture.BreakOnce, 0) != 0)
                {
                    Interlocked.Exchange(ref fixture.EndedAt, start + sent);
                    return;
                }
                var wait = sent / (24d * 1048576) - clock.Elapsed.TotalSeconds;
                if (wait > 0) await Task.Delay(TimeSpan.FromSeconds(wait), ct);
            }
        }
    }

    private static async Task StreamChecksAsync(string folder)
    {
        var rate = new TransferRate();
        for (int i = 0; i <= 1000; i++) rate.Observe(i, 12000 + i * 1024);
        Check(rate.BytesPerSecond == 1024000, "读取速度只使用相邻时刻的字节差值，不叠加起播前的预读");
        for (int i = 1100; i <= 2200; i += 100) rate.Observe(i, 12000 + 1000 * 1024);
        Check(rate.BytesPerSecond == 0, "持续没有新增数据时速度归零");
        rate.Reset();
        rate.Observe(3000, 1048576);
        Check(rate.BytesPerSecond == null, "切片后不复用上一个视频的样本");
        var samples = new BufferWait();
        samples.Update(0, true);
        samples.Update(640, true);
        samples.Update(645, false);
        Check(samples.Count == 0 && samples.Total == 0, "短暂的网络波动不显示提示或记作缓冲");
        samples.Update(710, true);
        samples.Update(1360, true);
        samples.Update(1900, true);
        samples.Update(1930, false);
        samples.Update(5800, true);
        samples.Update(6950, true);
        Check(samples.Count == 2 && samples.Current == 1150 && samples.Total == 2340, "多次等待按单调时钟累计，不计间隔");
        var file = Path.Combine(folder, "HEVC10-High.mkv");
        using var network = new NetworkFixture(file);
        using var client = new LibraryClient(new Uri("http://example.invalid/"), "windows-network", network);
        await client.LoginAsync("a", "test", None);
        var item = JsonSerializer.Deserialize<MediaItem>("""{"Id":"f1","Type":"Movie","Name":"光谱测试 · 4K Main 10"}""")!;
        var player = new PlayerView(client, new PlaybackTarget(item, null), 0) { Silent = true };
        player.ApplySettings(new ViewerSettings(Network: NetworkMode.Economy));
        var elapsed = network.Latency;
        elapsed.Start();
        player.Loaded += (_, _) => Console.WriteLine($"就绪 · 加入窗口 {elapsed.ElapsedMilliseconds} ms");
        using var probe = new InputMonitor();
        probe.Begin();
        Show(player);
        try
        {
            await Observe(() => player.IsLoaded, "播放窗口未加载");
            probe.End("首次创建独立 WPF 窗口");
            await Observe(() => player.Engine != null, "内核未初始化");
            Console.WriteLine($"就绪 · 内核初始化 {elapsed.ElapsedMilliseconds} ms");
            await Observe(() => player.Engine?.Get("video-format") != null, "视频轨未识别");
            Console.WriteLine($"就绪 · 识别视频 {elapsed.ElapsedMilliseconds} ms · {network.Bytes / 1048576d:0.#} MiB");
            await Ready(player);
            probe.End("窗口加载后到 4K 首个进度");
            Console.WriteLine($"首个有效进度 {elapsed.ElapsedMilliseconds} ms");
            var mpv = player.Engine!;
            await Observe(() => mpv.Number("demuxer-cache-duration") >= 1 && mpv.Number("cache-speed") > 0,
                "4K 流未获得缓存数据");
            Check(mpv.Number("width") == 3840 && mpv.Get("audio-codec-name") == "eac3" &&
                mpv.Number("demuxer-max-bytes") == 32 * 1048576 && mpv.Number("cache-secs") == 15,
                $"4K HEVC 10 bit + E-AC-3 · {mpv.Get("hwdec-current")}，读取 {NetworkBuffer.Speed(mpv)}");
            Click(player.InfoButton);
            await Observe(() => Reading(player, "预读上限").Text.Contains("32 MiB"), "播放信息没有反映网络预读上限");
            await CheckMediaLinksAsync(player);
            await CapturePlayer(player, "network");
            Click(player.InfoButton);
            network.Stall = true;
            var frozenAt = mpv.Number("time-pos");
            var queued = mpv.Number("demuxer-cache-duration");
            await Observe(() => mpv.Get("paused-for-cache") == "yes", "数据耗尽后未进入缓冲");
            Check(player.PlaybackStatus.Text.Contains("正在缓冲") && !player.Completed && player.Error == null,
                $"断流前缓存 {queued:0.00} 秒，继续播放 {mpv.Number("time-pos") - frozenAt:0.00} 秒后显示缓冲");
            var stalled = mpv.Number("time-pos");
            Check(!player.ShowingWait, "刚进入等待时不闪现画面提示");
            await CapturePlayer(player, "buffer-plain");
            await Observe(() => player.ShowingWait && player.WaitStats.Current > 950, "持续缓冲时没有提示");
            await CapturePlayer(player, "buffering");
            Check(player.Info.Text == "0 B/s", $"停止供流后实测速率为 {player.Info.Text}，不沿用内核上次的吞吐量");
            Check(player.WaitStats.Count == 1 && player.WaitStats.Total >= 950, "缓冲提示更新多帧只统计一次");
            Check(Math.Abs(mpv.Number("time-pos") - stalled) < .25, "等待数据时进度没有空走");
            Click(player.InfoButton);
            await Observe(() => player.SignalSummary?.AdjustNetwork == true &&
                player.Flow.State == FlowState.Buffering, "等待网络期间未区分预读与解码问题");
            await CapturePlayer(player, "signal-stall");
            Click(player.SignalSummary!.Adjust);
            await Observe(() => player.OptionsPanel.IsVisible && player.OptionScroll.VerticalOffset > 0,
                "未能从缓冲提示直达预读设置");
            var section = player.OptionRows.Children.OfType<TextBlock>().Single(x => x.Text == "网络预读");
            var start = section.TranslatePoint(new System.Windows.Point(), player.OptionScroll).Y;
            Check(start >= 0 && start + section.ActualHeight + 70 < player.OptionScroll.ViewportHeight &&
                mpv.Number("cache-secs") == 15, "断流时可直接查看预读选项，未擅自增加内存和流量");
            Click(player.More);
            var recovery = Stopwatch.StartNew();
            network.Stall = false;
            await Observe(() => mpv.Get("paused-for-cache") == "no" && mpv.Number("time-pos") > stalled + .15,
                "恢复供流后没有继续播放");
            Check(player.Engine == mpv && player.Error == null && !player.ShowingWait && player.WaitStats.Current == 0,
                $"恢复供流后 {recovery.ElapsedMilliseconds} ms 继续播放，清除等待提示，内核不重开");
            recovery.Restart();
            player.Seek(31);
            await Observe(() => mpv.Number("time-pos") is > 30.9 and < 34 && mpv.Get("seeking") == "no",
                "远距离拖动未到达");
            Check(network.Ranges > 0, $"跨缓存定位 {recovery.ElapsedMilliseconds} ms，已处理 {network.Ranges} 次 Range");
            network.Stall = true;
            await Observe(() => mpv.Get("paused-for-cache") == "yes", "第二次限流未进入缓冲");
            await Observe(() => player.ShowingWait, "第二次断流未提示");
            Click(player.PlayButton);
            await Observe(() => mpv.Get("pause") == "yes" && !player.ShowingWait, "缓冲时主动暂停没有收起提示");
            long waiting = player.WaitStats.Total;
            await Task.Delay(780);
            Check(player.WaitStats.Count == 2 && waiting == player.WaitStats.Total &&
                player.PlaybackStatus.Text.Contains("暂停"), "手动暂停不叠加等待统计，状态以手动暂停为准");
            elapsed.Restart();
            Click(player.ReturnButton);
            await player.Finished.WaitAsync(TimeSpan.FromSeconds(4));
            Check(!player.Completed && player.Error == null && player.Engine == null && !player.ShowingWait &&
                    player.WaitStats.Total == 0 && player.WaitStats.Count == 0,
                $"断流中退出和释放耗时 {elapsed.ElapsedMilliseconds} ms，累计读取 {network.Bytes / 1048576d:0.0} MiB");
        }
        finally
        {
            network.Stall = false;
            if (!player.Finished.IsCompleted) await Close(player);
        }
        var opening = new PlayerView(client, new PlaybackTarget(item, null), 0) { Silent = true };
        network.HoldHeaders = true;
        Show(opening);
        await network.Waiting.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Observe(() => opening.CancelOpening.IsVisible && opening.LoadingText.Text.Contains("等待媒体服务器"),
            "慢响应时没有准确提示正在等什么");
        Capture(opening, "opening");
        elapsed.Restart();
        Click(opening.CancelOpening);
        Check(!opening.IsVisible, "等待 HTTP 首部时可以立即取消");
        await network.Aborted.Task.WaitAsync(TimeSpan.FromSeconds(4));
        Console.WriteLine($"首部等待中取消上游用时 {elapsed.ElapsedMilliseconds} ms");
        await opening.Finished.WaitAsync(TimeSpan.FromSeconds(3));
        Check(opening.Engine == null && opening.Error == null && opening.LastSample == null && !opening.Completed,
            $"首部等待中正常取消并释放，耗时 {elapsed.ElapsedMilliseconds} ms，未误报进度");
    }
}
