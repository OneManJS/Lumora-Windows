using System.Globalization;
using System.Text;

namespace Lumora.Windows.Playback;

internal enum ActionGlyph { Text, Play, Pause, Forward, Back, Speed, Volume, Mute, Seek }

/// <summary>操作反馈和视频在同一画面上绘制。底色、图标与进度条独立于片源字幕及 WPF 控件。</summary>
internal static class ActionHint
{
    private const string Accent = "72B4FF", Ink = "1B1410";
    private const string Speaker = "m 0 7 l 6 7 13 1 13 23 6 17 0 17";
    private static string? Icon(ActionGlyph glyph) => glyph switch
    {
        ActionGlyph.Play => "m 4 2 l 21 12 4 22",
        ActionGlyph.Pause => "m 4 2 l 10 2 10 22 4 22 m 15 2 l 21 2 21 22 15 22",
        ActionGlyph.Speed or ActionGlyph.Forward => "m 0 3 l 12 12 0 21 m 12 3 l 24 12 12 21",
        ActionGlyph.Back => "m 12 3 l 0 12 12 21 m 24 3 l 12 12 24 21",
        ActionGlyph.Seek => "m 0 10 l 24 10 24 14 0 14 m 8 4 l 13 4 13 20 8 20",
        ActionGlyph.Mute => Speaker + " m 16 9 l 18 7 21 10 24 7 26 9 23 12 26 15 24 17 21 14 18 17 16 15 19 12",
        ActionGlyph.Volume => Speaker +
            " m 16 7 b 21 9 21 15 16 17 l 16 14 b 18 13 18 11 16 10" +
            " m 19 3 b 28 7 28 17 19 21 l 19 18 b 25 15 25 9 19 6",
        _ => null
    };

    private static string Panel(int width) =>
        $"m 14 0 l {width - 14} 0 b {width - 6} 0 {width} 6 {width} 14 l {width} 42 " +
        $"b {width} 50 {width - 6} 56 {width - 14} 56 l 14 56 b 6 56 0 50 0 42 l 0 14 b 0 6 6 0 14 0";

    // 只有程序生成的绘图指令能进入 ASS。片源标题或轨道名称中的控制字符只作为普通文字处理。
    internal static (string Text, double Width) Label(string value)
    {
        var plain = new StringBuilder();
        double width = 0;
        foreach (var rune in value.EnumerateRunes())
        {
            if (Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format) continue;
            if (width > 830) { plain.Append('…'); width += 26; break; }
            int code = rune.Value switch { '{' => '｛', '}' => '｝', '\\' => '＼', _ => rune.Value };
            width += code switch { ' ' or ':' or '.' => 7, >= '0' and <= '9' => 15, '%' => 23, < 256 => 16, _ => 26 };
            plain.Append(new Rune(code).ToString());
        }
        return (plain.ToString(), width);
    }

    internal static string Draw(int width, int top, string value, ActionGlyph glyph, int level)
    {
        int x = 24, y = Math.Max(21, top);
        var icon = Icon(glyph);
        bool meter = glyph == ActionGlyph.Volume && width >= 330;
        var (text, estimate) = Label(meter ? $"{Math.Clamp(level, 0, 100)}%" : value);
        int left = icon == null ? 19 : 56;
        int size = Math.Min(width - x * 2, meter ? 270 : left + (int)Math.Ceiling(estimate) + 19);
        var canvas = new StringBuilder(700);
        void Shape(int dx, int dy, string color, string path, string alpha = "00") =>
            canvas.AppendLine($@"{{\an7\pos({x + dx},{y + dy})\bord0\shad0\1c&H{color}&\alpha&H{alpha}&\p1}}{path}");
        Shape(0, 0, Ink, Panel(size), "22");
        if (icon != null) Shape(18, 16, Accent, icon);
        int center = x + (left + size - 19) / 2;
        if (meter)
        {
            int amount = (int)Math.Round(Math.Clamp(level, 0, 100) * 1.22);
            Shape(58, 26, "67615F", "m 0 0 l 122 0 122 5 0 5");
            if (amount > 0) Shape(58, 26, Accent, $"m 0 0 l {amount} 0 {amount} 5 0 5");
            center = x + 224;
        }
        int font = Math.Clamp((int)Math.Floor(26 * (size - left - 16) / Math.Max(1, estimate)), 13, 26);
        int scale = Math.Clamp((int)(2600d * (size - left - 16) / Math.Max(1, font * estimate)), 18, 100);
        canvas.Append($@"{{\an5\pos({center},{y + 28})\fscx{scale}\q2\bord0\shad0\1c&HFFFFFF&\fnMicrosoft YaHei\fs{font}\b1}}{text}");
        return canvas.Replace("\r", "").ToString();
    }
}

internal partial class PlayerView
{
    private const string ActionLayer = "733";
    private long _actionUntil;

    private void ShowAction(string text, ActionGlyph glyph = ActionGlyph.Text, int level = -1)
    {
        WakeControls();
        if (!_ready || _stopping || _switching || Engine is not { } mpv) return;
        int inset = mpv.ActionInset(_lastSecondary != null);
        if (_actionTop != inset)
        {
            mpv.SetNumber("osd-margin-y", inset);
            _actionTop = inset;
        }
        double height = Math.Max(Video.ActualHeight, 1);
        int h = (int)Math.Clamp(Math.Round(height * 1.15), 360, 720);
        int w = (int)Math.Clamp(Math.Round(Video.ActualWidth * h / height), 260, 4096);
        int top = (int)Math.Ceiling(inset * h / 720d);
        string draw = ActionHint.Draw(w, top, text, glyph, level);
        if (mpv.Command("osd-overlay", ActionLayer, "ass-events", draw, w.ToString(CultureInfo.InvariantCulture),
            h.ToString(CultureInfo.InvariantCulture), "6"))
            _actionUntil = Environment.TickCount64 + 800;
    }

    private void ClearAction()
    {
        if (_actionUntil == 0) return;
        _actionUntil = 0;
        Engine?.Command("osd-overlay", ActionLayer, "none", "");
    }
}
