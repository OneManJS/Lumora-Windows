using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Lumora.Windows.Server;

namespace Lumora.Windows;

/// <summary>仅在本机保存有序标识。封面、片名、片源和进度由当前登录重新读取。</summary>
internal sealed class LaterList(string settings, string? login)
{
    internal const int Limit = LibraryClient.PageSize;
    private readonly string _path = Path.ChangeExtension(settings, ".later");
    private byte[]? _snapshot;
    private string[] _ids = [];
    internal IReadOnlyList<string> Ids => _ids;
    internal bool Persistent => login != null;

    internal static bool Supports(MediaItem item) => item.Type is "Movie" or "Episode" or "Video" &&
        ValidId(item.Id);

    private static bool ValidId(string? id) => id is { Length: > 0 and <= 64 } && id is not ("." or "..") &&
        id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');

    internal static bool Valid(string[]? ids) => ids is { Length: <= Limit } && ids.All(ValidId) &&
        ids.Distinct(StringComparer.Ordinal).Count() == ids.Length;

    private byte[] Entropy => Encoding.UTF8.GetBytes("Lumora.Windows.Later/1|" + login);
    private byte[]? Read()
    {
        if (!File.Exists(_path)) return null;
        using var stream = File.OpenRead(_path);
        if (stream.Length > 16 * 1024) throw new IOException();
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }

    internal bool Load(bool restore)
    {
        _ids = [];
        _snapshot = null;
        try
        {
            if (!restore || !Persistent)
            {
                if (File.Exists(_path)) File.Delete(_path);
                return true;
            }
            _snapshot = Read();
            if (_snapshot == null) return true;
            var bytes = ProtectedData.Unprotect(_snapshot, Entropy, DataProtectionScope.CurrentUser);
            var ids = JsonSerializer.Deserialize<string[]>(bytes);
            if (!Valid(ids)) return false;
            _ids = ids!;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or JsonException)
        {
            return false;
        }
    }

    internal bool Replace(IEnumerable<string> order)
    {
        var ids = order.Take(Limit + 1).ToArray();
        if (!Valid(ids)) return false;
        if (login == null) { _ids = ids; return true; }
        try
        {
            // 对比同一登录和上次读到的文件，避免另一窗口退出、切换账号或排序后被旧页面覆盖。
            using var prefs = new FileStream(settings, FileMode.Open, FileAccess.Read, FileShare.None);
            if (JsonSerializer.Deserialize<Preferences>(prefs)?.Login != login) return false;
            var previous = Read();
            if ((_snapshot == null) != (previous == null) || !_snapshot.AsSpan().SequenceEqual(previous)) return false;
            if (ids.Length == 0)
            {
                File.Delete(_path);
                _snapshot = null;
            }
            else
            {
                var bytes = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(ids), Entropy,
                    DataProtectionScope.CurrentUser);
                string temp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    File.WriteAllBytes(temp, bytes);
                    File.Move(temp, _path, true);
                }
                finally { File.Delete(temp); }
                _snapshot = bytes;
            }
            _ids = ids;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or JsonException)
        {
            return false;
        }
    }
}
