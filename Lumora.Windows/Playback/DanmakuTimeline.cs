using System.Text;

namespace Lumora.Windows.Playback;

internal sealed record DanmakuStyle(int Lines = 5, int Travel = 9, int Opacity = 80, string Filter = "");

internal sealed class DanmakuTimeline
{
    private sealed record Slot(Danmaku Row, int Lane, double End);
    private readonly Slot[] _slots;
    private readonly DanmakuStyle _style;
    internal int Count => _slots.Length;

    internal DanmakuTimeline(DanmakuFile file, DanmakuStyle style, CancellationToken ct)
    {
        _style = style;
        var keywords = style.Filter.Split([',', '，', '、', ';', '；'],
            StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var slots = new List<Slot>();
        var free = new double[style.Lines];
        foreach (var row in file.Comments)
        {
            ct.ThrowIfCancellationRequested();
            if (Blocked(row.Text)) continue;
            // 同一行同一时刻只保留一条，长文字和逆向移动均不会追尾或覆盖固定弹幕。
            for (int n = 0; n < free.Length; n++)
            {
                int lane = row.Mode == 4 ? free.Length - 1 - n : n;
                if (free[lane] > row.Time) continue;
                double end = row.Time + (row.Fixed ? 4.5 : style.Travel);
                free[lane] = end + .10;
                slots.Add(new Slot(row, lane, end));
                break;
            }
        }
        _slots = [.. slots];

        bool Blocked(string text)
        {
            foreach (string word in keywords)
                if (text.Contains(word, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }
    }

    // 每次按解码时间定位，暂停和跳转不依赖上一帧。二分后只遍历最近一个滚动周期。
    internal string Render(double position, int width, out bool moving)
    {
        moving = false;
        if (!double.IsFinite(position) || position < 0 || width < 1) return "";
        int left = 0, right = _slots.Length;
        while (left < right)
        {
            int mid = left + (right - left) / 2;
            if (_slots[mid].Row.Time <= position - _style.Travel) left = mid + 1;
            else right = mid;
        }
        StringBuilder? lines = null;
        int alpha = (int)Math.Round((100 - _style.Opacity) * 2.55);
        for (int i = left; i < _slots.Length; i++)
        {
            var slot = _slots[i];
            var row = slot.Row;
            if (row.Time > position) break;
            if (position >= slot.End) continue;
            int y = 132 + slot.Lane * 380 / (_style.Lines - 1);
            int font = 32;
            int x = width / 2;
            if (row.Fixed)
            {
                font = Math.Clamp((width - 60) * 2 / row.Units, 14, 32);
            }
            else
            {
                moving = true;
                int length = 18 * row.Units + 16;
                double progress = (position - row.Time) / _style.Travel;
                x = (int)Math.Round(row.Mode == 6 ? -length + (width + length) * progress :
                    width - (width + length) * progress);
            }
            lines ??= new StringBuilder(512);
            if (lines.Length > 0) lines.Append('\n');
            int c = row.Bgr;
            bool dark = ((c & 255) * 3 + ((c >> 8) & 255) * 6 + (c >> 16)) < 750;
            lines.Append(@"{\an").Append(row.Fixed ? '8' : '7').Append(@"\q2\pos(").Append(x).Append(',').Append(y)
                .Append(@")\fnMicrosoft YaHei\fs").Append(font).Append(@"\bord1.7\shad0\1c&H")
                .Append(c.ToString("X6")).Append(@"&\3c&H").Append(dark ? "FAFAFA" : "101010")
                .Append(@"&\alpha&H").Append(alpha.ToString("X2")).Append("&}").Append(row.Text);
        }
        return lines?.ToString() ?? "";
    }
}
