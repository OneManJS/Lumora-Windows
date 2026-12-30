using System.Globalization;
using System.IO;
using System.Text;
using System.Xml;

namespace Lumora.Windows.Playback;

internal sealed record Danmaku(double Time, int Mode, int Bgr, string Text, int Units)
{
    internal bool Fixed => Mode is 4 or 5;
}

internal sealed record DanmakuFile(string Name, Danmaku[] Comments, int Skipped)
{
    internal const int MaxBytes = 8 * 1024 * 1024;
    internal const int MaxComments = 50000;

    internal static DanmakuFile Read(string file, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!string.Equals(Path.GetExtension(file), ".xml", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("请选择 XML 弹幕文件。");
        var path = Path.GetFullPath(file);
        if (path.StartsWith(@"\\", StringComparison.Ordinal))
            throw new InvalidDataException("请先把弹幕保存到本机。");
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 32768,
            FileOptions.SequentialScan);
        if (input.Length > MaxBytes) throw new InvalidDataException("弹幕文件超过 8 MiB。");
        using var xml = XmlReader.Create(input, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxBytes,
            IgnoreComments = true, IgnoreWhitespace = true, IgnoreProcessingInstructions = true
        });
        var rows = new List<Danmaku>();
        int total = 0;
        // ReadElementContentAsString 已经移到下一个节点，不能跳过相邻的下一条弹幕。
        xml.MoveToContent();
        while (!xml.EOF)
        {
            ct.ThrowIfCancellationRequested();
            if (xml.Depth > 16) throw new InvalidDataException("弹幕 XML 的嵌套层数过多。");
            if (xml.NodeType != XmlNodeType.Element || xml.LocalName != "d")
            {
                xml.Read();
                continue;
            }
            if (++total > MaxComments) throw new InvalidDataException("每个文件最多读取 5 万条弹幕。");
            var fields = xml.GetAttribute("p");
            string text = xml.ReadElementContentAsString();
            if (Parse(fields, text) is { } row) rows.Add(row);
        }
        if (rows.Count == 0) throw new InvalidDataException("未找到支持的滚动或固定弹幕。");
        var last = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var kept = new List<Danmaku>(rows.Count);
        foreach (var row in rows.OrderBy(row => row.Time))
        {
            ct.ThrowIfCancellationRequested();
            if (last.TryGetValue(row.Text, out double seen) && row.Time - seen < 3) continue;
            last[row.Text] = row.Time;
            kept.Add(row);
        }
        return new DanmakuFile(Path.GetFileName(path), [.. kept], total - kept.Count);
    }

    private static Danmaku? Parse(string? fields, string text)
    {
        if (fields is not { Length: > 0 and <= 512 } || text.Length is 0 or > 160) return null;
        var parts = fields.Split(',', 5);
        if (parts.Length < 4 || !double.TryParse(parts[0], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double seconds)
            || !double.IsFinite(seconds) || seconds is < 0 or > 604800 ||
            !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int mode) || mode is < 1 or > 6 ||
            !uint.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out uint rgb) || rgb > 0xffffff)
            return null;
        int bgr = (int)((rgb & 255) << 16 | (rgb & 0xff00) | (rgb >> 16));
        // ASS 只允许程序生成的样式。文件中的指令、换行、方向控制字符都不能穿透到叠层。
        var clean = new StringBuilder();
        int units = 0;
        bool space = false;
        foreach (var rune in text.EnumerateRunes())
        {
            if (Rune.IsWhiteSpace(rune)) { space = clean.Length > 0; continue; }
            if (Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format) continue;
            if (space) { clean.Append(' '); units++; space = false; }
            int value = rune.Value switch { '{' => '｛', '}' => '｝', '\\' => '＼', _ => rune.Value };
            if (value <= char.MaxValue) clean.Append((char)value);
            else clean.Append(rune.ToString());
            units += value < 128 ? 1 : 2;
            if (units > 128) return null;
        }
        return units == 0 ? null : new Danmaku(seconds, mode, bgr, clean.ToString(), units);
    }
}
