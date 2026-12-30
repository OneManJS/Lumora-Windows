using System.Security.Cryptography;
using System.Text;
using Lumora.Windows.Server;

namespace Lumora.Windows.Playback;

/// <summary>跨集只记忆选中的语言、标题和轨道性质，不沿用源文件内的数字编号或字幕路径。</summary>
internal sealed record TrackHint(string? Language, string? TitleKey = null, bool? External = null,
    bool Forced = false, bool Commentary = false, bool Default = false)
{
    internal static TrackHint From(Track track) => Create(track.Language, track.Name, track.ExternalFile != null,
        track.Forced, track.Commentary, track.Default);

    internal static TrackHint From(MediaTrack track) => Create(track.Language, track.Title ?? track.DisplayTitle,
        track.IsExternal, track.IsForced, track.IsCommentary, track.IsDefault);

    private static TrackHint Create(string? language, string? title, bool external, bool forced, bool commentary, bool preferred)
    {
        title = string.IsNullOrWhiteSpace(title) ? null : title.Trim();
        bool Contains(string word) => title?.Contains(word, StringComparison.OrdinalIgnoreCase) == true;
        // 轨道名只用来判断两条字幕是否同名，保留摘要即可，避免把片名、文件路径或链接带到磁盘。
        string? key = title == null ? null : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(title.ToUpperInvariant())));
        return new TrackHint(LanguagePreference.Normalize(language, title), key, external,
            forced || Contains("forced") || Contains("强制"),
            commentary || Contains("commentary") || Contains("评论音轨") || Contains("导演解说") || Contains("講評"), preferred);
    }

    // 同一语种下优先沿用手选的版本。没有手选时避开解说和仅包含强制对白的字幕。
    internal int Score(TrackHint candidate)
    {
        bool sameTitle = TitleKey != null && TitleKey == candidate.TitleKey;
        int points = (Language, candidate.Language) switch
        {
            ("auto" or "off", _) => -1,
            (null, _) => sameTitle ? 50 : -1,
            ("zh", "zh" or "chs" or "cht") => 100,
            ("chs" or "cht", "zh") => 45,
            (_, null) => sameTitle ? 50 : -1,
            _ => Language == candidate.Language ? 100 : -1
        };
        if (points < 0) return -1;
        if (sameTitle) points += 36;
        if (External != null && candidate.External == External) points += 15;
        if (candidate.Commentary == Commentary) points += 24;
        if (candidate.Forced == Forced) points += 18;
        if (candidate.Default) points += 6;
        return points;
    }
}

internal static class LanguagePreference
{
    internal static readonly string[] Audio = ["auto", "zh", "yue", "en", "ja", "ko"];
    internal static readonly string[] Subtitles = ["auto", "zh", "chs", "cht", "en", "ja", "ko", "off"];
    internal static readonly string[] Secondary = ["off", "zh", "chs", "cht", "en", "ja", "ko"];

    internal static string Name(string code) => code == "auto" ? "自动" : code == "off" ? "默认关闭" : Label(code);

    internal static string Label(string code) => code switch
    {
        "zh" => "中文", "yue" => "粤语", "chs" => "简体中文", "cht" => "繁体中文",
        "en" => "英语", "ja" => "日语", "ko" => "韩语", _ => code
    };

    internal static string? Normalize(string? language, string? title = null)
    {
        var code = language?.Trim().Replace('_', '-').ToLowerInvariant();
        if (code is not { Length: > 0 and <= 35 } || !code.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'))
            code = null;
        var parts = code?.Split('-') ?? [];
        var first = parts.FirstOrDefault();
        switch (first)
        {
            case "yue": return "yue";
            case "chs": return "chs";
            case "cht": return "cht";
            case "en" or "eng": return "en";
            case "ja" or "jpn": return "ja";
            case "ko" or "kor": return "ko";
            case "zh" or "zho" or "chi" or "cmn":
                if (parts.Contains("yue")) return "yue";
                if (parts.Contains("hans")) return "chs";
                if (parts.Contains("hant")) return "cht";
                if (parts.Any(s => s is "cn" or "sg")) return "chs";
                if (parts.Any(s => s is "hk" or "mo" or "tw")) return "cht";
                break;
            case null or "und" or "unknown" or "mul" or "zxx": code = null; break;
            default: return code;
        }
        // 标记缺失或只写了 chi 时，再用轨道标题补全。避免把 English 中的 en 等子串当作独立标签。
        if (!string.IsNullOrWhiteSpace(title))
        {
            var text = title.ToLowerInvariant();
            var words = text.Split([' ', '.', '_', '-', '/', '[', ']', '(', ')', '·', '+'], StringSplitOptions.RemoveEmptyEntries);
            bool Has(params string[] tags) => words.Any(w => tags.Contains(w));
            if (text.Contains("粤语") || text.Contains("粵語") || Has("cantonese", "yue")) return "yue";
            if (text.Contains("简体") || text.Contains("簡體") || text.Contains("简中") || text.Contains("簡中") ||
                text.Contains("中简") || Has("chs", "hans", "simplified", "gb2312")) return "chs";
            if (text.Contains("繁体") || text.Contains("繁體") || text.Contains("繁中") || text.Contains("中繁") ||
                Has("cht", "hant", "traditional", "big5")) return "cht";
            if (code == null)
            {
                if (text.Contains("中文") || text.Contains("国语") || text.Contains("國語") || text.Contains("普通话") ||
                    Has("zh", "zho", "chi", "chinese", "mandarin")) return "zh";
                if (text.Contains("英语") || text.Contains("英文") || Has("eng", "en", "english")) return "en";
                if (text.Contains("日语") || text.Contains("日文") || Has("ja", "jpn", "japanese")) return "ja";
                if (text.Contains("韩语") || text.Contains("韩文") || Has("ko", "kor", "korean")) return "ko";
            }
        }
        return code != null ? "zh" : null;
    }

    private static string[] Codes(string? code) => code?.ToLowerInvariant() switch
    {
        null or "" or "auto" or "off" or "und" => [],
        "zh" or "zho" or "chi" or "cmn" => ["zh", "zho", "chi", "cmn", "chs", "zh-cn", "zh-hans", "cht", "zh-tw", "zh-hant"],
        "chs" => ["chs", "zh-hans", "zh-cn", "zh-sg"],
        "cht" => ["cht", "zh-hant", "zh-tw", "zh-hk", "zh-mo"],
        "yue" => ["yue", "zh-yue"], "en" or "eng" => ["en", "eng"],
        "ja" or "jpn" => ["ja", "jpn"], "ko" or "kor" => ["ko", "kor"],
        _ when code.Length <= 16 && code.All(c => char.IsAsciiLetterOrDigit(c) || c == '-') => [code],
        _ => []
    };

    internal static string Priority(string? code, string defaults) =>
        string.Join(",", Codes(code).Concat(defaults.Split(',')).Distinct(StringComparer.OrdinalIgnoreCase));

    internal static T? Match<T>(IEnumerable<T> tracks, TrackHint wanted, Func<T, TrackHint> describe, Func<T, bool> selected)
        where T : class
    {
        T? best = null;
        int highest = -1;
        foreach (var track in tracks)
        {
            int score = wanted.Score(describe(track));
            if (score < 0) continue;
            if (selected(track)) score++;
            if (score <= highest) continue;
            highest = score;
            best = track;
        }
        return best;
    }
}
