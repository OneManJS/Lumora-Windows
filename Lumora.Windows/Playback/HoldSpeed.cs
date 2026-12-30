using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace Lumora.Windows.Playback;

internal partial class PlayerView
{
    private readonly DispatcherTimer _holdTime = new() { Interval = TimeSpan.FromMilliseconds(380) };
    private bool _pressingRate, _longPress, _keyboardHold;
    private double? _priorSpeed;
    private (double Value, long Until)? _requestedSpeed;

    internal bool SpeedKey(Key key, ModifierKeys modifiers)
    {
        if (key == Key.Back && modifiers == ModifierKeys.None) { SetSpeed(1); return true; }
        if (key is not (Key.OemOpenBrackets or Key.OemCloseBrackets) ||
            modifiers is not (ModifierKeys.None or ModifierKeys.Shift)) return false;
        StepSpeed((key == Key.OemOpenBrackets ? -1 : 1) * (modifiers == ModifierKeys.Shift ? SpeedPad.Step : .25));
        return true;
    }

    private void BindHoldSpeed()
    {
        Loaded += (_, _) =>
        {
            if (Window.GetWindow(this) is { } host) host.Deactivated += StopHolding;
        };
        Unloaded += (_, _) =>
        {
            if (Window.GetWindow(this) is { } host) host.Deactivated -= StopHolding;
            ReleaseSpeed();
        };
        LostKeyboardFocus += (_, _) => { if (_keyboardHold) ReleaseSpeed(); };
        PreviewKeyUp += (_, e) =>
        {
            if (e.Key != Key.L || !_keyboardHold) return;
            ReleaseSpeed();
            e.Handled = true;
        };
        _holdTime.Tick += (_, _) =>
        {
            _holdTime.Stop();
            if (_picturePress != null) { HoldPicture(); return; }
            if (!_pressingRate || !Rate.IsMouseCaptured) return;
            _longPress = true;
            HoldSpeed(false);
        };
        // 短按保留倍速菜单。自行捕获鼠标，长按松开或切出窗口时都不再触发单击。
        Rate.PreviewMouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            if (!_ready || _stopping || _switching || _keyboardHold) return;
            Focus();
            _longPress = false;
            _pressingRate = Rate.CaptureMouse();
            if (_pressingRate) _holdTime.Start();
        };
        Rate.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (!_pressingRate) return;
            e.Handled = true;
            bool open = !_longPress && Rate.IsMouseOver;
            ReleaseSpeed();
            if (open) Speed(Rate, e);
        };
        Rate.LostMouseCapture += (_, _) => { if (_pressingRate) ReleaseSpeed(); };
    }

    private void StopHolding(object? sender, EventArgs e)
    {
        HideNotices();
        _singleClick.Stop();
        CancelDrag();
        ReleaseSpeed();
    }

    // 变速指令异步执行。松手后立即换源、切集或创建房间也应沿用原来的速度。
    private double NormalSpeed(MpvEngine engine)
    {
        if (_priorSpeed.HasValue) return _priorSpeed.Value;
        var actual = engine.Number("speed", _last?.Rate ?? 1);
        if (_requestedSpeed is { } pending && pending.Until > Environment.TickCount64 &&
            Math.Abs(actual - pending.Value) > .001) return pending.Value;
        _requestedSpeed = null;
        return actual;
    }

    private void SetNormalSpeed(double value)
    {
        _requestedSpeed = (value, Environment.TickCount64 + 800);
        Engine?.SetNumber("speed", value);
    }

    private void HoldSpeed(bool keyboard)
    {
        if (_stopping || _switching || !_ready || Engine is not { } engine || _priorSpeed != null ||
            keyboard && (_pressingRate || _picturePress != null)) return;
        if (Room != null || _openingRoom) { ShowAction("一起看时不临时加速"); return; }
        if (Output.Passthrough || Bitstream) { ShowAction("临时加速需要先切换至 PCM"); return; }
        if (_pauseTarget ?? engine.Get("pause") == "yes") { ShowAction("继续播放后可按住加速"); return; }
        double rate = _defaults?.HoldRate ?? 2;
        double normal = NormalSpeed(engine);
        if (normal >= rate) { ShowAction("当前倍速已达到临时倍速"); return; }
        _priorSpeed = normal;
        _keyboardHold = keyboard;
        engine.SetNumber("speed", rate);
        if (_picturePress == null) ShowAction($"临时加速   {rate:0.0#}×", ActionGlyph.Speed);
    }

    private void ReleaseSpeed()
    {
        ClearPicturePress();
        _holdTime.Stop();
        _keyboardHold = _pressingRate = false;
        if (Rate.IsMouseCaptured) Rate.ReleaseMouseCapture();
        if (_priorSpeed is not double speed) return;
        _priorSpeed = null;
        if (!_stopping && Engine != null)
        {
            SetNormalSpeed(speed);
            if (_ready && !_switching && !_failed) ShowAction($"恢复   {speed:0.0#}×", ActionGlyph.Speed);
        }
    }
}
