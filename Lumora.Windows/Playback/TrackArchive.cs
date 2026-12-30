using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Lumora.Windows.Playback;

internal sealed partial class TrackMemory
{
    private sealed record Entry(string Kind, string Id, Choices Tracks);
    private sealed record Archive(string Audio, string Main, string Second, Entry[] Entries);

    // 只保留匹配所需的标识、语言及轨道特征。选轨文件独立于登录文件，退出应用时不会改写登录凭据。
    internal byte[] Protect(ViewerSettings options, string login)
    {
        var entries = _recent.OrderBy(p => p.Value.Time)
            .Where(p => p.Key.Type.Length <= 32 && p.Key.Id.Length <= 256)
            .Select(p => new Entry(p.Key.Type, p.Key.Id, p.Value.Value)).ToArray();
        var profile = new Archive(options.AudioLanguage, options.SubtitleLanguage, options.SecondaryLanguage, entries);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(profile);
        try
        {
            return ProtectedData.Protect(bytes, Encoding.UTF8.GetBytes(login), DataProtectionScope.CurrentUser);
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    internal static TrackMemory Unprotect(byte[] encrypted, ViewerSettings options, string login)
    {
        var bytes = ProtectedData.Unprotect(encrypted, Encoding.UTF8.GetBytes(login), DataProtectionScope.CurrentUser);
        try
        {
            var profile = JsonSerializer.Deserialize<Archive>(bytes);
            if (profile?.Entries is not { Length: <= Capacity } entries) throw new JsonException();
            var memory = new TrackMemory();
            if (profile.Audio != options.AudioLanguage || profile.Main != options.SubtitleLanguage ||
                profile.Second != options.SecondaryLanguage) return memory;
            foreach (var row in entries)
            {
                if (row is not { Kind.Length: > 0 and <= 32, Id.Length: > 0 and <= 256, Tracks: not null }) continue;
                memory._recent[(row.Kind, row.Id)] = (row.Tracks, ++memory._sequence);
            }
            return memory;
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }
}
