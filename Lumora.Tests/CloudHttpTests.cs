using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using Lumora.Windows.Server;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Logging;

internal static partial class Program
{
    /// <summary>拾光、CDN 和本机播放代理分处三个端口，使用生产 HTTP 处理器验证真实的跳转和断连。</summary>
    private static async Task CheckCloudHttpAsync()
    {
        static WebApplication LocalHost()
        {
            var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { Args = [] });
            builder.Logging.ClearProviders();
            builder.WebHost.UseKestrelCore().ConfigureKestrel(o => o.Listen(IPAddress.Loopback, 0));
            return builder.Build();
        }

        const int start = 100277, end = 405354, cut = 65573;
        var bytes = new byte[512 * 1024];
        new Random(449).NextBytes(bytes);
        var delivered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tickets = new ConcurrentQueue<(string Id, string Previous, string Session, string Range)>();
        var ranges = new ConcurrentQueue<string>();
        static string Signed(int id) => $"/video?signature=short{id}%2F%2B%3D&part={id}";
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = timeout.Token;
        await using var edge = LocalHost();
        edge.Run(async context =>
        {
            var headers = context.Request.Headers;
            var response = context.Response;
            ranges.Enqueue(headers.Range.ToString());
            int n = ranges.Count;
            if (context.Features.Get<IHttpRequestFeature>()?.RawTarget != Signed(n) ||
                headers.UserAgent != LibraryClient.Agent || headers.AcceptEncoding != "identity" ||
                headers.Keys.Any(k => k.StartsWith("X-Emby", StringComparison.OrdinalIgnoreCase)) ||
                new[] { "Cookie", "Referer", "Authorization", "Proxy-Authorization" }.Any(headers.ContainsKey))
            {
                response.StatusCode = 400;
                return;
            }
            response.Headers.SetCookie = "edge-cookie=private; Path=/";
            if (n == 1) { response.StatusCode = 403; return; }
            var range = RangeHeaderValue.Parse(headers.Range.ToString()).Ranges.Single();
            int from = (int)range.From!.Value, to = (int)range.To!.Value;
            response.StatusCode = 206;
            response.ContentType = "video/mp4";
            response.ContentLength = to - from + 1;
            response.Headers.ContentRange = $"bytes {from}-{to}/{bytes.Length}";
            response.Headers.AcceptRanges = "bytes";
            response.Headers.ETag = "\"fixed-media\"";
            await response.Body.WriteAsync(bytes.AsMemory(from, n == 3 ? cut : to - from + 1), ct);
            if (n != 3) return;
            // 等播放器确实读到首段再断开，避免 TCP 重置丢失尚在队列中的字节。
            await response.Body.FlushAsync(ct);
            await delivered.Task.WaitAsync(ct);
            context.Abort();
        });
        await edge.StartAsync(ct);
        await using var library = LocalHost();
        library.Run(async context =>
        {
            var request = context.Request;
            var response = context.Response;
            response.Headers.SetCookie = "library-cookie=private; Path=/";
            if (request.Method == "POST" && request.Path == "/emby/Users/AuthenticateByName")
            {
                response.ContentType = "application/json";
                await response.WriteAsync("""{"User":{"Id":"viewer","Name":"观众"},"AccessToken":"library-only"}""", ct);
                return;
            }
            if (request.Path != "/emby/Videos/movie/stream" || request.Headers["X-Emby-Token"] != "library-only" ||
                request.Headers.UserAgent != LibraryClient.Agent || request.Headers.AcceptEncoding != "identity")
            {
                response.StatusCode = 400;
                return;
            }
            var query = request.Query;
            tickets.Enqueue((query["PlaybackAttemptId"].ToString(), query["RefreshOf"].ToString(),
                query["PlaySessionId"].ToString(), request.Headers.Range.ToString()));
            response.Headers.CacheControl = "private, no-store";
            response.Redirect(edge.Urls.Single() + Signed(tickets.Count));
        });
        await library.StartAsync(ct);
        using var client = new LibraryClient(new Uri(library.Urls.Single() + "/emby/"), "cloud-http");
        await client.LoginAsync("viewer", "test", ct);
        var item = JsonSerializer.Deserialize<MediaItem>("""{"Id":"movie","Type":"Movie","Name":"本地网盘"}""")!;
        var first = new PlaybackTarget(item, null);
        var replay = new PlaybackTarget(item, null);
        using var player = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false, UseCookies = false });
        player.DefaultRequestHeaders.Referrer = new Uri(library.Urls.Single() + "/private");
        player.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "player-only");
        player.DefaultRequestHeaders.Add("Cookie", "player-cookie=private");

        async Task Read(MediaRelay relay, int from, int to, bool interrupt = false)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, relay.Video);
            request.Headers.Range = new RangeHeaderValue(from, to);
            using var response = await player.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (response.StatusCode != HttpStatusCode.PartialContent)
                throw new InvalidOperationException($"回环网盘范围请求返回 HTTP {(int)response.StatusCode}，已签发 {tickets.Count} 次，CDN 访问 {ranges.Count} 次");
            var body = new byte[to - from + 1];
            await using var input = await response.Content.ReadAsStreamAsync(ct);
            if (interrupt)
            {
                await input.ReadExactlyAsync(body.AsMemory(0, cut), ct);
                delivered.TrySetResult();
            }
            await input.ReadExactlyAsync(body.AsMemory(interrupt ? cut : 0), ct);
            Check(response.Content.Headers.ContentLength == body.Length &&
                response.Content.Headers.ContentRange?.ToString() == $"bytes {from}-{to}/{bytes.Length}" &&
                !response.Headers.Contains("Set-Cookie") && body.AsSpan().SequenceEqual(bytes.AsSpan(from, body.Length)),
                $"真实 HTTP 范围 {from}–{to} 内容一致，未向播放器回传 Cookie");
        }

        await using (var relay = new MediaRelay(client, first))
        {
            await relay.StartAsync(ct);
            await Read(relay, 17, 70000);
            await Read(relay, start, end, interrupt: true);
            Check(relay.Refreshes == 2 && relay.VideoError == 0, "回环 CDN 的 403 和正文断连各触发一次换签");
        }
        await Observe(() =>
        {
            using var hit = client.Videos.Current?.Find(new VideoCache.Clip(first.ItemId, first.SourceId), start, end);
            return hit?.Complete == true;
        }, "等待真实 HTTP 断连续读的完整片段写入暂存区超时");
        await using var next = new MediaRelay(client, replay);
        await next.StartAsync(ct);
        await Read(next, start, end);
        await Observe(() => next.ReusedBytes == end - start + 1, "换签后重播未完整复用暂存片段");
        Check(next.ReceivedBytes == 0 && next.ReusedBytes > 0, "命中完整暂存时不把本机复用和验证字节计入原画读取量");
        var issued = tickets.ToArray();
        Check(issued.Length == 5 && issued.All(t => t.Id.Length > 0) && issued.Select(t => t.Id).Distinct().Count() == 5 &&
            issued.Select(t => t.Previous).SequenceEqual(["", issued[0].Id, "", issued[2].Id, ""]) &&
            first.SessionId != replay.SessionId && issued.Take(4).All(t => t.Session == first.SessionId) &&
            issued[4].Session == replay.SessionId &&
            issued.Select(t => t.Range).SequenceEqual(ranges) && ranges.SequenceEqual(["bytes=17-70000", "bytes=17-70000",
                $"bytes={start}-{end}", $"bytes={start + cut}-{end}", $"bytes={start}-{start}"]),
            "回环签名保留 %2F%2B%3D 和 UA，凭据与 Referer 隔离，按精确断点续读，新会话换签后只验证一个字节");
    }
}
