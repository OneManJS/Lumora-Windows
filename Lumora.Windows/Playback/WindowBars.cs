using System.Windows;
using System.Windows.Input;

namespace Lumora.Windows.Playback;

internal partial class PlayerView
{
    private long _windowBarsDue;
    internal bool OverlayBars => _top != null;
    internal bool AutoHideWindowBars => _input.AutoHideBars;
    internal bool BarsOpen => _top?.IsOpen == true || _bottom?.IsOpen == true;

    private void SetWindowBars(bool enabled)
    {
        if (!_ready || _stopping || _switching || ControlsLocked || _input.AutoHideBars == enabled) return;
        StopHolding(this, EventArgs.Empty);
        DismissMenu();
        _input = _input with { AutoHideBars = enabled };
        ApplyWindowBars();
        var tip = enabled ? "自动隐藏控制栏   ·   按 W 还原" : "控制栏常驻";
        ShowAction((_fullscreen || IsMini ? "返回窗口后" : "") + tip);
    }

    private void CheckWindowBars(object? sender, EventArgs e)
    {
        if (!_fullscreen && _input.AutoHideBars) ApplyWindowBars();
    }

    private void DeferWindowBars(object? sender, EventArgs e)
    {
        if (_fullscreen || !_input.AutoHideBars || IsMini || _stopping || !_ready) return;
        // 拖动和缩放过程中 Popup 不会自动跟随宿主。先收起，位置稳定后只重排一次。
        _windowBarsDue = Environment.TickCount64 + 125;
        if (BarsOpen) HideOverlays(this, EventArgs.Empty);
    }

    private void ApplyWindowBars()
    {
        _windowBarsDue = 0;
        if (_fullscreen || _inputWindow is not { } host) return;
        if (!_input.AutoHideBars || !_ready || _failed || _stopping || IsMini ||
            host.WindowState != WindowState.Minimized && MaximizedFrame.Placement(host) == DisplayPlacement.Partial)
        {
            // 横跨显示器或部分移出屏幕时，改用原来固定在窗口里的控件，避免独立浮层被夹到其他位置。
            if (OverlayBars) ExitOverlay(host);
            return;
        }
        if (!OverlayBars) EnterOverlay(host);
        else ShowOverlays(this, EventArgs.Empty);
    }

    private void DragPlayerCaption(object sender, MouseButtonEventArgs e)
    {
        if (_fullscreen || !OverlayBars || Window.GetWindow(this) is not { } host ||
            e.LeftButton != MouseButtonState.Pressed) return;
        e.Handled = true;
        if (e.ClickCount == 2) { MaximizePlayer(sender, e); return; }
        try { host.DragMove(); }
        catch (InvalidOperationException) { /* 鼠标已先松开。 */ }
    }
}
