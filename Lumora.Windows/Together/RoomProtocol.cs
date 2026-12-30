using System.Text.Json;
using System.Text.RegularExpressions;
using Lumora.Windows.Server;

namespace Lumora.Windows.Together;

internal sealed record RoomTimeline(string Item, double Position, bool Playing, double Rate)
{
    internal bool Valid => Item is { Length: >= 1 and <= 64 } && Item.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-')
        && Position is >= 0 and <= 604800 && Rate is >= .25 and <= 4;
    internal double Project(double elapsedMs) =>
        Math.Min(604800, Position + (Playing ? Math.Max(0, elapsedMs) * Rate / 1000 : 0));
}

internal sealed record RoomMember(string Id, string Name, bool Host, bool Direct = false);
internal sealed record RoomMessage(RoomMember Sender, string Text);
internal sealed record RoomState(string Code, string Me, RoomMember[] Members, RoomTimeline Timeline,
    long Seq, bool Feedback = false)
{
    internal RoomMember? Owner => Members.FirstOrDefault(m => m.Host);
    internal bool Hosting => Owner?.Id == Me;
    internal bool Valid => RoomLink.ValidCode(Code) && Members is { Length: > 0 and <= 8 } &&
        Members.All(m => m?.Id is { Length: 16 } && m.Id.All(char.IsAsciiHexDigit) && m.Name != null)
        && Members.Select(m => m.Id).Distinct().Count() == Members.Length &&
        Members.Any(m => m.Id == Me) && Members.Count(m => m.Host) <= 1 &&
        Timeline?.Valid == true && Seq is >= 0 and < 9007199254740992;
}

internal static partial class RoomLink
{
    [GeneratedRegex("^[A-Z2-9]{10}$", RegexOptions.CultureInvariant)]
    private static partial Regex CodePattern();
    internal static bool ValidCode(string? value) => value is { Length: 10 } && CodePattern().IsMatch(value);
    private static Uri WebRoot(Uri server) => server.AbsolutePath.EndsWith("/emby/", StringComparison.OrdinalIgnoreCase)
        ? new Uri(server, "../") : server;

    public static string Invite(Uri server, string code) => ValidCode(code)
        ? new Uri(WebRoot(server), "watch#together=" + code).AbsoluteUri : "";

    public static string Parse(Uri server, string input)
    {
        var raw = input.Trim();
        if (Uri.TryCreate(raw, UriKind.Absolute, out var link))
        {
            var expected = new Uri(WebRoot(server), "watch");
            if (link.UserInfo != "" || link.Query != "" || link.Scheme != expected.Scheme ||
                link.Authority != expected.Authority || link.AbsolutePath.TrimEnd('/') != expected.AbsolutePath ||
                !link.Fragment.StartsWith("#together=", StringComparison.OrdinalIgnoreCase))
                throw new LibraryException("请使用当前拾光服务器的邀请链接，或直接输入 10 位房间码。");
            raw = link.Fragment["#together=".Length..];
        }
        var code = string.Concat(raw.Where(c => !char.IsWhiteSpace(c) && c != '-')).ToUpperInvariant();
        return ValidCode(code) ? code : throw new LibraryException("请输入 10 位房间码或完整邀请链接。");
    }
}

internal static class RoomProtocol
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        MaxDepth = 20
    };

    internal static byte[] Command(object command)
    {
        // 外层类型和 Data 的大小写必须沿用网页协议。
        return JsonSerializer.SerializeToUtf8Bytes(new { MessageType = "WatchParty",
            Data = JsonSerializer.SerializeToElement(command, Json) });
    }
}
