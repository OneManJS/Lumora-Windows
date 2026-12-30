using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace Lumora.Windows.Playback;

internal partial class PlaybackNotice : UserControl
{
    private readonly Popup _popup;
    private readonly bool _next;
    internal bool Showing { get; private set; }
    internal Point Offset => new(_popup.HorizontalOffset, _popup.VerticalOffset);
    internal bool Open => _popup.IsOpen;

    [StructLayout(LayoutKind.Sequential)]
    private struct ScreenPoint { public int X, Y; }

    [DllImport("user32.dll")]
    private static extern nint MonitorFromPoint(ScreenPoint point, uint flags);

    internal static bool OnScreen(FrameworkElement video, double x, double y)
    {
        // 独立 Popup 会被 Windows 自动夹到最近显示器。宿主离开屏幕时不能把提示留在其他窗口上方。
        var pt = video.PointToScreen(new Point(x, y));
        return MonitorFromPoint(new ScreenPoint { X = (int)pt.X, Y = (int)pt.Y }, 0) != 0;
    }

    internal PlaybackNotice(FrameworkElement video, bool next)
    {
        InitializeComponent();
        _next = next;
        ItemRow.Visibility = CancelNext.Visibility = Track.Visibility = next ? Visibility.Visible : Visibility.Collapsed;
        Dismiss.Visibility = next ? Visibility.Collapsed : Visibility.Visible;
        _popup = new Popup
        {
            Child = this, PlacementTarget = video, Placement = PlacementMode.Relative,
            AllowsTransparency = true, StaysOpen = true, Focusable = false
        };
        if (next)
        {
            Act.Content = "立即播放";
            Act.ToolTip = "现在切换到下一项";
        }
    }

    internal void Present(FrameworkElement video, bool fullscreen, bool active, double fraction = 0)
    {
        if (video.ActualWidth < 360 || video.ActualHeight < 225) { Hide(); return; }
        Showing = true;
        double width = _next ? 326 : 304;
        if (Width != width) Width = width;
        if (_next)
        {
            double fill = Math.Round((width - 28) * Math.Clamp(fraction, 0, 1));
            if (Fill.Width != fill) Fill.Width = fill;
        }
        var inset = video.ActualWidth >= 950 ? 24 : 14;
        var x = _next ? video.ActualWidth - width - inset : inset;
        // 片尾预告靠右上，撤销靠左下。全屏另外让出上、下两条浮动控制栏。
        var y = _next ? Math.Max(inset + (fullscreen ? 56 : 0), video.ActualHeight * .14) :
            Math.Max(inset, video.ActualHeight - Math.Max(60 + (fullscreen ? 95 : 0), video.ActualHeight * .16) - 55);
        if (_popup.HorizontalOffset != x) _popup.HorizontalOffset = x;
        if (_popup.VerticalOffset != y) _popup.VerticalOffset = y;
        bool open = active && video.IsVisible && OnScreen(video, x, y) &&
            OnScreen(video, x + width - 1, y + (_next ? 130 : 54));
        if (_popup.IsOpen != open) _popup.IsOpen = open;
    }

    internal void Hide()
    {
        Showing = false;
        if (_popup.IsOpen) _popup.IsOpen = false;
    }
}
