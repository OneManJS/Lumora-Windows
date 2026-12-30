using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace Lumora.Windows.Playback;

internal partial class PlayerView
{
    private Popup? _top, _bottom;
    private bool _barsOn;
    private double BarInset => OverlayBars && !_fullscreen && _inputWindow?.WindowState == WindowState.Normal ? 6 : 0;
    private double BarWidth => Math.Max(0, ActualWidth - 2 * BarInset);

    private Popup BuildBar(FrameworkElement content)
    {
        // 原生视频 HWND 始终在 WPF 普通控件上方。独立浮层承载同一组按钮，显隐不改变画面尺寸。
        var border = new Border { Child = content, UseLayoutRounding = true };
        TextElement.SetFontFamily(border, FontFamily);
        TextElement.SetFontSize(border, FontSize);
        TextElement.SetForeground(border, Brushes.White);
        return new Popup
        {
            PlacementTarget = this,
            Placement = PlacementMode.Relative,
            AllowsTransparency = true,
            StaysOpen = true,
            Child = border,
            Focusable = false
        };
    }

    private void EnterOverlay(Window host)
    {
        _windowBarsDue = 0;
        LockButton.Visibility = _fullscreen ? Visibility.Visible : Visibility.Collapsed;
        if (OverlayBars) { AdaptPlayer(); ShowOverlays(this, EventArgs.Empty); return; }
        PlayerBar.MouseLeftButtonDown += DragPlayerCaption;
        Stage.Children.Remove(PlayerBar);
        Stage.Children.Remove(Controls);
        PlayerBar.Background = (Brush)FindResource("PlayerTopFade");
        Controls.Background = (Brush)FindResource("PlayerBottomFade");
        _top = BuildBar(PlayerBar);
        _bottom = BuildBar(Controls);
        _barsOn = true;
        Controls.Visibility = PlayerBar.Visibility = Visibility.Visible;
        AdaptPlayer();
        host.Deactivated += HideOverlays;
        host.Activated += ShowOverlays;
        host.StateChanged += ArrangeOverlays;
        host.LocationChanged += ArrangeOverlays;
        SizeChanged += ArrangeOverlays;
        ArrangeOverlays(this, EventArgs.Empty);
        if (host.IsActive) Focus();
    }

    private void ExitOverlay(Window host)
    {
        EndScreenLock();
        LockButton.Visibility = Visibility.Collapsed;
        if (_top == null || _bottom == null) return;
        PlayerBar.MouseLeftButtonDown -= DragPlayerCaption;
        host.Deactivated -= HideOverlays;
        host.Activated -= ShowOverlays;
        host.StateChanged -= ArrangeOverlays;
        host.LocationChanged -= ArrangeOverlays;
        SizeChanged -= ArrangeOverlays;
        HideOverlays(this, EventArgs.Empty);
        ((Border)_top.Child).Child = null;
        ((Border)_bottom.Child).Child = null;
        _top.Child = _bottom.Child = null;
        _top = _bottom = null;
        SidePanel.Margin = default;
        PlayerBar.Background = (Brush)FindResource("Canvas");
        Controls.Background = (Brush)FindResource("PlayerBase");
        Stage.Children.Insert(0, PlayerBar);
        Stage.Children.Insert(1, Controls);
        if (!_stopping) AdaptPlayer();
        if (host.IsActive && !_stopping) Focus();
    }

    private void HideOverlays(object? sender, EventArgs e)
    {
        UnlockPrompt.IsOpen = false;
        SeekHint.IsOpen = false;
        if (_top != null) _top.IsOpen = false;
        if (_bottom != null) _bottom.IsOpen = false;
        ReserveBarSpace(0, 0);
        Cursor = null;
    }

    private void ShowOverlays(object? sender, EventArgs e)
    {
        if (ControlsLocked) { RemindUnlock(); return; }
        _barsOn = true;
        Cursor = null;
        _lastMove = Environment.TickCount64;
        ArrangeOverlays(sender, e);
    }

    private void ArrangeOverlays(object? sender, EventArgs e)
    {
        if (_top == null || _bottom == null) return;
        if (ControlsLocked) { ArrangeUnlock(); return; }
        if (!_barsOn || _stopping || ActualHeight < 200 || !_fullscreen && _windowBarsDue != 0 ||
            Window.GetWindow(this) is not { IsActive: true, WindowState: not WindowState.Minimized } host ||
            !CanShowOverlays(MaximizedFrame.Placement(host), _fullscreen))
        {
            HideOverlays(sender, e);
            return;
        }
        // 普通窗口四周保留原有的拖动缩放热区。
        double edge = BarInset;
        double width = BarWidth;
        _top.HorizontalOffset = _bottom.HorizontalOffset = edge;
        _top.VerticalOffset = edge;
        _top.Width = _bottom.Width = width;
        _top.Child.Measure(new Size(width, double.PositiveInfinity));
        _bottom.Child.Measure(new Size(width, double.PositiveInfinity));
        SidePanel.Margin = new Thickness(0, edge + _top.Child.DesiredSize.Height, 0, edge + _bottom.Child.DesiredSize.Height);
        _bottom.VerticalOffset = Math.Max(0, ActualHeight - edge - _bottom.Child.DesiredSize.Height);
        _top.IsOpen = _bottom.IsOpen = true;
        ReserveBarSpace(SidePanel.Margin.Top, SidePanel.Margin.Bottom);
    }

    internal static bool CanShowOverlays(DisplayPlacement placement, bool fullScreen) =>
        placement == DisplayPlacement.Inside || fullScreen && placement == DisplayPlacement.Partial;

    // 手动跳过入口可能持续数分钟。自动倒计时需要保留取消按钮，普通标记仍按空闲时间收起。
    internal bool KeepControls(bool paused) => paused || _dragging || _openMenu != null ||
        Controls.IsMouseOver || PlayerBar.IsMouseOver || _skipTimer.Pending ||
        StopAuto.Visibility == Visibility.Visible || SidePanel.IsVisible;

    private void UpdateControls(bool paused)
    {
        if (Window.GetWindow(this) is not { IsActive: true, WindowState: not WindowState.Minimized }) return;
        var point = Mouse.GetPosition(this);
        bool inside = point.X >= 0 && point.X < ActualWidth && point.Y >= 0 && point.Y < ActualHeight;
        if (ControlsLocked)
        {
            if (inside && point != _mouse || UnlockButton.IsMouseOver) RemindUnlock();
            else if (Environment.TickCount64 >= _unlockUntil && Cursor != Cursors.None) ArrangeUnlock();
            _mouse = point;
            return;
        }
        if (KeepControls(paused) || inside && (point != _mouse || point.Y <= 60 || point.Y > ActualHeight - 100))
            _lastMove = Environment.TickCount64;
        _mouse = point;
        bool visible = Environment.TickCount64 - _lastMove < 2400;
        if (visible == _barsOn) return;
        _barsOn = visible;
        ArrangeOverlays(this, EventArgs.Empty);
        Cursor = visible ? null : Cursors.None;
    }
}
