namespace Lumora.Windows.Playback;

internal static class GestureHint
{
    internal static string Hold(int width, double rate)
    {
        int center = width / 2;
        return $@"{{\an7\pos({center - 115},99)\bord0\shad0\1c&H170F0D&\alpha&H34&\p1}}m 25 0 l 205 0 b 239 0 239 50 205 50 l 25 50 b -9 50 -9 0 25 0
{{\an7\pos({center - 89},116)\bord0\shad0\1c&H72B4FF&\p1}}m 0 0 l 11 8 0 16 m 12 0 l 23 8 12 16
{{\an5\pos({center + 14},124)\bord0\shad0\1c&HFFFFFF&\fnMicrosoft YaHei\fs24\b1}}{rate:0.0#}×  加速播放".Replace("\r", "");
    }

    // 仅使用程序生成的时间、数字和固定提示。ASS 颜色顺序为蓝、绿、红。
    internal static string Draw(int width, string main, string note, double amount)
    {
        int center = width / 2, filled = (int)Math.Round(252 * Math.Clamp(amount, 0, 1));
        var fill = filled == 0 ? "" : $@"{{\an7\pos({center - 126},410)\bord0\shad0\1c&H72B4FF&\p1}}m 0 0 l {filled} 0 {filled} 4 0 4";
        return $@"{{\an7\pos({center - 156},282)\bord0\shad0\1c&H170F0D&\alpha&H28&\p1}}m 18 0 l 294 0 b 304 0 312 8 312 18 l 312 138 b 312 148 304 156 294 156 l 18 156 b 8 156 0 148 0 138 l 0 18 b 0 8 8 0 18 0
{{\an5\pos({center},328)\bord0\shad0\1c&HFFFFFF&\fnSegoe UI\fs52\b1}}{main}
{{\an5\pos({center},380)\bord0\shad0\1c&HF2E5D9&\fnMicrosoft YaHei\fs23}}{note}
{{\an7\pos({center - 126},410)\bord0\shad0\1c&H5C534E&\p1}}m 0 0 l 252 0 252 4 0 4
{fill}".Replace("\r", "");
    }
}
