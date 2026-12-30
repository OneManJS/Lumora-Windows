using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Lumora.Windows.Playback;

namespace Lumora.Windows;

/// <summary>发现、详情和继续观看页共用的续播提示。时间来自播放入口，时长未知时只显示位置。</summary>
internal sealed class WatchMeter : StackPanel
{
    private readonly Border _rail;
    private readonly Border _ink;
    private readonly TextBlock _time;
    internal string Label => _time.Text;
    internal double Fraction { get; private set; }

    public WatchMeter()
    {
        Orientation = Orientation.Horizontal;
        Visibility = Visibility.Collapsed;
        VerticalAlignment = VerticalAlignment.Center;
        _ink = new Border { Background = (Brush)FindResource("ActionFill"), CornerRadius = new CornerRadius(2),
            HorizontalAlignment = HorizontalAlignment.Left };
        _rail = new Border { Width = 78, Height = 4, Background = new SolidColorBrush(Color.FromArgb(65, 255, 255, 255)),
            CornerRadius = new CornerRadius(2), Child = _ink, Margin = new Thickness(0, 1, 10, 0) };
        _time = new TextBlock { FontSize = 13, Foreground = (Brush)FindResource("Ink"),
            TextTrimming = TextTrimming.CharacterEllipsis };
        Children.Add(_rail);
        Children.Add(_time);
    }

    internal WatchMeter(bool wide) : this()
    {
        if (!wide) return;
        Orientation = Orientation.Vertical;
        Children.Clear();
        Children.Add(_time);
        Children.Add(_rail);
        _rail.Width = double.NaN;
        _rail.Margin = new Thickness(0, 7, 0, 0);
        _rail.SizeChanged += (_, _) => SizeInk();
    }

    private void SizeInk()
    {
        double width = double.IsNaN(_rail.Width) ? _rail.ActualWidth : _rail.Width;
        _ink.Width = Fraction > 0 && width > 0 ? Math.Clamp(width * Fraction, Math.Min(2, width), width) : 0;
    }

    internal void ShowPosition(double seconds, long? totalTicks, bool remaining = false)
    {
        double total = totalTicks is > 0 ? TimeSpan.FromTicks(totalTicks.Value).TotalSeconds : 0;
        bool resume = double.IsFinite(seconds) && seconds > 0 && (total <= 0 || seconds < total);
        Visibility = resume ? Visibility.Visible : Visibility.Collapsed;
        Fraction = resume && total > 0 ? seconds / total : 0;
        _rail.Visibility = Fraction > 0 ? Visibility.Visible : Visibility.Collapsed;
        SizeInk();
        _time.Text = !resume ? "" : seconds < 1 ? "已看不足 1 秒" : "已看至 " + PlayerView.Clock(seconds);
        if (remaining && Fraction > 0) _time.Text += "   ·   剩余 " + PlayerView.Clock(Math.Ceiling(total - seconds));
        AutomationProperties.SetName(this, _time.Text);
    }
}
