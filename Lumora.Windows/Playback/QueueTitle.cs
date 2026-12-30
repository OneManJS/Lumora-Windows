using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace Lumora.Windows.Playback;

/// <summary>相邻文件可能只有靠后的集数不同。保留片名开头、集号或文件尾部，并高亮搜索词。</summary>
internal sealed class QueueTitle : TextBlock
{
    private static readonly Regex Episode = new(@"[Ss]\d{1,3}[\s._-]?[Ee]\d{1,5}|第[〇零一二两三四五六七八九十百千\d]{1,8}[集话期章回]",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private readonly string _title;
    private readonly string[] _words;
    private readonly Brush _accent;

    internal QueueTitle(string title, string query, Brush accent)
    {
        _title = title;
        _accent = accent;
        _words = query.Length == 0 || query[0] is '#' or '＃' && int.TryParse(query.AsSpan(1), out _) ? [] :
            query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        FontSize = 14;
        FontWeight = FontWeights.SemiBold;
        TextTrimming = TextTrimming.CharacterEllipsis;
        TextWrapping = TextWrapping.NoWrap;
        SetLabel(title);
        SizeChanged += (_, args) => { if (args.WidthChanged) Fit(args.NewSize.Width); };
    }

    private void Fit(double width)
    {
        if (width < 28 || _title.Length < 2) return;
        var face = new Typeface(FontFamily, FontStyle, FontWeight, FontStretch);
        double scale = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        bool Fits(string label) => new FormattedText(label, CultureInfo.CurrentUICulture, FlowDirection, face,
            FontSize, Foreground, scale).WidthIncludingTrailingWhitespace <= width - 3;
        string shortName = Shorten(_title, _words, Fits);
        if (Text != shortName) SetLabel(shortName);
    }

    internal static string Shorten(string text, string[] words, Func<string, bool> fits)
    {
        if (fits(text)) return text;
        // 切分按可见字符而非 UTF-16 单元，避免从组合音标、代理项或表情符号中间截断。
        int[] points = [.. StringInfo.ParseCombiningCharacters(text), text.Length];
        if (points.Length < 4) return text;
        var episode = Episode.Match(text);
        int mark = episode.Success ? episode.Index : -1;
        int length = episode.Length;
        foreach (string word in words)
        {
            int index = text.IndexOf(word, StringComparison.OrdinalIgnoreCase);
            if (index < 1 || index <= mark || index < text.Length / 3) continue;
            mark = index;
            length = word.Length;
        }
        int start = mark > 0 ? Array.BinarySearch(points, mark) : -1;
        int end = mark > 0 ? Array.BinarySearch(points, mark + length) : -1;
        // 集号本就在开头时保留后续的标题文字，交给常规尾部省略。
        if (start > 0 && end > start && fits(text[..points[end]] + "…")) return text;
        if (start < 1 || end <= start)
        {
            end = points.Length - 1;
            start = Math.Max(1, end - 6);
        }
        string Tail() => "…" + text[points[start]..points[end]] + (end == points.Length - 1 ? "" : "…");
        while (end > start + 1 && !fits(text[..points[1]] + Tail()))
        {
            if (mark > 0) end--;
            else start++;
        }
        string tail = Tail();
        int lo = 1, hi = start;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) / 2;
            if (fits(text[..points[mid]] + tail)) lo = mid;
            else hi = mid - 1;
        }
        return text[..points[lo]].TrimEnd() + tail;
    }

    private void SetLabel(string text)
    {
        if (_words.Length == 0) { Text = text; return; }
        var hit = new bool[text.Length];
        foreach (string word in _words)
        {
            int index = 0;
            while ((index = text.IndexOf(word, index, StringComparison.OrdinalIgnoreCase)) >= 0)
            {
                Array.Fill(hit, true, index, word.Length);
                index += word.Length;
            }
        }
        Inlines.Clear();
        for (int start = 0, next; start < text.Length; start = next)
        {
            next = start + 1;
            while (next < text.Length && hit[next] == hit[start]) next++;
            var run = new Run(text[start..next]);
            if (hit[start]) run.Foreground = _accent;
            Inlines.Add(run);
        }
    }
}
