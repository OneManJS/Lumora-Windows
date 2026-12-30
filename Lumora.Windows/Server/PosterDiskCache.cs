using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Lumora.Windows.Server;

/// <summary>只保存成功解码的原始压缩图。按服务器、部署路径与账号隔离，内容由 Windows 当前用户保护。</summary>
internal sealed class PosterDiskCache(LibraryClient owner, string? root, long capacity = PosterDiskCache.Capacity)
{
    internal const long Capacity = 256L * 1024 * 1024;
    internal const int MaxEntries = 8192;
    private const int MaxEntryBytes = 8 * 1024 * 1024;
    private static readonly object DiskGate = new();
    private long _generation, _hits;
    private volatile bool _enabled = true;
    private string? _folder;
    private long _bytes = -1;
    private int _count, _writes;
    internal long DiskHits => Interlocked.Read(ref _hits);
    internal long Generation => Interlocked.Read(ref _generation);
    internal bool Enabled
    {
        get => _enabled;
        set
        {
            if (value == _enabled) return;
            _enabled = value;
            Interlocked.Increment(ref _generation);
        }
    }

    internal void Bind(string user)
    {
        var directory = root ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Lumora", "Cache", "Images");
        var scope = Digest(owner.Address.AbsoluteUri, user);
        _folder = Path.Combine(directory, "v1", scope);
        Interlocked.Increment(ref _generation);
        _bytes = -1;
        ArtworkCache.For(owner).Clear();
    }

    private static string Digest(params string[] parts) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(parts)));

    private string? Location(ArtworkCache.Key key, long generation)
    {
        if (!_enabled || generation != Generation || _folder == null) return null;
        var hash = Digest(Path.GetFileName(_folder), key.Id, key.Tag, key.Kind == ArtworkKind.Backdrop ? "Backdrop/0" : "Primary",
            PosterData.Width(key.Kind).ToString(System.Globalization.CultureInfo.InvariantCulture));
        return Path.Combine(_folder, hash + ".art");
    }

    private static byte[] Entropy(string file) => Convert.FromHexString(Path.GetFileNameWithoutExtension(file));
    private static bool Recoverable(Exception ex) => ex is IOException or UnauthorizedAccessException
        or CryptographicException or ArgumentException or FormatException or NotSupportedException;

    // 这些同步文件操作只由 ArtworkCache 的后台解码任务调用。
    internal PosterData? Read(ArtworkCache.Key key, long generation)
    {
        var path = Location(key, generation);
        if (path == null || !File.Exists(path)) return null;
        try
        {
            byte[] payload;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            {
                if (stream.Length is <= 0 or > MaxEntryBytes) throw new InvalidDataException();
                payload = new byte[stream.Length];
                stream.ReadExactly(payload);
            }
            var plain = ProtectedData.Unprotect(payload, Entropy(path), DataProtectionScope.CurrentUser);
            using var binary = new BinaryReader(new MemoryStream(plain), Encoding.UTF8);
            var expires = new DateTimeOffset(binary.ReadInt64(), TimeSpan.Zero);
            string etag = binary.ReadString();
            var bytes = binary.ReadBytes((int)(plain.Length - binary.BaseStream.Position));
            var data = new PosterData(bytes, expires, etag == "" ? null : etag);
            if (generation != Generation || !_enabled) return null;
            if (data.OnDisk) return data;
        }
        catch (Exception ex) when (Recoverable(ex) || ex is InvalidDataException) { }
        Discard(key, generation);
        return null;
    }

    internal void Hit(ArtworkCache.Key key, long generation)
    {
        var path = Location(key, generation);
        if (path == null) return;
        Interlocked.Increment(ref _hits);
        try
        {
            // 每小时至多更新时间一次，常看内容优先保留。
            if (File.GetLastWriteTimeUtc(path) < DateTime.UtcNow.AddHours(-1))
                File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
        }
        catch (Exception ex) when (Recoverable(ex)) { }
    }

    internal void Discard(ArtworkCache.Key key, long generation)
    {
        var path = Location(key, generation);
        if (path == null) return;
        lock (DiskGate)
        {
            if (generation != Generation) return;
            try { File.Delete(path); _bytes = -1; }
            catch (Exception ex) when (Recoverable(ex)) { }
        }
    }

    internal void Write(ArtworkCache.Key key, PosterData data, long generation, CancellationToken ct)
    {
        var path = Location(key, generation);
        if (path == null || !data.OnDisk || data.Bytes.Length > MaxEntryBytes) return;
        try
        {
            using var stream = new MemoryStream(data.Bytes.Length + 1024);
            using var binary = new BinaryWriter(stream, Encoding.UTF8, true);
            binary.Write((data.FreshUntil ?? DateTimeOffset.MinValue).UtcTicks);
            binary.Write(data.ETag ?? "");
            binary.Write(data.Bytes);
            var encrypted = ProtectedData.Protect(stream.ToArray(), Entropy(path), DataProtectionScope.CurrentUser);
            if (encrypted.Length > Math.Min(MaxEntryBytes, capacity) || ct.IsCancellationRequested) return;
            lock (DiskGate)
            {
                if (!_enabled || generation != Generation || ct.IsCancellationRequested) return;
                Directory.CreateDirectory(_folder!);
                Reserve(encrypted.Length);
                var previous = new FileInfo(path);
                long replaced = previous.Exists ? previous.Length : 0;
                string temp = path + "." + Guid.NewGuid().ToString("N") + ".part";
                try
                {
                    File.WriteAllBytes(temp, encrypted);
                    if (generation != Generation || ct.IsCancellationRequested) return;
                    File.Move(temp, path, true);
                    _bytes += encrypted.Length - replaced;
                    if (replaced == 0) _count++;
                }
                finally { File.Delete(temp); }
            }
        }
        catch (Exception ex) when (Recoverable(ex)) { /* 磁盘满、只读或系统密钥不可用时继续用内存。 */ }
    }

    private IEnumerable<FileInfo> Files()
    {
        if (_folder == null || !Directory.Exists(_folder)) yield break;
        foreach (var file in new DirectoryInfo(_folder).EnumerateFiles("*.art"))
            if (file.Name.Length == 68 && file.Name.Take(64).All(char.IsAsciiHexDigit)) yield return file;
    }

    // 首写与定期对账才扫描目录。触及上限时一次淘汰到九成，避免每张图都排序。
    private void Reserve(long size)
    {
        if (_bytes >= 0 && _bytes + size <= capacity && _count < MaxEntries && ++_writes < 256) return;
        var files = Files().ToList();
        _bytes = files.Sum(f => f.Length);
        _count = files.Count;
        _writes = 0;
        if (_bytes + size <= capacity && _count < MaxEntries) return;
        foreach (var file in files.OrderBy(f => f.LastWriteTimeUtc))
        {
            long length = file.Length;
            file.Delete();
            _bytes -= length;
            _count--;
            if (_bytes + size <= capacity * 9 / 10 && _count < MaxEntries * 9 / 10) break;
        }
    }

    internal Task<long> SizeAsync() => Task.Run(() =>
    {
        lock (DiskGate) return Files().Sum(f => f.Length);
    });

    internal Task ClearAsync()
    {
        // 在第一个异步边界前作废旧任务，避免慢请求在清理完成后把旧图写回。
        Interlocked.Increment(ref _generation);
        ArtworkCache.For(owner).Clear();
        return Task.Run(() =>
        {
            lock (DiskGate)
            {
                _bytes = -1;
                foreach (var file in Files()) file.Delete();
            }
        });
    }
}
