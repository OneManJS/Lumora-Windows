using System.Windows;
using System.Windows.Media;

namespace Lumora.Windows;

/// <summary>缺图条目使用分层山景和原片名。画笔按色组冻结复用，不拉取额外图片。</summary>
internal static class CoverIllustration
{
    private static readonly Brush[] Palettes =
    [
        Paint(0x181B3B, 0xCD7B9C, 0xFFCCA4, 0x533756, 0x251C37),
        Paint(0x101F3A, 0x6A93CA, 0xD0E9FC, 0x334F7C, 0x1D274B),
        Paint(0x321E35, 0xE17B56, 0xFFDB93, 0x763849, 0x321E32),
        Paint(0x102534, 0x549B98, 0xC7F6E8, 0x225765, 0x14293A),
        Paint(0x271947, 0x998BCD, 0xFFE0C9, 0x543F83, 0x2C2151)
    ];

    internal static Brush For(string title) => Palettes[title.Sum(c => (int)c) % Palettes.Length];

    private static Brush Paint(int sky, int horizon, int sun, int distant, int near)
    {
        static Color Tint(int rgb) => Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
        var area = new Rect(0, 0, 200, 300);
        var group = new DrawingGroup { ClipGeometry = new RectangleGeometry(area) };
        using (var pen = group.Open())
        {
            pen.DrawRectangle(new LinearGradientBrush(Tint(sky), Tint(horizon), new Point(.45, 0),
                new Point(.5, .57)), null, area);
            var halo = new RadialGradientBrush(Tint(sun), Colors.Transparent) { Opacity = .38 };
            pen.DrawEllipse(halo, null, new Point(102, 125), 85, 85);
            var light = new SolidColorBrush(Tint(sun));
            pen.DrawEllipse(light, null, new Point(102, 125), 39, 39);
            var star = new SolidColorBrush(Color.FromArgb(160, 255, 255, 255));
            for (int i = 0; i < 27; i++)
            {
                double r = i % 5 == 0 ? .9 : .48;
                pen.DrawEllipse(star, null, new Point(i * 113 % 197, 5 + i * i * 23 % 83), r, r);
            }
            pen.DrawGeometry(new SolidColorBrush(Tint(distant)) { Opacity = .57 }, null,
                Geometry.Parse("M0,110 L50,139 76,132 110,146 168,108 200,100 V300 H0 Z"));
            pen.DrawGeometry(new SolidColorBrush(Tint(distant)), null,
                Geometry.Parse("M0,135 Q31,140 64,159 L80,154 111,167 171,141 200,149 V300 H0 Z"));
            pen.DrawGeometry(new SolidColorBrush(Tint(near)), null,
                Geometry.Parse("M0,145 L25,169 56,177 113,198 200,153 V300 H0 Z"));
            pen.DrawGeometry(new LinearGradientBrush(Tint(sky), Color.FromRgb(16, 17, 29), 90), null,
                Geometry.Parse("M0,220 Q100,200 200,174 V300 H0 Z"));
        }
        var brush = new DrawingBrush(group) { Stretch = Stretch.UniformToFill };
        brush.Freeze();
        return brush;
    }
}
