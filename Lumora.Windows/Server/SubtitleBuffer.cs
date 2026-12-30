using System.Buffers;
using System.IO;
using System.Net;
using System.Net.Http;

namespace Lumora.Windows.Server;

/// <summary>复用本次播放已经送往解码器的完整字幕响应。只保留最近两轨，片段响应不拼接。</summary>
internal sealed class SubtitleBuffer
{
    internal const int MaxBytes = 2 * 1024 * 1024;
    private readonly OrderedDictionary<int, byte[]> _captions = [];

    internal byte[]? Get(int track)
    {
        lock (_captions) return _captions.GetValueOrDefault(track);
    }

    internal void Clear()
    {
        lock (_captions) _captions.Clear();
    }

    internal async Task ForwardAsync(int track, HttpResponseMessage upstream, Stream output, CancellationToken ct)
    {
        var content = upstream.Content;
        var headers = content.Headers;
        long? length = headers.ContentLength;
        bool whole = upstream.StatusCode == HttpStatusCode.OK && headers.ContentRange == null ||
            upstream.StatusCode == HttpStatusCode.PartialContent &&
            headers.ContentRange is { From: 0, To: long end, Length: long total } && end == total - 1 && length == total;
        if (!whole || length is > MaxBytes or 0)
        {
            await content.CopyToAsync(output, ct);
            return;
        }

        lock (_captions) _captions.Remove(track);
        var source = await content.ReadAsStreamAsync(ct);
        using var copy = new MemoryStream((int)(length ?? 4096));
        var block = ArrayPool<byte>.Shared.Rent(32768);
        try
        {
            // 不等待整轨下载即可开始转发。未知长度响应超过预算后只继续播放。
            while (true)
            {
                int count = await source.ReadAsync(block, ct);
                if (count == 0) break;
                await output.WriteAsync(block.AsMemory(0, count), ct);
                if (!whole) continue;
                if (copy.Length + count > MaxBytes) whole = false;
                else copy.Write(block, 0, count);
            }
            if (!whole || copy.Length == 0 || length != null && copy.Length != length || ct.IsCancellationRequested) return;
            var bytes = copy.ToArray();
            lock (_captions)
            {
                _captions.Remove(track);
                if (_captions.Count >= 2) _captions.RemoveAt(0);
                _captions.Add(track, bytes);
            }
        }
        finally { ArrayPool<byte>.Shared.Return(block, clearArray: true); }
    }
}
