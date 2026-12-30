using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Lumora.Windows.Playback;

internal sealed record Moment(Guid Id, double Start, double? End, string Name)
{
    public string Label => Name.Length != 0 ? Name : End == null ? "时间书签" : "循环片段";
    public string Range => End is double to ? $"{PlayerView.Clock(Start)} – {PlayerView.Clock(to)}" : PlayerView.PreciseClock(Start);
    internal bool Valid => Id != Guid.Empty && double.IsFinite(Start) && Start is >= 0 and < 1e10 &&
        (End == null || End is double to && to < 1e10 && to - Start >= .4999) &&
        Name is { Length: <= 48 } && !Name.Any(char.IsControl);
}

internal sealed class MomentBook
{
    internal const int PerTitle = 40, Capacity = 1024;
    private sealed record Page(string Key, Moment[] Marks);
    private readonly string? _settings, _path, _login;
    private readonly Lock _gate = new();
    private Page[] _memory = [];
    private bool _closed;
    internal bool Persistent => _path != null;
    internal bool Local { get; }
    internal string Location => !Persistent ? "仅保留在本次会话" :
        Local ? "本机加密保存，按文件版本区分" : "本机加密保存，退出账号时清除";

    private MomentBook(string? settings, bool local, string? login)
    {
        Local = local;
        _login = login;
        if (settings == null || !local && login == null) return;
        _settings = settings;
        _path = Path.ChangeExtension(settings, local ? ".filemarks" : ".moments");
    }

    internal static MomentBook Session() => new(null, false, null);
    internal static MomentBook Files(string settings) => new(settings, true, null);
    internal static MomentBook Library(string settings, string? login) => new(settings, false, login);

    internal static string MediaKey(string id, string source) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id + "\0" + source)));

    private byte[] Entropy => Encoding.UTF8.GetBytes(Local ? "Lumora.FileMarks.1" : "Lumora.Moments.1|" + _login);

    private Page[] Read()
    {
        if (_path == null) return _memory;
        if (!File.Exists(_path)) return [];
        using var input = File.OpenRead(_path);
        if (input.Length is <= 0 or > 1048576) throw new InvalidDataException("书签文件大小异常。");
        var bytes = new byte[input.Length];
        input.ReadExactly(bytes);
        var data = ProtectedData.Unprotect(bytes, Entropy, DataProtectionScope.CurrentUser);
        try
        {
            var pages = JsonSerializer.Deserialize<Page[]>(data);
            if (pages == null || pages.Length > Capacity || pages.Any(p =>
                p is not { Key.Length: 64, Marks.Length: > 0 and <= PerTitle } ||
                p.Marks.Any(m => m is not { Valid: true }) || p.Marks.DistinctBy(m => m.Id).Count() != p.Marks.Length) ||
                pages.DistinctBy(p => p.Key).Count() != pages.Length || pages.Sum(p => p.Marks.Length) > Capacity)
                throw new InvalidDataException("书签内容异常。");
            return pages;
        }
        finally { CryptographicOperations.ZeroMemory(data); }
    }

    private void Write(Page[] pages)
    {
        if (_path == null) { _memory = pages; return; }
        if (pages.Length == 0)
        {
            try { File.Delete(_path); }
            catch (DirectoryNotFoundException) { /* 首次使用时可能尚未创建配置目录。 */ }
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        string temp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var data = JsonSerializer.SerializeToUtf8Bytes(pages);
        try
        {
            File.WriteAllBytes(temp, ProtectedData.Protect(data, Entropy, DataProtectionScope.CurrentUser));
            File.Move(temp, _path, true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(data);
            File.Delete(temp);
        }
    }

    private void Guard(Action action)
    {
        lock (_gate)
        {
            if (_closed) throw new IOException("已结束本次登录。");
            if (_settings == null) { action(); return; }
            LocalBookmarks.Exclusive(_settings, () =>
            {
                // 保持登录的媒体库需要核对当前凭据，旧窗口不能读回或覆盖新登录的书签。
                if (Local) { action(); return; }
                using var settings = new FileStream(_settings, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (JsonSerializer.Deserialize<Preferences>(settings)?.Login != _login) throw new IOException("登录已变化。");
                action();
            });
        }
    }

    internal Moment[] Load(string key)
    {
        Moment[] marks = [];
        Guard(() => marks = Read().FirstOrDefault(p => p.Key == key)?.Marks.ToArray() ?? []);
        return marks;
    }

    internal enum Change { Saved, Conflict, Full }

    internal Change Replace(string key, Moment[] before, Moment[] after)
    {
        if (key.Length != 64 || after.Length > PerTitle || after.Any(m => !m.Valid) ||
            after.DistinctBy(m => m.Id).Count() != after.Length) throw new InvalidDataException("书签超出范围。");
        Change result = Change.Conflict;
        Guard(() =>
        {
            var pages = Read();
            var stored = pages.FirstOrDefault(p => p.Key == key)?.Marks ?? [];
            if (!stored.SequenceEqual(before)) return;
            if (pages.Sum(p => p.Marks.Length) - stored.Length + after.Length > Capacity)
            {
                result = Change.Full;
                return;
            }
            var updated = pages.Where(p => p.Key != key).ToList();
            if (after.Length != 0) updated.Add(new Page(key, after.ToArray()));
            Write(updated.ToArray());
            result = Change.Saved;
        });
        return result;
    }

    internal void Clear() => Guard(() => Write([]));

    internal void EndLogin()
    {
        lock (_gate)
        {
            _closed = true;
            _memory = [];
            if (_path == null || Local) return;
            LocalBookmarks.Exclusive(_settings!, () =>
            {
                using var settings = new FileStream(_settings!, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (JsonSerializer.Deserialize<Preferences>(settings)?.Login == _login) File.Delete(_path);
            });
        }
    }

    // 新登录按原有客户端约定不沿用上一账号的本机数据。
    internal static void ClearPrevious(string settings, string? login) =>
        LocalBookmarks.Exclusive(settings, () =>
        {
            using var stream = new FileStream(settings, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (JsonSerializer.Deserialize<Preferences>(stream) is { } current && current.Login == login)
                File.Delete(Path.ChangeExtension(settings, ".moments"));
        });

    internal static bool StorageError(Exception ex) => ex is IOException or UnauthorizedAccessException or
        InvalidDataException or JsonException or CryptographicException or NotSupportedException;
}
