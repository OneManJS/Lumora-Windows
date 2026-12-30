using System.Buffers;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using Microsoft.AspNetCore.Http;

namespace Lumora.Windows.Server;

internal sealed class MediaChangedException() : IOException("续读时片源版本或范围有变");

/// <summary>短前缀直接请求缺失的后半段。长前缀和完全命中先用带鉴权的 GET 验证一个字节。</summary>
internal sealed class VideoTransfer : IDisposable
{
    private readonly VideoCache.Store? _store;
    private readonly VideoCache.Clip _clip;
    private readonly string _range;
    private readonly Action<int> _received;
    private VideoCache.Lease? _lease;

    internal VideoTransfer(VideoCache.Store? store, PlaybackTarget target, string range, Action<int> received)
    {
        _store = store;
        _clip = new VideoCache.Clip(target.ItemId, target.SourceId);
        _range = range;
        _received = received;
        var slice = range.Length == 0 ? null : RangeHeaderValue.Parse(range).Ranges.Single();
        // 后缀范围需要先确认文件大小，保持原样透传。
        if (slice is not { From: null }) _lease = store?.Find(_clip, slice?.From ?? 0, slice?.To);
    }

    private static bool CanStore(HttpResponseMessage source) =>
        source.Headers.CacheControl?.NoStore != true && !source.Headers.Vary.Contains("*");

    private VideoCache.Revision? Identify(HttpResponseMessage source)
    {
        var headers = source.Content.Headers;
        if (source.Headers.ETag is not { IsWeak: false } tag || tag.Tag is "*" or "\"\"" or { Length: > 512 } ||
            headers.ContentEncoding.Any(e => !e.Equals("identity", StringComparison.OrdinalIgnoreCase)) ||
            headers.ContentLength is not > 0) return null;
        if (source.StatusCode == HttpStatusCode.OK && headers.ContentRange == null &&
            source.Headers.AcceptRanges.Contains("bytes"))
            return new VideoCache.Revision(_clip, tag.Tag, headers.ContentLength.Value);
        if (source.StatusCode != HttpStatusCode.PartialContent ||
            headers.ContentRange is not { Unit: "bytes", From: long start, To: long end, Length: long total } ||
            start < 0 || end < start || end >= total || headers.ContentLength != end - start + 1) return null;
        return new VideoCache.Revision(_clip, tag.Tag, total);
    }

    internal async Task<HttpResponseMessage> OpenAsync(StreamOrigin origin, CancellationToken ct)
    {
        if (_lease is not { } hit) return await origin.OpenAsync(_range, ct);
        bool refresh = false;
        while (true)
        {
            var response = await origin.OpenAsync(hit.Range, ct, refresh);
            if (!response.IsSuccessStatusCode && response.StatusCode != HttpStatusCode.RequestedRangeNotSatisfiable)
            {
                // 权限拒绝和直链跳转必须直接转发，不能用本机字节代替服务端决定。
                Dispose();
                return response;
            }
            if (!CanStore(response) || Identify(response) != hit.Version ||
                response.Content.Headers.ContentRange is not { } actual ||
                actual.From != (hit.Probe ? hit.Start : hit.End) ||
                actual.To != (hit.Probe ? hit.Start : hit.RequestedEnd - 1))
            {
                // 同名文件替换、禁止存储、忽略 Range 或实际范围有变，按原始请求重新打开。
                _store?.Discard(hit.Version);
                response.Dispose();
                Dispose();
                return await origin.OpenAsync(_range, ct);
            }
            if (!hit.Probe) return response;
            try
            {
                // 即使版本与范围都正确，仍需收到验证字节才可交付本机缓存。
                using var proof = CancellationTokenSource.CreateLinkedTokenSource(ct);
                proof.CancelAfter(origin.ReadLimit);
                await response.Content.LoadIntoBufferAsync(1, proof.Token);
                if ((await response.Content.ReadAsByteArrayAsync(proof.Token)).Length != 1)
                    throw new EndOfStreamException("未收到完整的片源验证响应");
                return response;
            }
            catch (Exception ex)
            {
                response.Dispose();
                if (!origin.CanRefresh || ct.IsCancellationRequested ||
                    ex is not (IOException or HttpRequestException or OperationCanceledException)) throw;
                refresh = true;
            }
        }
    }

    internal async Task CopyAsync(StreamOrigin origin, HttpResponseMessage source, HttpResponse output, Action<int> reuse,
        Action<bool> available, CancellationToken ct)
    {
        var revision = Identify(source);
        var cache = revision != null && CanStore(source) && _store?.Available == true ? _store : null;
        available(cache != null);
        if (_lease is { } hit)
        {
            output.StatusCode = _range.Length == 0 ? 200 : 206;
            output.ContentLength = hit.RequestedEnd - hit.Start;
            if (_range.Length == 0) output.Headers.Remove("Content-Range");
            else output.Headers.ContentRange = $"bytes {hit.Start}-{hit.RequestedEnd - 1}/{hit.Version.Length}";
            await hit.CopyAsync(output.Body, reuse, ct);
            if (hit.Complete) return;
            Dispose();
            if (hit.Probe)
            {
                using var tail = await origin.OpenAsync(hit.Tail, ct);
                CheckContinuation(tail, hit.Version, hit.End, hit.RequestedEnd);
                if (!CanStore(tail))
                {
                    _store?.Discard(hit.Version);
                    cache = null;
                    available(false);
                }
                await CopyNetworkAsync(origin, tail, output.Body, cache, hit.Version, available, ct);
                return;
            }
        }
        await CopyNetworkAsync(origin, source, output.Body, cache, revision, available, ct);
    }

