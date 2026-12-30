using System.IO;
using System.Net;
using System.Text;
using Lumora.Windows.Server;

namespace Lumora.Windows.Playback;

internal sealed record DialogueCue(double Start, double End, string Text);

internal static class DialogueScript
{
    internal const int Capacity = 20000;
    internal const int LineLimit = 512;

    internal static DialogueCue[] Read(string? local, byte[]? received, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (received != null) return Parse(received, ct);
        if (local == null || Path.GetExtension(local).ToLowerInvariant() is not (".srt" or ".vtt" or ".ass" or ".ssa") ||
            !LocalFiles.OnFixedDisk(local)) return [];
        // 路径只来自用户明确选择的文件，或本次本地播放的同名字幕。
        try
        {
            using var stream = new FileStream(local, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length is <= 0 or > SubtitleBuffer.MaxBytes) return [];
            var buffer = new byte[(int)stream.Length];
            stream.ReadExactly(buffer);
            return Parse(buffer, ct);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return [];
        }
    }

    internal static DialogueCue[] Parse(byte[] bytes, CancellationToken ct)
    {
        if (bytes.Length is 0 or > SubtitleBuffer.MaxBytes) return [];
        using var input = new MemoryStream(bytes, writable: false);
        using var reader = new StreamReader(input, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: true);
        try
        {
            return ParseLines(reader, ct);
        }
        catch (DecoderFallbackException)
        {
            // 常见的本地简体中文字幕可能使用 GBK。仍无法解码就退回实际显示的文字。
            var gb = CodePagesEncodingProvider.Instance.GetEncoding(54936, EncoderFallback.ExceptionFallback,
                DecoderFallback.ExceptionFallback);
            if (gb == null) return [];
            try
            {
                using var legacy = new StringReader(gb.GetString(bytes));
                return ParseLines(legacy, ct);
            }
            catch (DecoderFallbackException) { return []; }
        }
    }

    private static DialogueCue[] ParseLines(TextReader reader, CancellationToken ct)
    {
        var cues = new List<DialogueCue>();
        var words = new StringBuilder();
        bool events = false, skip = false;
        double from = -1, to = 0;
        int assStart = 1, assEnd = 2, assText = 9;
        void Finish()
        {
            if (from >= 0 && to > from && words.Length != 0 && cues.Count < Capacity)
            {
                string clean = Clean(words.ToString(), events);
                if (clean.Length != 0) cues.Add(new DialogueCue(from, to, clean));
            }
            from = -1;
            words.Clear();
        }
        while (reader.ReadLine() is { } raw && cues.Count < Capacity)
        {
            ct.ThrowIfCancellationRequested();
            var line = raw.Trim();
            if (line.Length == 0) { Finish(); skip = false; continue; }
            if (skip) continue;
            if (from < 0 && line.StartsWith('[') && line.EndsWith(']'))
            {
                events = line.Equals("[Events]", StringComparison.OrdinalIgnoreCase);
                continue;
            }
            if (events)
            {
                if (line.StartsWith("Format:", StringComparison.OrdinalIgnoreCase))
                {
                    var names = line[7..].Split(',', 33, StringSplitOptions.TrimEntries);
                    int Field(string key) => Array.FindIndex(names, s => s.Equals(key, StringComparison.OrdinalIgnoreCase));
                    (assStart, assEnd, assText) = (Field("Start"), Field("End"), Field("Text"));
                }
                if (!line.StartsWith("Dialogue:", StringComparison.OrdinalIgnoreCase) ||
                    assStart < 0 || assEnd < 0 || assText <= Math.Max(assStart, assEnd)) continue;
                var columns = line[9..].Split(',', assText + 1, StringSplitOptions.TrimEntries);
                if (columns.Length <= assText) continue;
                from = Stamp(columns[assStart]);
                to = Stamp(columns[assEnd]);
                words.Append(columns[assText].AsSpan(0, Math.Min(2048, columns[assText].Length)));
                Finish();
                continue;
            }
            if (from < 0 && (line is "NOTE" or "STYLE" or "REGION" || line.StartsWith("NOTE ", StringComparison.Ordinal)))
            {
                skip = true;
                continue;
            }
            int arrow = line.IndexOf("-->", StringComparison.Ordinal);
            if (arrow > 0 && arrow <= 32)
            {
                Finish();
                from = Stamp(line[..arrow].Trim());
                string end = line[(arrow + 3)..].TrimStart();
                int split = end.AsSpan().IndexOfAny(' ', '\t');
                to = Stamp(split < 0 ? end : end[..split]);
                continue;
            }
            if (from < 0 || words.Length >= 2048) continue;
            if (words.Length > 0) words.Append(' ');
            words.Append(line.AsSpan(0, Math.Min(2048 - words.Length, line.Length)));
        }
        Finish();
        return cues.OrderBy(c => c.Start).ToArray();
    }

    private static double Stamp(string time) => time.Length is > 3 and < 24 && time.Contains(':')
        ? PlayerView.ParseTime(time.Replace(',', '.'), 3600000) ?? -1 : -1;

    private static string Clean(string value, bool ass)
    {
        if (ass)
        {
            if (value.Contains(@"{\p1", StringComparison.OrdinalIgnoreCase)) return "";
            value = value.Replace(@"\N", " ").Replace(@"\n", " ").Replace(@"\h", " ");
        }
        var text = new StringBuilder();
        bool space = false;
        for (int i = 0; i < value.Length && text.Length < LineLimit; i++)
        {
            char c = value[i];
            if ((c == '<' && i + 1 < value.Length && !char.IsWhiteSpace(value[i + 1])) ||
                c == '{' && i + 1 < value.Length && value[i + 1] == '\\')
            {
                int close = value.IndexOf(c == '<' ? '>' : '}', i + 1);
                if (close >= 0) { i = close; continue; }
            }
            if (char.IsWhiteSpace(c)) space = text.Length > 0;
            else if (!char.IsControl(c))
            {
                if (space) text.Append(' ');
                text.Append(c);
                space = false;
            }
        }
        return WebUtility.HtmlDecode(text.ToString()).Trim();
    }

    // 按起点二分查找，更新进度时不从头扫描台词。
    internal static int At(IReadOnlyList<DialogueCue> cues, double position)
    {
        int low = 0, high = cues.Count;
        while (low < high)
        {
            int mid = low + (high - low) / 2;
            if (cues[mid].Start <= position) low = mid + 1;
            else high = mid;
        }
        return low - 1;
    }
}
