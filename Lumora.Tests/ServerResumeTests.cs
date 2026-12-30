using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Windows.Controls;
using Lumora.Windows;
using Lumora.Windows.Playback;
using Lumora.Windows.Server;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

internal static partial class Program
{
    private enum BrokenVideo { Reset, Stall, Disabled, NoStore, Changed, Shifted, Length, Denied, Twice,
        Ignored, Weak, Missing, Cancel, Full, LateHeaders, Forbidden, Redirect }

    private static async Task ServerPlaybackChecksAsync(string folder)
    {
        var file = Path.Combine(folder, "HEVC10-High.mkv");
        using var network = new NetworkFixture(file) { ServerTag = true };
        using var client = new LibraryClient(new Uri("http://example.invalid/"), "windows-resume", network);
        await client.LoginAsync("a", "test", None);
        var item = JsonSerializer.Deserialize<MediaItem>("""{"Id":"f1","Type":"Movie","Name":"直放续读 · 4K"}""")!;
        var target = new PlaybackTarget(item, null);
        var player = new PlayerView(client, target, 0) { Silent = true };
        player.ApplySettings(new ViewerSettings(Network: NetworkMode.Economy, Speed: 1.25));
        network.Latency.Start();
        Show(player);
        try
        {
            await Ready(player);
            var mpv = player.Engine!;
            var hwnd = player.Video.Handle;
            var start = player.LastSample!.Position;
            var drops = mpv.Number("frame-drop-count");
            var before = network.Latency.ElapsedMilliseconds;
            Interlocked.Exchange(ref network.BreakOnce, 1);
            await Observe(() => network.Recovered > 0, "内核播放时字节中断未续读");
            var elapsed = network.Latency.ElapsedMilliseconds - before;
            await Observe(() => player.LastSample!.Position > start + 2.5, "续读后播放没有推进");
            Check(player.Target?.SessionId == target.SessionId && player.Engine == mpv && player.Video.Handle == hwnd &&
                player.LastSample is { Rate: 1.25, Paused: false } && player.Error == null && network.Recovered == 1,
                $"4K 实播中断位置 {network.EndedAt}，触发至续读请求 {elapsed} ms，会话、内核和倍速不变，" +
                $"显示掉帧 {mpv.Number("frame-drop-count") - drops}");
            Click(player.InfoButton);
            Check(Reading(player, "直放续读").Text == "1 次", "播放信息区分原服务器续读和网盘换链");
            player.StatsPanel.ScrollToEnd();
            await CapturePlayer(player, "network-resume");
        }
        finally { await Close(player); }
    }

