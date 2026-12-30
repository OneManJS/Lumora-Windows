using System.IO;
using System.Runtime.CompilerServices;
using System.Windows.Media.Imaging;
using Lumora.Windows.Server;

namespace Lumora.Windows;

/// <summary>只共享同一登录会话下有版本标识的冻结图片。按解码后尺寸限制容量，避免长期浏览占满内存。</summary>
internal sealed class ArtworkCache
{
    private static readonly ConditionalWeakTable<LibraryClient, ArtworkCache> Sessions = new();
    internal static ArtworkCache For(LibraryClient client) => Sessions.GetValue(client, _ => new ArtworkCache());

    internal sealed record Key(string Id, string Tag, ArtworkKind Kind = ArtworkKind.Poster);
    private sealed record Entry(Key Key, BitmapSource Bitmap, long Bytes, DateTimeOffset? Expires);
    private const long Capacity = 48L * 1024 * 1024;
    private long _bytes;
    private readonly Dictionary<Key, LinkedListNode<Entry>> _entries = [];
    private readonly LinkedList<Entry> _recent = new();
    private readonly SemaphoreSlim _slots = new(6);
    private readonly Dictionary<Key, Pending> _loads = [];

    private sealed class Pending
    {
        internal readonly CancellationTokenSource Lifetime = new();
        internal int Readers;
        internal Task<BitmapSource?> Work = null!;
    }

    public async Task<BitmapSource?> LoadAsync(LibraryClient client, MediaItem item, ArtworkKind kind, CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return null;
        string? tag = kind == ArtworkKind.Backdrop ? item.BackdropImageTags?.FirstOrDefault() : item.ImageTag;
        if (string.IsNullOrWhiteSpace(tag)) return await Task.Run(() =>
            DecodeAsync(client, item, kind, null, 0, ct)).ConfigureAwait(false);
        var key = new Key(item.Id, tag, kind);
        Pending load;
        lock (_entries)
        {
            if (Find(key) is { } cached) return cached;
            if (!_loads.TryGetValue(key, out load!))
            {
                load = new Pending();
                var token = load.Lifetime.Token;
                long generation = client.Images.Generation;
                // 首屏、推荐行和搜索可能同时请求同一张图。解码只执行一次且不占用 UI 线程。
                load.Work = Task.Run(() => DecodeAsync(client, item, kind, key, generation, token));
                _loads.Add(key, load);
            }
            load.Readers++;
        }
        try { return await load.Work.WaitAsync(ct).ConfigureAwait(false); }
        catch (OperationCanceledException) { return null; }
        finally
        {
            bool last;
            lock (_entries)
            {
                last = --load.Readers == 0;
                if (last && _loads.GetValueOrDefault(key) == load) _loads.Remove(key);
            }
            if (last)
            {
                if (!load.Work.IsCompleted) load.Lifetime.Cancel();
                _ = ReleaseAsync(load);
            }
        }
    }

    private static async Task ReleaseAsync(Pending pending)
    {
        try { await pending.Work.ConfigureAwait(false); }
        finally { pending.Lifetime.Dispose(); }
    }

    private async Task<BitmapSource?> DecodeAsync(LibraryClient client, MediaItem item, ArtworkKind kind, Key? key,
        long generation, CancellationToken ct)
    {
        try
        {
            await _slots.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var disk = client.Images;
                var old = key == null ? null : disk.Read(key, generation);
                ct.ThrowIfCancellationRequested();
                if (old is { Fresh: true })
                {
                    var cached = Decode(old.Bytes, kind);
                    if (cached != null)
                    {
                        disk.Hit(key!, generation);
                        if (!ct.IsCancellationRequested) Store(key!, cached, old.FreshUntil, disk, generation);
                        return cached;
                    }
                    disk.Discard(key!, generation);
                    old = null;
                }
                var data = await client.PosterAsync(item, ct, kind, old).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                var image = Decode(data.Bytes, kind);
                if (key != null && !ct.IsCancellationRequested)
                {
                    if (old != null && (!data.OnDisk || image == null)) disk.Discard(key, generation);
                    if (image != null && data.InMemory) Store(key, image, data.FreshUntil, disk, generation);
                    if (image != null && old != data) disk.Write(key, data, generation, ct);
                }
                return image;
            }
            finally { _slots.Release(); }
        }
        catch (Exception) { return null; } // 单张图片不可用时保留片名和占位图。
    }

    private static BitmapSource? Decode(byte[] bytes, ArtworkKind kind)
    {
        try
        {
            using var stream = new MemoryStream(bytes);
            var image = new BitmapImage();
            image.BeginInit();
            image.StreamSource = stream;
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = PosterData.Width(kind);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception) { return null; }
    }

    internal void Clear()
    {
        lock (_entries)
        {
            _entries.Clear();
            _recent.Clear();
            _bytes = 0;
            // 已经在等待的调用方仍能显示结果，后来的调用方不再附着到清理前的请求。
            _loads.Clear();
        }
    }

    public BitmapSource? Find(Key key)
    {
        lock (_entries)
        {
            if (!_entries.TryGetValue(key, out var node)) return null;
            _recent.Remove(node);
            if (node.Value.Expires <= DateTimeOffset.UtcNow)
            {
                _entries.Remove(key);
                _bytes -= node.Value.Bytes;
                return null;
            }
            _recent.AddFirst(node);
            return node.Value.Bitmap;
        }
    }

    private void Store(Key key, BitmapSource bitmap, DateTimeOffset? expires, PosterDiskCache disk, long generation)
    {
        long bytes = (long)bitmap.PixelWidth * bitmap.PixelHeight * Math.Max(4, (bitmap.Format.BitsPerPixel + 7) / 8);
        if (!bitmap.IsFrozen || bytes <= 0 || bytes > Capacity) return;
        lock (_entries)
        {
            if (disk.Generation != generation || _entries.ContainsKey(key)) return;
            while (_bytes + bytes > Capacity && _recent.Last is { } old)
            {
                _recent.RemoveLast();
                _entries.Remove(old.Value.Key);
                _bytes -= old.Value.Bytes;
            }
            _entries.Add(key, _recent.AddFirst(new Entry(key, bitmap, bytes, expires)));
            _bytes += bytes;
        }
    }
}