    private void CheckContinuation(HttpResponseMessage response, VideoCache.Revision version, long start, long end)
    {
        response.EnsureSuccessStatusCode();
        if (Identify(response) == version && response.Content.Headers.ContentRange is { } part &&
            part.From == start && part.To == end - 1) return;
        _store?.Discard(version);
        throw new MediaChangedException();
    }

    private async Task CopyNetworkAsync(StreamOrigin origin, HttpResponseMessage source, Stream output,
        VideoCache.Store? cache, VideoCache.Revision? revision, Action<bool> available, CancellationToken ct)
    {
        long offset = source.Content.Headers.ContentRange?.From ?? 0;
        using var sink = new VideoSink(output, cache, revision.GetValueOrDefault(), offset, _received);
        if (revision is not { } version)
        {
            await sink.ReceiveAsync(source.Content, origin.FromCloud ? origin.ReadLimit : Timeout.InfiniteTimeSpan, ct);
            return;
        }
        long end = offset + source.Content.Headers.ContentLength!.Value;
        try
        {
            await sink.ReceiveAsync(source.Content, origin.ReadLimit, ct);
            if (sink.Position < end) throw new EndOfStreamException("视频在指定范围结束前中断");
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException &&
            !ct.IsCancellationRequested && !sink.OutputFailed && origin.CanResume && sink.Position < end)
        {
            // 直放和网盘共用一次恢复机会。强 ETag、总长、起止位置全部吻合才接上刚才发出的字节。
            source.Dispose();
            using var resumed = await origin.ResumeAsync($"bytes={sink.Position}-{end - 1}", ct);
            CheckContinuation(resumed, version, sink.Position, end);
            if (!CanStore(resumed))
            {
                _store?.Discard(version);
                sink.DisableStorage();
                available(false);
            }
            await sink.ReceiveAsync(resumed.Content, origin.ReadLimit, ct);
            if (sink.Position != end) throw new EndOfStreamException("续读后视频再次中断");
        }
        if (sink.Position == end) sink.Commit();
    }

    public void Dispose()
    {
        _lease?.Dispose();
        _lease = null;
    }

    /// <summary>网络正文先写给播放器。仅在边界完整、或收到最后一个字节后才交给后台暂存。</summary>
    private sealed class VideoSink(Stream output, VideoCache.Store? store, VideoCache.Revision version, long offset,
        Action<int> received) : Stream
    {
        private byte[]? _buffer;
        private int _used;
        private long _position = offset;
        private CancellationTokenSource? _idle;
        private TimeSpan _limit;
        internal bool OutputFailed { get; private set; }

        internal async Task ReceiveAsync(HttpContent content, TimeSpan limit, CancellationToken ct)
        {
            if (limit == Timeout.InfiniteTimeSpan) { await content.CopyToAsync(this, ct); return; }
            _limit = limit;
            using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
            _idle = idle;
            idle.CancelAfter(limit);
            try { await content.CopyToAsync(this, idle.Token); }
            catch (OperationCanceledException ex) when (idle.IsCancellationRequested && !ct.IsCancellationRequested)
            { throw new IOException("等待视频数据超时", ex); }
            finally { _idle = null; }
        }

        internal void DisableStorage()
        {
            if (_buffer != null) ArrayPool<byte>.Shared.Return(_buffer);
            _buffer = null;
            _used = 0;
            store = null;
        }

        public override long Position { get => _position; set => throw new NotSupportedException(); }
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override void Flush() => output.Flush();
        public override Task FlushAsync(CancellationToken ct) => output.FlushAsync(ct);
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken ct) =>
            WriteAsync(buffer.AsMemory(offset, count), ct).AsTask();

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct = default)
        {
            // 暂停播放或内核缓存已满时，本地套接字会自然产生背压。只计算等待上游正文的时间。
            _idle?.CancelAfter(Timeout.InfiniteTimeSpan);
            received(data.Length);
            try { await output.WriteAsync(data, ct); }
            catch (Exception) { OutputFailed = true; throw; }
            _idle?.CancelAfter(_limit);
            if (store?.Available != true) { _position += data.Length; return; }
            while (!data.IsEmpty)
            {
                _buffer ??= ArrayPool<byte>.Shared.Rent(VideoCache.Block);
                int length = Math.Min(VideoCache.Block - _used, data.Length);
                data.Span[..length].CopyTo(_buffer.AsSpan(_used));
                _used += length;
                _position += length;
                data = data[length..];
                if (_used == VideoCache.Block) Commit();
            }
        }

        internal void Commit()
        {
            if (_buffer == null) return;
            store!.Offer(version, _position - _used, _buffer, _used);
            _buffer = null;
            _used = 0;
        }

        protected override void Dispose(bool disposing)
        {
            DisableStorage();
            base.Dispose(disposing);
        }
    }
}
