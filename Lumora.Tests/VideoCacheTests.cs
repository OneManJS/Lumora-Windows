using System.Buffers;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Lumora.Windows.Server;

internal static partial class Program
{
    private sealed class VideoOrigin : HttpMessageHandler
    {
        internal byte[] Data = new byte[3 * VideoCache.Block + 607];
        internal string? Validator = "\"first\"";
        internal bool Denied, NoStore, IgnoreRange, EmptyProbe, Encoded;
        internal Action<string?>? OnRead;
        internal long Sent;
        internal int Requests;
        internal string? LastRange;
        internal VideoOrigin() => new Random(20261227).NextBytes(Data);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (request.RequestUri!.AbsolutePath.EndsWith("/AuthenticateByName"))
                return Task.FromResult(new HttpResponseMessage
                {
                    Content = JsonContent.Create(new { User = new Account("a", "缓存测试"), AccessToken = "example" })
                });
            if (!request.Headers.Contains("X-Emby-Token")) throw new InvalidOperationException("缺少认证信息");
            Requests++;
            if (Denied) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
            LastRange = request.Headers.Range?.ToString();
            OnRead?.Invoke(LastRange);
            var range = IgnoreRange ? null : request.Headers.Range?.Ranges.Single();
            long start = range == null ? 0 : range.From ?? Math.Max(0, Data.Length - range.To!.Value);
            long end = range?.From == null ? Data.Length - 1 : Math.Min(range.To ?? Data.Length - 1, Data.Length - 1);
            if (end < start) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.RequestedRangeNotSatisfiable));
            int length = (int)(end - start + 1);
            var response = new HttpResponseMessage(range == null ? HttpStatusCode.OK : HttpStatusCode.PartialContent);
            if (Validator != null) response.Headers.ETag = EntityTagHeaderValue.Parse(Validator);
            response.Headers.AcceptRanges.Add("bytes");
            response.Headers.CacheControl = new CacheControlHeaderValue { NoStore = NoStore, Private = true };
            response.Content = new ByteArrayContent(Data, (int)start, length);
            if (Encoded) response.Content.Headers.ContentEncoding.Add("gzip");
            if (EmptyProbe && length == 1)
            {
                response.Content = new ByteArrayContent([]);
                response.Content.Headers.ContentLength = 1;
            }
            response.Content.Headers.ContentType = new MediaTypeHeaderValue("video/x-matroska");
            if (range != null) response.Content.Headers.ContentRange = new ContentRangeHeaderValue(start, end, Data.Length);
            if (request.Method == HttpMethod.Get) Sent += length;
            return Task.FromResult(response);
        }
    }

    private static async Task CheckVideoCacheAsync()
    {
        var origin = new VideoOrigin();
        using var library = new LibraryClient(new Uri("https://cache.invalid/"), "cache", origin);
        await library.LoginAsync("a", "example", None);
        var item = JsonSerializer.Deserialize<MediaItem>("""{"Id":"f1","Type":"Movie","Name":"视频缓存"}""")!;
        using var player = new HttpClient();
        await using var first = new MediaRelay(library, new PlaybackTarget(item, null));
        await using var replay = new MediaRelay(library, new PlaybackTarget(item, null));
        await first.StartAsync(None);
        await replay.StartAsync(None);
        async Task<long> Read(MediaRelay relay, int? start = null, int? end = null)
        {
            var before = origin.Sent;
            using var request = new HttpRequestMessage(HttpMethod.Get, relay.Video);
            if (start.HasValue) request.Headers.Range = new RangeHeaderValue(start, end);
            using var response = await player.SendAsync(request);
            var bytes = await response.Content.ReadAsByteArrayAsync();
            var a = start ?? 0;
            var b = Math.Min(end ?? origin.Data.Length - 1, origin.Data.Length - 1);
            var expected = start.HasValue ? $"bytes {a}-{b}/{origin.Data.Length}" : null;
            if (response.StatusCode != (start.HasValue ? HttpStatusCode.PartialContent : HttpStatusCode.OK) ||
                response.Content.Headers.ContentRange?.ToString() != expected ||
                response.Content.Headers.ContentLength != b - a + 1 ||
                !bytes.AsSpan().SequenceEqual(origin.Data.AsSpan(a, b - a + 1)))
                throw new Exception($"视频范围不符，{a} 至 {b}，HTTP {response.StatusCode}，返回 {bytes.Length} 字节");
            await Observe(() => library.Videos.Current?.Busy != true, "暂存未完成");
            return origin.Sent - before;
        }
        const int prefix = 2 * VideoCache.Block;
        Check(await Read(first, 0, prefix - 1) == prefix && library.Videos.Size == prefix,
            "冷读两个视频块只请求原始范围");
        var n = origin.Requests;
        var fromOrigin = await Read(replay, 7, prefix + 997);
        Check(fromOrigin == 998 && origin.Requests == n + 1 && replay.ReusedBytes == prefix - 7,
            $"非对齐拖动，复用 {replay.ReusedBytes} 字节，单次回源 {fromOrigin} 字节，拼接逐字节一致");
        Check(await Read(replay, 33, 703) == 1 && origin.LastRange == "bytes=33-33",
            "命中时仍用本次会话鉴权，单字节验证");
        Check(await Read(replay) == origin.Data.Length - prefix - 998 && await Read(replay) == 1,
            "整片重开返回正确的 HTTP 200、长度与完整媒体");
        Check(await Read(replay, 1222) == 1 && await Read(replay, 2000, int.MaxValue) == 1,
            "开放范围与越过末尾的范围均正确截断");
        using (var suffix = new HttpRequestMessage(HttpMethod.Get, replay.Video))
        {
            suffix.Headers.Range = new RangeHeaderValue(null, 61);
            using var tail = await player.SendAsync(suffix);
            Check((await tail.Content.ReadAsByteArrayAsync()).AsSpan().SequenceEqual(origin.Data.AsSpan(^61)) &&
                origin.LastRange == "bytes=-61", "后缀范围原样透传");
        }
        origin.Denied = true;
        using (var denied = await player.GetAsync(replay.Video))
            Check(denied.StatusCode == HttpStatusCode.Forbidden && (await denied.Content.ReadAsByteArrayAsync()).Length == 0,
                "撤销权限后不返回任何旧视频内容");
        origin.Denied = false;
        origin.Validator = "\"replacement\"";
        new Random(91).NextBytes(origin.Data);
        Check(await Read(replay, 100, 500) == 402, "等长文件版本变化后丢弃旧字节并重取原始范围");
        n = origin.Requests;
        Check(await Read(replay, 600, 999) == 400 && origin.Requests == n + 1, "换版后旧缓存失效，其他范围不再重复探测");
        await using (var other = new MediaRelay(library,
            new PlaybackTarget(item, new Source("other", "f1", null, null, null))))
        {
            await other.StartAsync(None);
            Check(await Read(other, 100, 500) == 401, "不同媒体版本隔离");
        }
        origin.IgnoreRange = true;
        Check(await Read(replay) >= origin.Data.Length, "上游忽略 Range 时仍能原样打开");
        origin.IgnoreRange = false;
        library.Videos.Clear();
        foreach (var condition in new[] { "no-store", "weak", "missing" })
        {
            origin.NoStore = condition == "no-store";
            origin.Validator = condition switch { "weak" => "W/\"weak\"", "missing" => null, _ => "\"no-store\"" };
            await Read(replay, 0, 64000);
            Check(await Read(replay, 0, 64000) == 64001 && library.Videos.Size == 0, $"不暂存 {condition} 响应");
        }
        origin.NoStore = false;
        origin.Validator = "\"valid\"";
        library.Videos.Clear();
        origin.Data = new byte[5 * VideoCache.Block + 53];
        new Random(611).NextBytes(origin.Data);
        await Read(first, 0, prefix - 1);
        await Read(first, prefix, 2 * prefix - 1);
        var reused = replay.ReusedBytes;
        var ranges = new List<(string? Range, long Sent)>();
        origin.OnRead = range => ranges.Add((range, replay.ReusedBytes - reused));
        long extra = await Read(replay);
        origin.OnRead = null;
        Check(ranges.Count == 2 && ranges[0] == ("bytes=0-0", 0) &&
            ranges[1] == ($"bytes={2 * prefix}-{origin.Data.Length - 1}", 2 * prefix) &&
            extra == 1 + origin.Data.Length - 2 * prefix, "较长前缀先回源验证，已交付 4 MiB 后才请求缺失范围");

        async Task<bool> EmptyError()
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, replay.Video);
            request.Headers.Range = new RangeHeaderValue(0, 4095);
            using var response = await player.SendAsync(request);
            return response.StatusCode == HttpStatusCode.BadGateway && response.Content.Headers.ContentLength == 0 &&
                response.Content.Headers.ContentRange == null && response.Headers.CacheControl?.NoStore == true;
        }
        origin.EmptyProbe = true;
        Check(await EmptyError(), "验证字节缺失时不交付任何本机内容，并清除旧长度及范围");
        origin.EmptyProbe = false;
        RandomAccess.SetLength(library.Videos.Current!.File, 0);
        Check(await EmptyError() && await Read(replay, 0, 4095) == 4096, "暂存文件短读后废弃损坏片段，重试可正常回源");
        origin.Encoded = true;
        Check(await EmptyError(), "意外压缩的 Range 响应不会当作原片交付");
        origin.Encoded = false;
        await Read(replay, 0, 4095);
        origin.NoStore = true;
        Check(await Read(replay, 0, 4095) == 4097 && await Read(replay, 0, 4095) == 4096,
            "同一版网盘文件变为禁止缓存后立即放弃旧命中");
        origin.NoStore = false;
        library.Videos.CapacityMiB = 0;
        Check(await Read(replay, 0, 64000) == 64001 && library.Videos.Current == null, "关闭暂存后回到原始转发");
        await CheckVideoSlotsAsync();
    }

    private static async Task CheckVideoSlotsAsync()
    {
        var store = new VideoCache.Store(2);
        var clip = new VideoCache.Clip("c", "s");
        var revision = new VideoCache.Revision(clip, "\"valid\"", VideoCache.Block * 4);
        async Task Put(int offset)
        {
            var buffer = ArrayPool<byte>.Shared.Rent(VideoCache.Block);
            buffer.AsSpan(0, VideoCache.Block).Fill((byte)offset);
            store.Offer(revision, VideoCache.Block * offset, buffer, VideoCache.Block);
            await Observe(() => !store.Busy, "没有写入暂存文件");
        }
        await Put(0);
        await Put(1);
        using var lease = store.Find(clip, 0, 2048)!;
        await Put(2);
        Check(store.Find(clip, VideoCache.Block, null) == null && store.Size <= 2 * VideoCache.Block,
            "LRU 淘汰只回收未在读取的槽，磁盘占用不超限");
        store.Retire();
        using var output = new MemoryStream();
        await lease.CopyAsync(output, _ => { }, None);
        Check(output.Length == 2049 && output.ToArray().All(b => b == 0) && store.Find(clip, 0, null) == null,
            "清理期间正在播放的片段不被覆盖，新请求不再命中");
        lease.Dispose();
        Check(store.File.IsClosed, "最后一段读取结束后临时文件自动关闭");
    }
}
