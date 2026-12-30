using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Controls;

namespace Lumora.Windows.Playback;

internal partial class PlayerView
{
    private bool _dockLeft;
    internal bool IsMini { get; private set; }
    internal event Action<bool>? MiniChanged;
    private long _bufferedAt;
    private Point? _dockLocation;
    private Vector _grabOffset;

    internal void AllowMini()
    {
        MiniButton.Visibility = Visibility.Visible;
    }

    private void ToggleMini(object sender, RoutedEventArgs e)
    {
        if (!IsMini && MiniButton.Visibility != Visibility.Visible) SetFloating(true);
        else SetMini(!IsMini);
    }

    internal void SetMini(bool mini)
    {
        if (IsFloating && !mini) { SetFloating(false); return; }
        if (mini == IsMini || _stopping || (mini && MiniButton.Visibility != Visibility.Visible)) return;
        DismissMenu();
        HideNotices();
        if (_fullscreen) FullScreen(this, new RoutedEventArgs());
        CancelDrag();
        _singleClick.Stop();
        if (SidePanel.IsVisible) HideSidePanel(this, new RoutedEventArgs());
        IsMini = mini;
        ApplyWindowBars();
        Controls.Visibility = PlayerBar.Visibility = mini ? Visibility.Collapsed : Visibility.Visible;
        MiniDock.Visibility = mini ? Visibility.Visible : Visibility.Collapsed;
        MiniPlay.IsEnabled = !RoomLocked && _ready;
        if (!mini && MiniTitle.IsMouseCaptured) MiniTitle.ReleaseMouseCapture();
        AdaptMini();
        MiniChanged?.Invoke(mini);
        Focus();
    }

    internal void AdaptMini()
    {
        if (IsFloating) return;
        if (IsMini && Window.GetWindow(this) is { } host)
        {
            Width = Math.Clamp(host.ActualWidth * .32, 335, 480);
            Height = Math.Round(Width * 9 / 16 + MiniDock.Height);
            if (_dockLocation is Point ratio)
            {
                HorizontalAlignment = HorizontalAlignment.Left;
                VerticalAlignment = VerticalAlignment.Top;
                Margin = new Thickness(Math.Round((host.ActualWidth - Width) * ratio.X),
                    Math.Round((host.ActualHeight - Height) * ratio.Y), 0, 0);
                return;
            }
            Margin = new Thickness(114, 0, 23, 23);
            HorizontalAlignment = _dockLeft ? HorizontalAlignment.Left : HorizontalAlignment.Right;
            VerticalAlignment = VerticalAlignment.Bottom;
        }
        else
        {
            Width = Height = double.NaN;
            Margin = default;
            HorizontalAlignment = HorizontalAlignment.Stretch;
            VerticalAlignment = VerticalAlignment.Stretch;
        }
    }

    private void MoveMini(object sender, RoutedEventArgs e)
    {
        _dockLeft = _dockLocation is { X: > .5 } || (_dockLocation == null && !_dockLeft);
        _dockLocation = null;
        AdaptMini();
    }

    private void GrabMini(object sender, MouseButtonEventArgs e)
    {
        if (!IsMini) return;
        if (IsFloating) { e.Handled = true; MoveDesktop(); return; }
        _grabOffset = e.GetPosition(this) - new Point();
        e.Handled = MiniTitle.CaptureMouse();
    }

    private void DragMini(object sender, MouseEventArgs e)
    {
        if (!IsMini || !MiniTitle.IsMouseCaptured || Window.GetWindow(this) is not { } host) return;
        if (e.LeftButton != MouseButtonState.Pressed) { MiniTitle.ReleaseMouseCapture(); return; }
        var p = e.GetPosition(host) - _grabOffset;
        var w = Math.Max(1, host.ActualWidth - Width);
        var h = Math.Max(1, host.ActualHeight - Height);
        _dockLocation = new Point(Math.Clamp(p.X, 0, w) / w, Math.Clamp(p.Y, 0, h) / h);
        AdaptMini();
    }

    private void ReleaseMini(object sender, MouseButtonEventArgs e)
    {
        if (MiniTitle.IsMouseCaptured) MiniTitle.ReleaseMouseCapture();
    }

