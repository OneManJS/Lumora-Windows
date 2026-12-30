using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;

namespace Lumora.Windows.Playback;

internal partial class PlayerView
{
    private sealed record DesktopFrame(Rect Bounds, WindowState State, WindowChrome? Chrome, bool Pinned,
        double MinWidth, double MinHeight, ResizeMode Resize, bool FullScreen);
    private DesktopFrame? _regular;
    private Rect? _desktopBounds;
    private bool _desktopPinned = true;
    internal bool IsFloating => _regular != null;
    internal bool IsDocked => IsMini && !IsFloating;

    private void FloatPlayer(object sender, RoutedEventArgs e) => SetFloating(!IsFloating);

    internal void SetFloating(bool enabled, bool restoreScreen = true)
    {
        if (enabled == IsFloating || Window.GetWindow(this) is not { } host ||
            enabled && (!_ready || _stopping || _switching || host.WindowState == WindowState.Minimized)) return;
        DismissMenu();
        HideNotices();
        CancelDrag();
        ReleaseSpeed();
        _singleClick.Stop();
        if (MiniTitle.IsMouseCaptured) MiniTitle.ReleaseMouseCapture();
        if (enabled)
        {
            bool full = _fullscreen;
            if (full) FullScreen(this, new RoutedEventArgs());
            if (IsDocked) SetMini(false);
            if (SidePanel.IsVisible) HideSidePanel(this, new RoutedEventArgs());
            var state = host.WindowState;
            var work = MaximizedFrame.WorkArea(host);
            var bounds = state == WindowState.Normal ? WindowRect(host) : host.RestoreBounds;
            _regular = new DesktopFrame(bounds, state, WindowChrome.GetWindowChrome(host), host.Topmost,
                host.MinWidth, host.MinHeight, host.ResizeMode, full);
            IsMini = true;
            ApplyWindowBars();
            Controls.Visibility = PlayerBar.Visibility = Visibility.Collapsed;
            // 保留当前 Window、视频子句柄和原有解码内核，避免跨窗口重挂 HwndHost 导致黑屏。
            host.WindowState = WindowState.Normal;
            host.MinWidth = 348;
            host.MinHeight = 215;
            host.ResizeMode = ResizeMode.CanResize;
            WindowChrome.SetWindowChrome(host, new WindowChrome
            {
                CaptionHeight = 0, ResizeBorderThickness = new Thickness(5),
                GlassFrameThickness = new Thickness(0), CornerRadius = new CornerRadius(0), UseAeroCaptionButtons = false
            });
            ApplyBounds(host, FloatBounds(work ?? bounds, _desktopBounds));
            host.Topmost = _desktopPinned;
            MiniDock.Visibility = MiniPin.Visibility = Visibility.Visible;
            MiniSwap.Visibility = Visibility.Collapsed;
            MiniPlay.IsEnabled = !RoomLocked && _ready;
            MiniRestore.ToolTip = "还原播放器（Esc）";
            UpdatePin();
        }
        else if (_regular is { } saved)
        {
            bool minimized = host.WindowState == WindowState.Minimized;
            if (host.WindowState == WindowState.Normal) _desktopBounds = WindowRect(host);
            _regular = null;
            IsMini = false;
            MiniDock.Visibility = MiniPin.Visibility = Visibility.Collapsed;
            MiniSwap.Visibility = Visibility.Visible;
            Controls.Visibility = PlayerBar.Visibility = Visibility.Visible;
            host.Topmost = saved.Pinned;
            if (!minimized) host.WindowState = WindowState.Normal;
            host.MinWidth = saved.MinWidth;
            host.MinHeight = saved.MinHeight;
            host.ResizeMode = saved.Resize;
            WindowChrome.SetWindowChrome(host, saved.Chrome);
            ApplyBounds(host, saved.Bounds);
            if (!minimized) host.WindowState = saved.State;
            AdaptPlayer();
            if (restoreScreen && !minimized && saved.FullScreen && !_stopping && !_failed)
                FullScreen(this, new RoutedEventArgs());
            else ApplyWindowBars();
        }
        if (host is MainWindow main) main.RefreshWindowFrame();
        if (!_stopping) Focus();
    }

    private static Rect WindowRect(Window host) => new(host.Left, host.Top, host.ActualWidth, host.ActualHeight);

    private static void ApplyBounds(Window host, Rect bounds)
    {
        if (bounds.IsEmpty) return;
        host.Left = bounds.Left;
        host.Top = bounds.Top;
        host.Width = bounds.Width;
        host.Height = bounds.Height;
    }

    internal static Rect FloatBounds(Rect work, Rect? previous)
    {
        const double margin = 22;
        // 只记住本次播放期间的窗口位置。显示器已变化时在当前屏幕内重新停靠。
        if (previous is { } last && work.Contains(last)) return last;
        var width = Math.Round(Math.Clamp(work.Width * .29, 380, 544));
        var height = Math.Round(width * 9 / 16) + 52;
        return new Rect(work.Right - width - margin, work.Bottom - height - margin, width, height);
    }

    private void PinFloating(object sender, RoutedEventArgs e)
    {
        if (IsFloating && Window.GetWindow(this) is { } host)
        {
            _desktopPinned = !host.Topmost;
            host.Topmost = _desktopPinned;
            UpdatePin();
        }
    }

    private void UpdatePin()
    {
        MiniPin.Content = _desktopPinned ? "\uE77A" : "\uE718";
        MiniPin.Foreground = _desktopPinned ? (Brush)FindResource("Accent") : Brushes.White;
        MiniPin.ToolTip = _desktopPinned ? "取消桌面置顶" : "桌面置顶";
    }

    private void SeekMini(object sender, MouseButtonEventArgs e)
    {
        if (!IsMini || _switching || RoomLocked || !Timeline.IsEnabled || MiniRail.ActualWidth < 1) return;
        e.Handled = true;
        Seek(Math.Clamp(e.GetPosition(MiniRail).X / MiniRail.ActualWidth, 0, 1) * Timeline.Maximum);
    }

    private void MoveDesktop()
    {
        if (!IsFloating || Window.GetWindow(this) is not { } host || Mouse.LeftButton != MouseButtonState.Pressed) return;
        try { host.DragMove(); }
        catch (InvalidOperationException) { /* 窗口移动前鼠标已松开。 */ }
    }
}
