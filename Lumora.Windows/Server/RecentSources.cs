using System.Diagnostics;

namespace Lumora.Windows.Server;

/// <summary>只在当前登录会话短暂复用已取到的片源描述。原画流、权限检查与播放会话每次重新建立。</summary>
internal sealed class RecentSources
{
    private sealed record Entry(MediaItem Item, long Requested, long Loaded);
    private readonly Dictionary<string, Entry> _cache = [];
    private long _generation;
    private const int Capacity = 8;

    internal void Clear()
    {
        lock (_cache)
        {
            _generation++;
            _cache.Clear();
        }
    }

    internal async Task<MediaItem> ReadAsync(LibraryClient client, string id, CancellationToken ct, bool fresh)
    {
        ct.ThrowIfCancellationRequested();
        long generation;
        long start = Stopwatch.GetTimestamp();
        lock (_cache)
        {
            generation = _generation;
            if (!fresh && _cache.TryGetValue(id, out var hit) &&
                Stopwatch.GetElapsedTime(hit.Loaded).TotalSeconds < 15)
                return client.Positions.Merge(hit.Item, hit.Requested);
        }
        var item = await client.DetailsAsync(id, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        lock (_cache)
        {
            // 手动刷新、收藏变化或更晚到达的新请求优先，空版本和异常响应不缓存。
            if (generation == _generation && item.Id == id && item.MediaSources is { Length: > 0 } &&
                (!_cache.TryGetValue(id, out var existing) || start > existing.Requested))
            {
                if (_cache.Count >= Capacity && existing == null)
                    _cache.Remove(_cache.MinBy(kv => kv.Value.Loaded).Key);
                _cache[id] = new Entry(item, start, Stopwatch.GetTimestamp());
            }
        }
        return client.Positions.Merge(item, start);
    }
}
