using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Lumora.Windows.Playback;

/// <summary>只在进度条拖动期间显示。停留取图与刻度绘制彼此独立。</summary>
internal sealed class ScrubRuler : StackPanel
{
    private readonly Ticks _ticks = new() { Height = 16, Margin = new Thickness(0, 0, 0, 3) };
    private readonly TextBlock _hint = new()
    {
        FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center,
        Foreground = new SolidColorBrush(Color.FromRgb(199, 205, 221))
    };

    public ScrubRuler()
    {
        Children.Add(_ticks);
        Children.Add(_hint);
    }

    internal string Hint => _hint.Text;

    internal void Update(TimelineScrub drag, double duration)
    {
        Visibility = Visibility.Visible;
        _ticks.Visibility = drag.Fine ? Visibility.Visible : Visibility.Collapsed;
        if (drag.Fine) _ticks.Update(drag.Target, drag.SecondsPerTick, duration);
        string hint = !drag.Fine ? "向上拖动或按住 Ctrl 精细定位" :
            drag.SecondsPerTick < .001 ? "精细定位   ·   松开跳转" : $"精细定位   ·   每大格 {drag.SecondsPerTick:0.###} 秒";
        if (_hint.Text != hint) _hint.Text = hint;
    }

    private sealed class Ticks : FrameworkElement
    {
        private readonly SolidColorBrush _minor = new(Color.FromRgb(96, 104, 125));
        private readonly SolidColorBrush _major = new(Color.FromRgb(188, 198, 220));
        private readonly SolidColorBrush _needle = new(Color.FromRgb(255, 177, 98));
        private double _time, _step, _duration;

        internal void Update(double time, double step, double duration)
        {
            _time = time;
            _step = step;
            _duration = duration;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            if (_step <= 0 || ActualWidth <= 0) return;
            double center = ActualWidth / 2;
            double position = _time / _step * 5;
            int radius = (int)Math.Ceiling(center * 5 / TimelineScrub.TickWidth);
            long first = Math.Max(0, (long)Math.Floor(position) - radius);
            long last = Math.Min((long)Math.Floor(_duration / _step * 5), first + radius * 2 + 1);
            for (long i = first; i <= last; i++)
            {
                double x = Math.Round(center + (i - position) * TimelineScrub.TickWidth / 5);
                if (x < 1 || x >= ActualWidth - 1 || Math.Abs(x - center) < 2) continue;
                bool major = i % 5 == 0;
                dc.DrawRectangle(major ? _major : _minor, null, new Rect(x, major ? 4 : 10, 1, major ? 11 : 5));
            }
            dc.DrawRoundedRectangle(_needle, null, new Rect(center - 1.5, 0, 3, 16), 1.5, 1.5);
        }
    }
}
