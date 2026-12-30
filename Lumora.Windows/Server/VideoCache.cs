using System.Buffers;
using System.IO;
using Microsoft.Win32.SafeHandles;

namespace Lumora.Windows.Server;

/// <summary>一次登录一个视频暂存区。仅复用完整写入、且经服务端重新确认权限与版本的字节段。</summary>
internal sealed class VideoCache : IDisposable
{
    internal const int Block = 1024 * 1024;
    internal static readonly int[] Sizes = [0, 256, 1024];
    internal readonly record struct Clip(string Item, string Source);
    internal readonly record struct Revision(Clip Clip, string Tag, long Length);

    private readonly object _gate = new();
    private Store? _store;
    private int _capacity = 256;
    internal int CapacityMiB
    {
        get { lock (_gate) return _capacity; }
        set
        {
            lock (_gate)
            {
                int next = Sizes.Contains(value) ? value : 256;
                if (_capacity == next) return;
                _capacity = next;
                Clear();
            }
        }
    }

    internal long Size { get { lock (_gate) return _store?.Size ?? 0; } }
    internal Store? Current
    {
        get
        {
            lock (_gate) return _capacity == 0 ? null : _store ??= new Store(_capacity);
        }
    }

    internal void Clear()
    {
        lock (_gate)
        {
            _store?.Retire();
            _store = null;
        }
    }

    public void Dispose() => CapacityMiB = 0;

    internal sealed class Part(int slot, Revision revision, long start, int count)
    {
        internal readonly long Offset = (long)slot * Block;
        internal readonly Revision Revision = revision;
        internal readonly long Start = start, End = start + count;
        internal long Access;
        internal int Readers;
        internal bool Ready, Invalid;
    }

    internal sealed class Lease(Store store, Part[] parts, long from, long end, long requestedEnd) : IDisposable
    {
        private int _disposed;
        internal Revision Version => parts[0].Revision;
        internal long Start => from;
        internal long End => end;
        internal long RequestedEnd => requestedEnd;
        internal bool Complete => End == RequestedEnd;
        // 长前缀可能播放几分钟。先验证权限和版本，读完这段再取新的尾部直链，避免占着空闲连接。
        internal bool Probe => Complete || End - Start >= 4L * Block;
        internal string Tail => $"bytes={end}-{requestedEnd - 1}";
        internal string Range => Probe ? $"bytes={from}-{from}" : Tail;

