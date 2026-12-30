using System.Windows;
using System.Windows.Input;

namespace Lumora.Windows.Playback;

internal partial class PlayerView
{
    private long _unlockUntil;
    internal bool ControlsLocked { get; private set; }

    private void LockScreen(object sender, RoutedEventArgs e)
    {
        if (ControlsLocked || !_fullscreen || !_ready || _stopping || _failed || _switching ||
            _openingRoom || !Controls.IsEnabled || Engine == null) return;
        StopHolding(this, EventArgs.Empty);
        CancelPreview();
        DismissMenu();
        if (SidePanel.IsVisible) HideSidePanel(this, e);
        _wheelDelta = 0;
        _barsOn = false;
        ControlsLocked = true;
        _taskbar?.DisableActions();
        HideOverlays(this, EventArgs.Empty);
        Focus();
        RemindUnlock();
    }

    private void EndScreenLock()
    {
        ControlsLocked = false;
        UnlockPrompt.IsOpen = false;
        _unlockUntil = 0;
        Cursor = null;
    }

    private void UnlockScreen(object sender, RoutedEventArgs e)
    {
        if (!ControlsLocked) return;
        EndScreenLock();
        ShowOverlays(this, EventArgs.Empty);
        Focus();
    }

    internal bool ScreenLockKey(Key key, ModifierKeys modifiers, bool repeated = false)
    {
        // 只管播放器自身，Alt+F4 等系统组合键仍交给 Windows。
        if (key == Key.System) return false;
        bool toggle = key == Key.L && modifiers == ModifierKeys.Control;
        if (!ControlsLocked)
        {
            if (!toggle || !_fullscreen || Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase)
                return false;
            if (!repeated) LockScreen(this, new RoutedEventArgs());
            return true;
        }
        if (!repeated && (toggle || key == Key.Escape && modifiers == ModifierKeys.None))
            UnlockScreen(this, new RoutedEventArgs());
        else RemindUnlock();
        return true;
    }

    private void RemindUnlock()
    {
        _unlockUntil = Environment.TickCount64 + 2300;
        if (!UnlockPrompt.IsOpen) ArrangeUnlock();
    }

    private void ArrangeUnlock()
    {
        if (!ControlsLocked || _stopping || !VideoArea.IsVisible || VideoArea.ActualWidth < 260 ||
            VideoArea.ActualHeight < 200 || _inputWindow == null || _inputWindow.WindowState == WindowState.Minimized)
        {
            UnlockPrompt.IsOpen = false;
            Cursor = null;
            return;
        }
        bool visible = Environment.TickCount64 < _unlockUntil;
        Cursor = visible || !_inputWindow.IsActive ? null : Cursors.None;
        if (!visible) { UnlockPrompt.IsOpen = false; return; }
        UnlockButton.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double x = Math.Clamp(VideoArea.ActualWidth * .035, 20, 60);
        double y = Math.Max(0, (VideoArea.ActualHeight - UnlockButton.DesiredSize.Height) / 2);
        UnlockPrompt.HorizontalOffset = x;
        UnlockPrompt.VerticalOffset = y;
        UnlockPrompt.IsOpen = _inputWindow.IsActive && PlaybackNotice.OnScreen(VideoArea, x, y) &&
            PlaybackNotice.OnScreen(VideoArea, x + UnlockButton.DesiredSize.Width, y + UnlockButton.DesiredSize.Height);
    }
}
