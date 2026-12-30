using System.Net.Http;

namespace Lumora.Windows.Server;

internal enum ArtworkKind { Poster, Still, Backdrop }

/// <summary>新鲜度明确且在有效期内才能跳过回源。没有缓存约定的旧服务仍沿用会话内的版本缓存。</summary>
internal sealed record PosterData(byte[] Bytes, DateTimeOffset? FreshUntil, string? ETag, bool NoStore = false)
{
    internal static int Width(ArtworkKind kind) => kind switch
    {
        ArtworkKind.Backdrop => 1280, ArtworkKind.Still => 640, _ => 360
    };
    internal bool Fresh => FreshUntil > DateTimeOffset.UtcNow;
    internal bool InMemory => !NoStore && (FreshUntil == null || Fresh);
    internal bool OnDisk => !NoStore && (Fresh || ETag != null);

    internal static PosterData From(HttpResponseMessage response, byte[] bytes, bool noStore, PosterData? previous = null)
    {
        var headers = response.Headers;
        var policy = headers.CacheControl;
        var now = DateTimeOffset.UtcNow;
        string? tag = headers.ETag?.ToString() ?? previous?.ETag;
        if (tag is "*" or { Length: > 512 }) tag = null;
        DateTimeOffset? until = previous?.FreshUntil;
        if (policy?.NoCache == true || headers.Pragma.Any(p => p.Name.Equals("no-cache", StringComparison.OrdinalIgnoreCase)))
            until = DateTimeOffset.MinValue;
        else if (policy?.MaxAge is { } maxAge)
        {
            var age = headers.Age ?? TimeSpan.Zero;
            if (headers.Date is { } stamp && now - stamp > age) age = now - stamp;
            until = now.AddSeconds(Math.Clamp((maxAge - age).TotalSeconds, 0, 30 * 86400));
        }
        else if (response.Content.Headers.Expires is { } expires)
            until = expires > now.AddDays(30) ? now.AddDays(30) : expires;
        return new PosterData(bytes, until, tag, noStore);
    }
}