    private void AdaptPlayer()
    {
        if (IsMini) return;
        double width = BarWidth;
        bool compact = width < 960;
        bool narrow = width < 880;
        FloatButton.Visibility = Visibility.Visible;
        SnapshotButton.Visibility = narrow && Queue.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        double signalWidth = compact ? 86 : width < 1100 ? 152 : 248;
        if (Info.MaxWidth != signalWidth)
        {
            bool showingFiles = IsLocal && FileCount > 1 && Environment.TickCount64 < _noticeUntil && Info.Text == FileNotice;
            Info.MaxWidth = signalWidth;
            if (showingFiles) Info.Text = FileNotice;
            _nextCodecCheck = 0;
        }
        Volume.Width = compact ? 62 : 90;
        var action = Skip.Visibility == Visibility.Visible || StopAuto.Visibility == Visibility.Visible;
        bool tiny = action && width < 1000;
        Volume.Visibility = action && width < 1110 ? Visibility.Collapsed : Visibility.Visible;
        bool stack = action && width < 1330;
        TightStatus.Visibility = stack ? Visibility.Visible : Visibility.Collapsed;
        PlaybackStatus.Visibility = stack ? Visibility.Collapsed : Visibility.Visible;
        StopAuto.Content = tiny ? "\uE711" : "取消连播";
        StopAuto.FontFamily = tiny ? new FontFamily("Segoe MDL2 Assets") : FontFamily;
        // 中央播放区固定居中，两侧各自收紧。显示章节、跳过和连播时也保留时间和静音入口。
        PlayButton.Margin = new Thickness(compact ? 5 : 14, 0, compact ? 5 : 14, 0);
        // 两侧各占剩余宽度的一半。让版本文字、下拉箭头和工具间距依次展开，避免同一断点挤到中央按钮。
        Screen.Width = MiniButton.Width = More.Width = narrow ? 30 : width < 1050 ? 34 : 39;
        int inset = narrow ? 2 : width < 1050 ? 4 : width < 1190 ? 6 : width < 1310 ? 8 : 10;
        AudioButton.Padding = SubtitleButton.Padding = Chapters.Padding = Rate.Padding = new Thickness(inset, 7, inset, 7);
        CommentButton.Padding = Quality.Padding = VersionButton.Padding = new Thickness(inset, 6, inset, 6);
        CommentState.Visibility = width >= 1220 || width >= 1160 && Chapters.Visibility != Visibility.Visible
            ? Visibility.Visible : Visibility.Collapsed;
        ActionDivider.Visibility = width >= 1120 ? Visibility.Visible : Visibility.Collapsed;
        VersionArrow.Visibility = width < 1040 ? Visibility.Collapsed : Visibility.Visible;
        int gap = width < 1050 ? 1 : 5;
        Rate.Margin = new Thickness(gap, 0, gap, 0);
        RefreshQuality();
        TimeLabel.Margin = new Thickness(compact ? 1 : 10, 0, compact ? 2 : 10, 0);
        TimeLabel.FontSize = compact ? 13 : 14;
        DrawMarkers();
    }

    private void DrawMarkers()
    {
        if (TimelineMarks == null) return;
        while (TimelineMarks.Children.Count > 1) TimelineMarks.Children.RemoveAt(TimelineMarks.Children.Count - 1);
        double length = TimelineMarks.ActualWidth;
        if (length < 60 || !Timeline.IsEnabled || Timeline.Maximum <= 1) return;
        foreach (var segment in _segments)
        {
            if (segment.Destination(Timeline.Maximum) == null) continue;
            double end = Math.Min(Timeline.Maximum, segment.To);
            var band = new Border
            {
                Width = Math.Max(2, (end - segment.From) / Timeline.Maximum * length),
                Height = 4, Background = (Brush)FindResource("Accent"), Opacity = .70
            };
            Canvas.SetLeft(band, segment.From / Timeline.Maximum * length);
            TimelineMarks.Children.Add(band);
        }
        double last = -10;
        foreach (var chapter in _chapters)
        {
            double x = chapter.Time / Timeline.Maximum * length;
            if (x < 4 || x - last < 6 || x >= length - 3) continue;
            var mark = new Border { Width = 2, Height = 4, Background = Brushes.Black, Opacity = .75 };
            Canvas.SetLeft(mark, x);
            TimelineMarks.Children.Add(mark);
            last = x;
        }
        DrawLoop(length);
        DrawMoments(length);
    }

    private void ShowBuffered(MpvEngine engine, double position, double duration)
    {
        if (IsMini || _dragging || Environment.TickCount64 < _bufferedAt || TimelineMarks.ActualWidth <= 0) return;
        _bufferedAt = Environment.TickCount64 + 300;
        double cached = engine.Number("demuxer-cache-duration");
        if (duration <= 0 || position < 0 || cached <= .02) { BufferedBar.Width = 0; return; }
        var scale = TimelineMarks.ActualWidth / duration;
        Canvas.SetLeft(BufferedBar, position * scale);
        BufferedBar.Width = Math.Max(0, Math.Min(duration - position, cached) * scale);
    }
}