        internal async Task CopyAsync(Stream output, Action<int> record, CancellationToken ct)
        {
            byte[] buffer = ArrayPool<byte>.Shared.Rent(128 * 1024);
            try
            {
                long position = from;
                foreach (var part in parts)
                {
                    long limit = Math.Min(end, part.End);
                    while (position < limit)
                    {
                        int size = (int)Math.Min(buffer.Length, limit - position);
                        int read;
                        try
                        {
                            read = await RandomAccess.ReadAsync(store.File, buffer.AsMemory(0, size),
                                part.Offset + position - part.Start, ct);
                            if (read == 0) throw new EndOfStreamException("视频暂存区读取不完整");
                        }
                        catch (IOException) when (!ct.IsCancellationRequested)
                        {
                            store.Discard(Version);
                            throw;
                        }
                        await output.WriteAsync(buffer.AsMemory(0, read), ct);
                        record(read);
                        position += read;
                    }
                }
            }
            finally { ArrayPool<byte>.Shared.Return(buffer); }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0) store.Release(parts);
        }
    }

    internal sealed class Store(int slots)
    {
        private readonly object _lock = new();
        private readonly object _openLock = new();
        private readonly List<Part> _parts = [];
        private SafeFileHandle? _file;
        private int _writers, _reads;
        private long _clock, _highWater;
        private bool _retired;
        internal SafeFileHandle File => _file!;
        internal long Size { get { lock (_lock) return _highWater; } }
        internal bool Busy { get { lock (_lock) return _writers != 0; } }
        internal bool Available { get { lock (_lock) return !_retired; } }

        // 仅在同一个文件版本内拼接连续区间，跨过断点就从缺口开始请求。读完前固定对应槽位。
        internal Lease? Find(Clip clip, long from, long? to)
        {
            lock (_lock)
            {
                if (_retired || from < 0 || to < from) return null;
                var first = _parts.Where(p => p.Ready && !p.Invalid && p.Revision.Clip == clip &&
                    p.Start <= from && from < p.End).MaxBy(p => p.Access);
                if (first == null) return null;
                long limit = to is long last && last < first.Revision.Length ? last + 1 : first.Revision.Length;
                long end = from;
                var parts = new List<Part>();
                foreach (var part in _parts.Where(p => p.Ready && !p.Invalid && p.Revision == first.Revision && p.End > from)
                    .OrderBy(p => p.Start).ThenByDescending(p => p.End))
                {
                    if (part.Start > end || end >= limit) break;
                    if (part.End <= end) continue;
                    parts.Add(part);
                    end = Math.Min(part.End, limit);
                }
                if (end - from <= 1) return null;
                foreach (var p in parts) { p.Readers++; p.Access = ++_clock; }
                _reads++;
                return new Lease(this, [.. parts], from, end, limit);
            }
        }

        internal void Release(Part[] parts)
        {
            lock (_lock)
            {
                foreach (var part in parts) part.Readers--;
                _reads--;
                CloseIfIdle();
            }
        }

        internal void Discard(Revision revision)
        {
            // 换链后发现版本已变，后续请求不再拿旧版本逐次探测。已在读取的槽位仍由原租约持有。
            lock (_lock)
                foreach (var part in _parts)
                    if (part.Revision == revision) part.Invalid = true;
        }

        // 不等待慢盘。排队达到四块时舍弃本次暂存，网络数据照常送达播放器。
        internal void Offer(Revision version, long start, byte[] buffer, int count)
        {
            lock (_lock)
            {
                if (!_retired && _writers < 4 && count > 0 && count <= Block && start >= 0 &&
                    start <= version.Length - count && TryReserve(version, start, count) is { } part)
                {
                    _writers++;
                    _ = Task.Run(() => PersistAsync(part, buffer, count));
                    return;
                }
            }
            ArrayPool<byte>.Shared.Return(buffer);
        }

        private Part? TryReserve(Revision version, long start, int count)
        {
            if (_parts.Any(p => !p.Invalid && p.Revision == version && p.Start <= start && p.End >= start + count)) return null;
            int slot = _parts.Count;
            var expired = _parts.Find(p => p.Invalid && p.Ready && p.Readers == 0);
            if (expired != null) slot = (int)(expired.Offset / Block);
            else if (slot >= slots)
            {
                var oldest = _parts.Where(p => p.Ready && p.Readers == 0).MinBy(p => p.Access);
                if (oldest == null) return null;
                slot = (int)(oldest.Offset / Block);
            }
            var entry = new Part(slot, version, start, count) { Access = ++_clock };
            if (slot == _parts.Count) _parts.Add(entry);
            else _parts[slot] = entry;
            return entry;
        }

        private async Task PersistAsync(Part part, byte[] buffer, int count)
        {
            try
            {
                SafeFileHandle file;
                // 首次创建文件只让后台写入任务排队，界面读取用量、清理与网络送流都不等待磁盘。
                lock (_openLock)
                {
                    if (!Available) return;
                    // 独占的临时文件，既不使用真实片名，也不记录片源 URL。进程意外退出时系统回收。
                    file = _file ??= System.IO.File.OpenHandle(
                        Path.Combine(Path.GetTempPath(), $"Lumora-{Guid.NewGuid():N}.tmp"),
                        FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
                        FileOptions.Asynchronous | FileOptions.RandomAccess | FileOptions.DeleteOnClose);
                }
                await RandomAccess.WriteAsync(file, buffer.AsMemory(0, count), part.Offset);
                lock (_lock)
                {
                    part.Ready = true;
                    _highWater = Math.Max(_highWater, part.Offset + count);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException
                or ArgumentException or System.Security.SecurityException)
            {
                // 空间不足或临时目录不可用时，本轮仅用内核内存缓存。
                Retire();
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
                lock (_lock) { _writers--; CloseIfIdle(); }
            }
        }

        internal void Retire()
        {
            lock (_lock)
            {
                _retired = true;
                CloseIfIdle();
            }
        }

        private void CloseIfIdle()
        {
            if (!_retired || _reads != 0 || _writers != 0) return;
            _parts.Clear();
            _file?.Dispose();
            _highWater = 0;
        }
    }
}
