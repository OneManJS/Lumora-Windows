using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Lumora.Windows.Server;
using Microsoft.AspNetCore.WebUtilities;

internal static partial class Program
{
    private sealed record LinkAttempt(string Id, string Previous, string Session, string Agent, string Range, Uri Signed);

    /// <summary>只给测试播放器签发随机地址，记录拾光实际接收到的会话、选定版本和换链参数。</summary>
    private sealed class LinkIssuer : HttpMessageHandler
    {
        internal readonly ConcurrentQueue<LinkAttempt> Attempts = [];
        internal volatile bool Denied, DenyRefresh;
        internal string? Refusal;
        internal int Lookups;
        internal Uri? InvalidLink;
        internal bool Valid => _invalid == 0;
        private int _invalid;
        private int _serial;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var uri = request.RequestUri!;
            if (uri.AbsolutePath.Contains("/Sessions/Playing")) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
            if (uri.AbsolutePath.EndsWith("/AuthenticateByName"))
                return Task.FromResult(new HttpResponseMessage
                {
                    Content = JsonContent.Create(new { User = new Account("viewer", "观众"), AccessToken = "library-ticket" })
                });
            var query = QueryHelpers.ParseQuery(uri.Query);
            if (uri.AbsolutePath == "/site/emby/Playback/Failure")
            {
                if (query["PlaybackAttemptId"] != Attempts.Last().Id || request.Method != HttpMethod.Get ||
                    request.Headers.GetValues("X-Emby-Token").Single() != "library-ticket")
                    Interlocked.Exchange(ref _invalid, 1);
                Interlocked.Increment(ref Lookups);
                return Task.FromResult(new HttpResponseMessage
                {
                    Content = JsonContent.Create(new { reason_code = Refusal, message = "私有地址与令牌不得展示" })
                });
            }
            var serial = Interlocked.Increment(ref _serial);
            var signed = InvalidLink ?? new Uri($"https://edge.invalid/file?sig={Guid.NewGuid():N}%2F%2B%3D&part={serial}");
            var attempt = new LinkAttempt(query.GetValueOrDefault("PlaybackAttemptId").ToString(),
                query.GetValueOrDefault("RefreshOf").ToString(), query.GetValueOrDefault("PlaySessionId").ToString(),
                request.Headers.UserAgent.ToString(), request.Headers.Range?.ToString() ?? "", signed);
            Attempts.Enqueue(attempt);
            bool valid = uri.Host == "library.invalid" && uri.AbsolutePath == "/site/emby/Videos/file-a/stream"
                && query.GetValueOrDefault("MediaSourceId") == "version#2" && query.GetValueOrDefault("UserId") == "viewer"
                && request.Method == HttpMethod.Get && request.Headers.TryGetValues("X-Emby-Token", out var auth)
                && auth.Single() == "library-ticket" && attempt.Agent == LibraryClient.Agent
                && request.Headers.AcceptEncoding.ToString() == "identity"
                && Regex.IsMatch(attempt.Id, "^[a-zA-Z0-9_-]{16,64}$");
            if (!valid) Interlocked.Exchange(ref _invalid, 1);
            if (Refusal != null)
            {
                var failure = new HttpResponseMessage(HttpStatusCode.BadGateway);
                failure.Headers.Add("X-Lumora-Playback-Error", "cloud_drive");
                return Task.FromResult(failure);
            }
            if (Denied || DenyRefresh && attempt.Previous.Length > 0)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
            var response = new HttpResponseMessage(serial % 2 == 1 ? HttpStatusCode.Found : HttpStatusCode.TemporaryRedirect);
            response.Headers.Location = signed;
            // 真实拾光对签发地址本身使用 no-store。最终视频正文另有自己的缓存策略。
            response.Headers.CacheControl = CacheControlHeaderValue.Parse("private, no-store");
            response.Headers.Add("Referrer-Policy", "no-referrer");
            response.Headers.Add("Set-Cookie", "private-cookie=never-forward");
            return Task.FromResult(response);
        }
    }

    /// <summary>首段已经写给播放器，之后连接保持打开，只有正文读取超时或用户取消才结束。</summary>
    private sealed class StalledCloudContent(ReadOnlyMemory<byte> prefix, int count, SignedMedia owner) : HttpContent
    {
        protected override bool TryComputeLength(out long length) { length = count; return true; }
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken ct)
        {
            await stream.WriteAsync(prefix, ct);
            try { await Task.Delay(TimeSpan.FromSeconds(5), ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                owner.BodyCanceled = true;
                throw;
            }
            throw new TimeoutException("网盘正文等待没有被取消");
        }
    }

    private sealed class SignedMedia(LinkIssuer issuer) : HttpMessageHandler
    {
        internal readonly ConcurrentQueue<Uri> Visits = [];
        internal readonly byte[] Bytes = new byte[3 * VideoCache.Block + 71];
        internal readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Canceled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal long Sent;
        internal int Expired, CutAfter, StallHeadersOnce, StallAfter, EmptyProbeOnce;
        internal volatile bool BodyCanceled, HeadersCanceled;
        internal bool NoStore, Hold, NextHop, Loop;
        internal string? Tag = "\"version-1\"", ReplaceAfterCut;
        internal bool Protected => _invalid == 0;
        private int _invalid;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var uri = request.RequestUri!;
            Visits.Enqueue(uri);
            var issued = issuer.Attempts.FirstOrDefault(link => link.Signed.AbsoluteUri == uri.AbsoluteUri ||
                NextHop && uri.AbsolutePath == "/storage" && link.Signed.Query == uri.Query);
            bool safe = issued != null && uri.Host == "edge.invalid" && request.Method == HttpMethod.Get &&
                issued.Agent == request.Headers.UserAgent.ToString() && issued.Range == request.Headers.Range?.ToString() &&
                request.Headers.AcceptEncoding.ToString() == "identity" &&
                !request.Headers.Any(pair => pair.Key.StartsWith("X-Emby", StringComparison.OrdinalIgnoreCase) ||
                    pair.Value.Any(value => value.Contains("library-ticket") || value.Contains("never-forward"))) &&
                !new[] { "Cookie", "Authorization", "Proxy-Authorization", "Referer" }.Any(request.Headers.Contains);
            if (!safe) Interlocked.Exchange(ref _invalid, 1);
            if (Loop || NextHop && uri.AbsolutePath == "/file")
            {
                var hop = new HttpResponseMessage(HttpStatusCode.TemporaryRedirect);
                hop.Headers.Location = Loop ? uri : new Uri("/storage" + uri.Query, UriKind.Relative);
                hop.Headers.Add("Set-Cookie", "other=never-forward");
                return hop;
            }
            if (Interlocked.Exchange(ref StallHeadersOnce, 0) != 0)
            {
                try { await Task.Delay(TimeSpan.FromSeconds(5), ct); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { HeadersCanceled = true; throw; }
                throw new TimeoutException("网盘首部等待没有被取消");
            }
            if (Hold)
            {
                Started.TrySetResult();
                try { await Task.Delay(Timeout.InfiniteTimeSpan, ct); }
                catch (OperationCanceledException) { Canceled.TrySetResult(); throw; }
            }
            if (Expired > 0)
            {
                Interlocked.Decrement(ref Expired);
                return new HttpResponseMessage(HttpStatusCode.Forbidden);
            }

            var slice = request.Headers.Range?.Ranges.Single();
            long start = slice?.From ?? 0;
            long end = Math.Min(Bytes.Length - 1, slice?.To ?? Bytes.Length - 1);
            if (end < start) return new HttpResponseMessage(HttpStatusCode.RequestedRangeNotSatisfiable);
            int count = (int)(end - start + 1);
            int stall = Interlocked.Exchange(ref StallAfter, 0);
            int cut = stall > 0 ? stall : Interlocked.Exchange(ref CutAfter, 0);
            int sent = cut > 0 ? Math.Min(count, cut) : count;
            if (count == 1 && Interlocked.Exchange(ref EmptyProbeOnce, 0) == 1) sent = 0;
            var response = new HttpResponseMessage(slice == null ? HttpStatusCode.OK : HttpStatusCode.PartialContent)
            {
                Content = stall > 0
                    ? new StalledCloudContent(Bytes.AsMemory((int)start, sent), count, this)
                    : new ByteArrayContent(Bytes, (int)start, sent)
            };
            // 只发一截时仍声明原请求长度，模拟已返回 HTTP 首部后网盘连接中断。
            response.Content.Headers.ContentLength = count;
            response.Headers.AcceptRanges.Add("bytes");
            response.Headers.CacheControl = new CacheControlHeaderValue { Private = true, NoStore = NoStore };
            if (Tag != null) response.Headers.ETag = EntityTagHeaderValue.Parse(Tag);
            response.Content.Headers.ContentType = new MediaTypeHeaderValue("video/mp4");
            if (slice != null) response.Content.Headers.ContentRange = new ContentRangeHeaderValue(start, end, Bytes.Length);
            if (sent < count && ReplaceAfterCut != null) Tag = ReplaceAfterCut;
            Interlocked.Add(ref Sent, sent);
            return response;
        }
    }

    private static async Task CheckCloudLinksAsync()
    {
        var issuer = new LinkIssuer();
        var remote = new SignedMedia(issuer);
        new Random(771).NextBytes(remote.Bytes);
        using var api = new LibraryClient(new Uri("https://library.invalid/site/emby/"), "test",
            handler: issuer, directHandler: remote) { DirectWait = TimeSpan.FromMilliseconds(500) };
        await api.LoginAsync("viewer", "test", None);
        var item = JsonSerializer.Deserialize<MediaItem>("""{"Id":"movie","Type":"Movie","Name":"网盘原片"}""")!;
        var version = new Source("version#2", "file-a", "原画", "mp4", null);
        var a = new PlaybackTarget(item, version);
        var b = new PlaybackTarget(item, version);
        await using var first = new MediaRelay(api, a);
        await using var replay = new MediaRelay(api, b);
        await first.StartAsync(None);
        await replay.StartAsync(None);
        using var player = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = false });
        // 即便本地调用方附加请求头，签名地址也只能收到播放器标识和相应的范围。
        player.DefaultRequestHeaders.Add("Cookie", "local=never-forward");
        player.DefaultRequestHeaders.Referrer = new Uri("https://library.invalid/never-forward");
        player.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "never-forward");

        async Task<HttpResponseMessage> Get(MediaRelay relay, int from, int to, CancellationToken ct = default)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, relay.Video);
            request.Headers.Range = new RangeHeaderValue(from, to);
            return await player.SendAsync(request, ct);
        }

        async Task<long> Read(MediaRelay relay, int from, int to)
        {
            long sent = remote.Sent;
            using var response = await Get(relay, from, to);
            var body = await response.Content.ReadAsByteArrayAsync();
            if (response.StatusCode != HttpStatusCode.PartialContent || response.Headers.Location != null ||
                response.Headers.Contains("Set-Cookie") || response.Content.Headers.ContentLength != to - from + 1 ||
                response.Content.Headers.ContentRange?.ToString() != $"bytes {from}-{to}/{remote.Bytes.Length}" ||
                !body.AsSpan().SequenceEqual(remote.Bytes.AsSpan(from, to - from + 1)))
                throw new Exception($"网盘视频字节与原始范围不一致，HTTP {(int)response.StatusCode}，收到 {body.Length} 字节");
            await Observe(() => api.Videos.Current?.Busy != true, "网盘片段写入没有结束");
            return remote.Sent - sent;
        }

        async Task<bool> Rejected()
        {
            using var response = await Get(replay, 31, 4101);
            return (int)response.StatusCode >= 400 && response.Headers.Location == null &&
                (await response.Content.ReadAsByteArrayAsync()).Length == 0;
        }

        async Task<bool> Interrupted()
        {
            // 直链首段可能已经发出，此时代理应中止响应，不能把后续错误正文拼入媒体。
            try
            {
                using var response = await Get(replay, 111, 300000);
                return !response.IsSuccessStatusCode && (await response.Content.ReadAsByteArrayAsync()).Length == 0;
            }
            catch (HttpRequestException) { return true; }
        }

        const int length = 2 * VideoCache.Block;
        var cold = await Read(first, 0, length - 1);
        await Observe(() => api.Videos.Size > 0, "可信的网盘视频没有写入暂存区");
        var warm = await Read(replay, 0, length - 1);
        Check(issuer.Attempts.First().Session == a.SessionId && issuer.Attempts.Last().Session == b.SessionId &&
            remote.Visits.Distinct().Count() >= 2 && warm > 0 && warm < cold && replay.ReusedBytes > 0,
            $"同版视频更换签名并重开会话，冷读 {cold} 字节，复用后回源 {warm} 字节");

        int begin = issuer.Attempts.Count;
        remote.EmptyProbeOnce = 1;
        var probe = await Read(replay, 91, 5407);
        var proofs = issuer.Attempts.Skip(begin).ToArray();
        Check(probe == 1 && proofs.Length == 2 && proofs.All(p => p.Range == "bytes=91-91") &&
            proofs[1].Previous == proofs[0].Id, "全命中时直链未返回验证字节，换链成功后才交付缓存");
        begin = issuer.Attempts.Count;
        remote.Expired = 1;
        await Read(replay, 31, length + 128);
        var rollover = issuer.Attempts.Skip(begin).ToArray();
        Check(rollover.Length >= 2 && rollover[0].Previous == "" && rollover[1].Previous == rollover[0].Id &&
            rollover[1].Id != rollover[0].Id && rollover[0].Range == rollover[1].Range &&
            rollover[0].Signed != rollover[1].Signed && rollover.All(r => r.Session == b.SessionId),
            "直链过期时使用原会话和新尝试标识换链，保留请求范围与 RefreshOf");

        begin = issuer.Attempts.Count;
        remote.Expired = 5;
        Check(await Rejected() && issuer.Attempts.Count - begin == 2 &&
            issuer.Attempts.Last().Previous == issuer.Attempts.ElementAt(begin).Id, "连续失效只换链一次，不交付旧缓存");
        remote.Expired = 0;
        begin = issuer.Attempts.Count;
        int visits = remote.Visits.Count;
        issuer.Denied = true;
        Check(await Rejected() && issuer.Attempts.Count - begin == 1 && issuer.Attempts.Last().Previous == "" &&
            remote.Visits.Count == visits, "拾光拒绝播放后不刷新签名、不访问网盘、不返回缓存");
        issuer.Denied = false;
        issuer.Refusal = "user_account_required";
        Check(await Rejected() && replay.CloudHint?.Contains("绑定") == true && issuer.Lookups == 1 &&
            remote.Visits.Count == visits, "拾光拒绝取链时只按本人本次尝试读取一次绑定提示");
        issuer.Refusal = "unknown";
        Check(await Rejected() && replay.CloudHint?.Contains("私有") == false && issuer.Lookups == 2 &&
            remote.Visits.Count == visits, "未知网盘错误仅显示本地通用提示，不透出服务端原文");
        issuer.Refusal = null;

        remote.Tag = "\"version-2\"";
        new Random(772).NextBytes(remote.Bytes);
        Check(await Read(replay, 23, length + 781) >= length && replay.CloudHint == null,
            "等长网盘文件的强 ETag 变化后重新读取，未拼入旧版本，旧错误已清除");
        api.Videos.Clear();
        remote.CutAfter = 90771;
        begin = issuer.Attempts.Count;
        await Read(replay, 111, 300000);
        var resumed = issuer.Attempts.Skip(begin).ToArray();
        Check(resumed.Length >= 2 && resumed[1].Previous == resumed[0].Id && resumed[1].Range == "bytes=90882-300000",
            "视频传输中断后按已交付字节数续接，内容没有重复或空洞");
        api.Videos.Clear();
        remote.StallHeadersOnce = 1;
        begin = issuer.Attempts.Count;
        await Read(replay, 111, 300000);
        var afterHeaders = issuer.Attempts.Skip(begin).ToArray();
        Check(remote.HeadersCanceled && afterHeaders.Length == 2 && afterHeaders[1].Previous == afterHeaders[0].Id &&
            afterHeaders[1].Range == "bytes=111-300000", "网盘首部卡住时取消旧请求，换链一次并读取完整原范围");
        api.Videos.Clear();
        remote.StallAfter = 65003;
        begin = issuer.Attempts.Count;
        await Read(replay, 111, 300000);
        var afterBody = issuer.Attempts.Skip(begin).ToArray();
        Check(remote.BodyCanceled && afterBody.Length == 2 && afterBody[1].Previous == afterBody[0].Id &&
            afterBody[1].Range == "bytes=65114-300000", "网盘正文停滞后取消读取，换链一次并从首段末尾精确续读");
        api.Videos.Clear();
        remote.NoStore = true;
        remote.CutAfter = VideoCache.Block + 313;
        begin = issuer.Attempts.Count;
        await Read(replay, 111, length - 1);
        var privateRead = issuer.Attempts.Skip(begin).ToArray();
        Check(privateRead.Length == 2 && privateRead[1].Previous == privateRead[0].Id &&
            privateRead[1].Range == $"bytes={111 + VideoCache.Block + 313}-{length - 1}" &&
            api.Videos.Size == 0 && !replay.Cacheable, "no-store 强 ETag 允许中断续读，完整块和末尾片段均未暂存");
        remote.NoStore = false;
        remote.CutAfter = 51511;
        issuer.DenyRefresh = true;
        begin = issuer.Attempts.Count;
        visits = remote.Visits.Count;
        Check(await Interrupted() && issuer.Attempts.Count == begin + 2 &&
            issuer.Attempts.Last().Previous == issuer.Attempts.ElementAt(begin).Id &&
            remote.Visits.Count == visits + 1 && replay.VideoError == 403 && !replay.CloudFailure && api.Videos.Size == 0,
            "断流后拾光拒绝换链，中止交付并保留服务端 403，不再访问网盘");
        issuer.DenyRefresh = false;
        api.Videos.Clear();
        remote.CutAfter = 51511;
        remote.ReplaceAfterCut = "\"other-version\"";
        begin = issuer.Attempts.Count;
        Check(await Interrupted() && issuer.Attempts.Count > begin + 1 && api.Videos.Size == 0,
            "中途换链发现 ETag 改变时中止，未将半段内容标记为完整缓存");
        remote.ReplaceAfterCut = null;
        remote.NextHop = true;
        await Read(replay, 123, 23217);
        Check(remote.Visits.Last().AbsolutePath == "/storage", "网盘可继续跳转到相对地址，签名和请求范围不变");
        remote.NextHop = false;
        remote.Loop = true;
        Check(await Rejected(), "网盘跳转形成循环时拒绝交付");
        remote.Loop = false;
        begin = issuer.Attempts.Count;
        await Task.WhenAll(Enumerable.Range(0, 4).Select(i =>
            Read(i % 2 == 0 ? first : replay, 400000 + i * 18000, 415000 + i * 18000)));
        var concurrent = issuer.Attempts.Skip(begin).ToArray();
        Check(Enumerable.Range(0, 4).All(i => concurrent.Any(request =>
            request.Session == (i % 2 == 0 ? a.SessionId : b.SessionId) &&
            request.Range == $"bytes={400000 + i * 18000}-{415000 + i * 18000}")),
            "并发访问不同签名范围时各自保留播放会话，逐字节核对一致");
        foreach (string policy in new[] { "no-store", "弱 ETag", "无 ETag" })
        {
            api.Videos.Clear();
            remote.NoStore = policy == "no-store";
            remote.Tag = policy switch { "弱 ETag" => "W/\"weak\"", "无 ETag" => null, _ => "\"private\"" };
            await Read(replay, 0, 65535);
            Check(await Read(replay, 0, 65535) >= 65536 && api.Videos.Size == 0, $"网盘 {policy} 响应不参与暂存");
        }

        visits = remote.Visits.Count;
        issuer.InvalidLink = new Uri("file:///not-a-cloud-video.mp4");
        Check(await Rejected() && remote.Visits.Count == visits, "禁止把非 HTTP 网盘地址交给播放器或下载器");
        issuer.InvalidLink = null;
        remote.Hold = true;
        begin = issuer.Attempts.Count;
        using var cancel = new CancellationTokenSource();
        var pending = Get(replay, 0, 65535, cancel.Token);
        await remote.Started.Task.WaitAsync(TimeSpan.FromSeconds(6));
        cancel.Cancel();
        try { using var unexpected = await pending; throw new Exception("取消后仍收到播放响应"); }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        await remote.Canceled.Task.WaitAsync(TimeSpan.FromSeconds(6));
        Check(issuer.Attempts.Count == begin + 1, "播放器取消等待时终止网盘请求，不额外换链");
        Check(issuer.Valid && issuer.Attempts.Select(r => r.Id).Distinct().Count() == issuer.Attempts.Count,
            "每次回源都使用有效且不同的尝试标识，拾光保留子路径、播放版本、认证和 identity 编码");
        Check(remote.Protected, "网盘各跳收到原始签名、相同 UA、请求范围和 identity 编码，未收到拾光凭据、Cookie 或 Referer");
    }
}