    private static async Task ServerResumeChecksAsync()
    {
        var bytes = new byte[640 * 1024 + 37];
        new Random(20527).NextBytes(bytes);
        foreach (var reason in Enum.GetValues<BrokenVideo>())
        {
            const int cut = 98279;
            int start = reason == BrokenVideo.Full ? 0 : 20291;
            int end = reason == BrokenVideo.Full ? bytes.Length - 1 : 525569;
            var headers = new ConcurrentQueue<(string Attempt, string Range, string Session)>();
            var acknowledged = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var aborted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            var ct = limit.Token;
            var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { Args = [] });
            builder.Logging.ClearProviders();
            builder.WebHost.UseKestrelCore().ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
            await using var server = builder.Build();
            server.Run(async ctx =>
            {
                var request = ctx.Request;
                var response = ctx.Response;
                if (request.Method == "POST" && request.Path == "/emby/Users/AuthenticateByName")
                {
                    response.ContentType = "application/json";
                    await response.WriteAsync("""{"User":{"Id":"test","Name":"观众"},"AccessToken":"test-ticket"}""", ct);
                    return;
                }
                var args = request.Query;
                if (request.Path != "/emby/Videos/film/stream" || request.Method != "GET" ||
                    args.ContainsKey("RefreshOf") || request.Headers["X-Emby-Token"] != "test-ticket" ||
                    request.Headers.AcceptEncoding != "identity")
                {
                    response.StatusCode = 400;
                    return;
                }
                headers.Enqueue((args["PlaybackAttemptId"].ToString(), request.Headers.Range.ToString(),
                    args["PlaySessionId"].ToString()));
                bool original = headers.Count == 1;
                if (reason == BrokenVideo.Forbidden || !original && reason == BrokenVideo.Denied)
                {
                    response.StatusCode = 403;
                    return;
                }
                if (!original && reason == BrokenVideo.Redirect)
                {
                    response.Redirect("/unexpected");
                    return;
                }
                async Task Stall()
                {
                    try { await Task.Delay(TimeSpan.FromSeconds(6), ctx.RequestAborted); }
                    catch (OperationCanceledException) { aborted.TrySetResult(); }
                }
                if (!original && reason == BrokenVideo.LateHeaders) { await Stall(); return; }
                var offset = original ? start : start + cut;
                if (!original && reason == BrokenVideo.Shifted) offset++;
                bool full = original && reason == BrokenVideo.Full || !original && reason == BrokenVideo.Ignored;
                if (full) offset = 0;
                int last = full ? bytes.Length - 1 : end;
                int total = !original && reason == BrokenVideo.Length ? bytes.Length + 1 : bytes.Length;
                response.Headers.AcceptRanges = "bytes";
                response.ContentLength = last - offset + 1;
                response.StatusCode = full ? 200 : 206;
                if (!full) response.Headers.ContentRange = $"bytes {offset}-{last}/{total}";
                if (reason != BrokenVideo.Missing)
                    response.Headers.ETag = reason == BrokenVideo.Weak ? "W/\"test-file\"" :
                        !original && reason == BrokenVideo.Changed ? "\"other-file\"" : "\"test-file\"";
                if (reason == BrokenVideo.NoStore) response.Headers.CacheControl = "no-store";
                int count = original || reason == BrokenVideo.Twice ? cut : last - offset + 1;
                await response.Body.WriteAsync(bytes.AsMemory(offset, count), ct);
                await response.Body.FlushAsync(ct);
                if (count == last - offset + 1) return;
                await acknowledged.Task.WaitAsync(ct);
                if (reason is BrokenVideo.Stall or BrokenVideo.Cancel) await Stall();
                else ctx.Abort();
            });
            await server.StartAsync(ct);
            using var api = new LibraryClient(new Uri(server.Urls.Single() + "/emby/"), "resume-http")
                { StreamWait = TimeSpan.FromMilliseconds(reason == BrokenVideo.Cancel ? 2500 : 640) };
            await api.LoginAsync("test", "test", ct);
            if (reason == BrokenVideo.Disabled) api.Videos.CapacityMiB = 0;
            var movie = JsonSerializer.Deserialize<MediaItem>("""{"Id":"film","Type":"Movie","Name":"回环直放"}""")!;
            var target = new PlaybackTarget(movie, null);
            await using var relay = new MediaRelay(api, target);
            await relay.StartAsync(ct);
            using var client = new HttpClient(new SocketsHttpHandler
                { AllowAutoRedirect = false, UseCookies = false, UseProxy = false, MaxResponseDrainSize = 0 });
            using var req = new HttpRequestMessage(HttpMethod.Get, relay.Video);
            if (reason != BrokenVideo.Full) req.Headers.Range = new RangeHeaderValue(start, end);
            using var res = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            if (reason == BrokenVideo.Forbidden)
            {
                Check(res.StatusCode == HttpStatusCode.Forbidden && relay.VideoError == 403 && headers.Count == 1,
                    "服务器首次拒绝访问不重试");
                continue;
            }
            var body = new byte[end - start + 1];
            await using var input = await res.Content.ReadAsStreamAsync(ct);
            await input.ReadExactlyAsync(body.AsMemory(0, cut), ct);
            acknowledged.TrySetResult();
            if (reason == BrokenVideo.Cancel)
            {
                res.Dispose();
                await aborted.Task.WaitAsync(ct);
                Check(relay.Resumes == 0 && headers.Count == 1, "播放器取消后立即释放源请求，不续读");
                continue;
            }
            int received = cut;
            try
            {
                while (received < body.Length)
                {
                    int read = await input.ReadAsync(body.AsMemory(received), ct);
                    if (read == 0) break;
                    received += read;
                }
            }
            catch (Exception ex) when (ex is IOException or HttpRequestException) { }
            var calls = headers.ToArray();
            bool verified = reason is not (BrokenVideo.Weak or BrokenVideo.Missing);
            if (calls.Length != (verified ? 2 : 1) || relay.Resumes != (verified ? 1 : 0) || relay.Refreshes != 0 ||
                calls.Any(h => h.Attempt.Length != 32 || h.Session != target.SessionId) ||
                verified && (calls[0].Attempt == calls[1].Attempt || calls[1].Range != $"bytes={start + cut}-{end}"))
                throw new InvalidOperationException($"不正确的直放恢复请求 {reason} · {string.Join(", ", calls.Select(h => h.Range))}");
            bool success = reason is BrokenVideo.Reset or BrokenVideo.Stall or BrokenVideo.Disabled or BrokenVideo.NoStore or BrokenVideo.Full;
            bool block = reason is BrokenVideo.Changed or BrokenVideo.Shifted or BrokenVideo.Length or BrokenVideo.Ignored;
            if (!body.AsSpan(0, received).SequenceEqual(bytes.AsSpan(start, received)))
                throw new InvalidOperationException($"续读产生遗漏或重复字节 {reason}");
            Check((success ? received == body.Length && relay.VideoError == 0 :
                       (reason == BrokenVideo.Twice ? received <= 2 * cut : received == cut) && relay.VideoError != 0) &&
                   (!block || relay.MediaChanged) && (reason != BrokenVideo.Denied || relay.VideoError == 403) &&
                   (reason != BrokenVideo.LateHeaders || relay.VideoError == 504) &&
                   (reason is not (BrokenVideo.NoStore or BrokenVideo.Disabled) || api.Videos.Size == 0),
                reason switch
                {
                    BrokenVideo.Reset => "HTTP 连接重置后从非整块断点继续，逐字节一致",
                    BrokenVideo.Stall => "正文无响应触发一次直放续读",
                    BrokenVideo.Full => "整片请求中途断开时仅请求剩余字节",
                    BrokenVideo.Disabled => "关闭分段暂存不影响直放恢复",
                    BrokenVideo.NoStore => "服务器禁止存储仍可重新鉴权续读，不产生暂存",
                    BrokenVideo.Changed => "强 ETag 变化拒绝续读",
                    BrokenVideo.Shifted => "续读位置错开一个字节也不拼接",
                    BrokenVideo.Length => "总长度变化拒绝续读",
                    BrokenVideo.Denied => "重新鉴权失败后不返回本机字节",
                    BrokenVideo.Twice => "二次中断不再尝试",
                    BrokenVideo.Ignored => "服务器忽略 Range 时不使用整片替代剩余字节",
                    BrokenVideo.Weak => "弱 ETag 不续读",
                    BrokenVideo.Missing => "无 ETag 不续读",
                    BrokenVideo.LateHeaders => "续读首部超时不反复请求",
                    _ => "中途切换为重定向时不拼接来源"
                });
        }
    }
}
