using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Lumora.Windows.Playback;

/// <summary>仅在用户主动启用后读写。保存与本机文件版本关联的位置，不生成可浏览的路径或片名列表。</summary>
internal static class LocalBookmarks
{
    private const int Limit = 128;
    internal sealed record Point(string Id, double Seconds);

    internal static string Storage(string settings) => Path.ChangeExtension(settings, ".positions");

    private static string Digest(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    // 单独启动的文件播放器可能和媒体库窗口同时退出。相同配置的读改写与清理必须串行。
    internal static void Exclusive(string settings, Action action)
    {
        var id = Digest(Path.GetFullPath(settings).ToUpperInvariant());
        using var gate = new Mutex(false, @"Local\Lumora.Positions." + id);
        try
        {
            try { if (!gate.WaitOne(900)) throw new IOException("本地记录正在由其他窗口写入。"); }
            catch (AbandonedMutexException) { /* 上个窗口已退出，原子替换的文件仍可读取。 */ }
            try { action(); }
            finally { gate.ReleaseMutex(); }
        }
        catch (WaitHandleCannotBeOpenedException ex) { throw new IOException("无法锁定本地记录。", ex); }
    }

    internal static void CommitSettings(string settings, string temp, Guid policy)
    {
        Exclusive(settings, () =>
        {
            var prior = ViewerSettings.Read(settings).LocalResumeId;
            if (policy != prior) File.Delete(Storage(settings));
            File.Move(temp, settings, true);
        });
    }

    private static List<Point> Read(string path, Guid policy)
    {
        if (policy == Guid.Empty || !File.Exists(path)) return [];
        try
        {
            using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (input.Length is <= 0 or > 65536) return [];
            var data = new byte[input.Length];
            input.ReadExactly(data);
            var json = ProtectedData.Unprotect(data, policy.ToByteArray(), DataProtectionScope.CurrentUser);
            try
            {
                var entries = JsonSerializer.Deserialize<Point[]>(json);
                return entries is not { Length: <= Limit } ? [] :
                    [.. entries.Where(e => e is { Id.Length: 64, Seconds: >= 3 and < 604800 })];
            }
            finally { CryptographicOperations.ZeroMemory(json); }
        }
        catch (Exception ex) when (ex is JsonException or CryptographicException or FileNotFoundException)
        {
            return [];
        }
    }

    internal static string? Identity(string file)
    {
        var media = new FileInfo(file);
        if (!media.Exists || media.Length <= 0) return null;
        return Digest(FormattableString.Invariant(
            $"{media.FullName.ToUpperInvariant()}\0{media.Length}\0{media.LastWriteTimeUtc.Ticks}"));
    }

    internal static Point? Find(string settings, Guid policy, string file)
    {
        if (Identity(file) is not string id) return null;
        var stored = Read(Storage(settings), policy).LastOrDefault(p => p.Id == id);
        return new Point(id, stored?.Seconds ?? 0);
    }

    internal static void Remember(string settings, Guid policy, Point point)
    {
        if (policy == Guid.Empty) return;
        Exclusive(settings, () =>
        {
            // 清空或关闭记忆会换掉授权标识。正在播放的旧窗口不能在退出时重新生成已清除的记录。
            if (ViewerSettings.Read(settings).LocalResumeId != policy) return;
            var path = Storage(settings);
            var entries = Read(path, policy);
            bool removed = entries.RemoveAll(e => e.Id == point.Id) > 0;
            if (point.Seconds is >= 3 and < 604800) entries.Add(point);
            else if (!removed) return;
            if (entries.Count == 0) { File.Delete(path); return; }
            var raw = JsonSerializer.SerializeToUtf8Bytes(entries.TakeLast(Limit));
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                var data = ProtectedData.Protect(raw, policy.ToByteArray(), DataProtectionScope.CurrentUser);
                File.WriteAllBytes(temp, data);
                File.Move(temp, path, true);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(raw);
                File.Delete(temp);
            }
        });
    }
}

internal partial class PlayerView
{
    internal string LocalSettingsPath { get; set; } = ViewerSettings.DefaultPath;
    internal Task PreviousLocal { private get; set; } = Task.CompletedTask;
    private bool _localSaveFailed;

    private async Task RestoreLocalAsync(CancellationToken ct)
    {
        if (_local is not { } file || _defaults is not { } settings || settings.LocalResumeId == Guid.Empty) return;
        try
        {
            // 快速返回后重开同一文件，只等刚才的本地保存，不等媒体库的网络写入。
            await PreviousLocal.WaitAsync(ct);
            var point = await Task.Run(() => LocalBookmarks.Find(LocalSettingsPath, settings.LocalResumeId, file.Path), ct)
                .WaitAsync(TimeSpan.FromMilliseconds(1200), ct);
            if (point == null) return;
            if (file.Identity == null && _start == 0 && !RestartRequested) _start = point.Seconds;
            if (file.Identity != null && file.Identity != point.Id)
            {
                file.Finished = false;
                file.Duration = 0;
                _start = file.Position = 0;
                _retryTracks = null;
            }
            file.Identity = point.Id;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TimeoutException)
        {
            file.Identity = null;
            _localNotice = "本地续播暂不可用";
        }
    }

    private async Task SaveLocalAsync()
    {
        RememberLocal();
        if (_local?.Identity is not { } id || _last == null || _defaults == null) return;
        var point = new LocalBookmarks.Point(id, _local.Position);
        var policy = _defaults.LocalResumeId;
        try { await Task.Run(() => LocalBookmarks.Remember(LocalSettingsPath, policy, point)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            _localSaveFailed = true;
        }
    }
}
