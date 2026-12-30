using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;

namespace Lumora.Windows.Playback;

internal enum MinimizeAction { Continue, Pause, PauseAndResume }
internal enum WheelAction { Volume, Seek, Ignore }
internal enum PictureInput { HoldAndDrag, HoldOnly, ClickOnly }

internal sealed record InputProfile(int Jump = 10, int LongJump = 60, int VolumeStep = 5,
    WheelAction Wheel = WheelAction.Volume, MinimizeAction Minimize = MinimizeAction.Continue, bool MediaKeys = true,
    PictureInput Picture = PictureInput.HoldAndDrag, bool Taskbar = true, bool AutoHideBars = false)
{
    internal static readonly int[] SmallSteps = [3, 5, 10, 15, 20, 30];
    internal static readonly int[] LargeSteps = [30, 60, 90, 120, 300];
    internal static readonly int[] VolumeSteps = [1, 2, 5, 10];
    internal InputProfile Checked() => this with
    {
        Jump = SmallSteps.Contains(Jump) ? Jump : 10,
        LongJump = LargeSteps.Contains(LongJump) ? LongJump : 60,
        VolumeStep = VolumeSteps.Contains(VolumeStep) ? VolumeStep : 5,
        Wheel = Enum.IsDefined(Wheel) ? Wheel : WheelAction.Volume,
        Minimize = Enum.IsDefined(Minimize) ? Minimize : MinimizeAction.Continue,
        Picture = Enum.IsDefined(Picture) ? Picture : PictureInput.HoldAndDrag
    };

    internal string WheelText => Wheel switch
    {
        WheelAction.Volume => $"滚轮调整音量，每格 {VolumeStep}%。",
        WheelAction.Seek => $"滚轮调整进度，每格 {Jump} 秒。",
        _ => "已停用画面滚轮。"
    };

    internal string PictureText => Picture switch
    {
        PictureInput.HoldAndDrag => "按住画面加速。左右拖动定位，上下拖动调音量。松手生效，Esc 取消。",
        PictureInput.HoldOnly => "按住画面加速，松手还原。",
        _ => ""
    };
}

internal partial class PlayerView
{
    private InputProfile _input = new();
    private Window? _inputWindow;
    private HwndSource? _inputSource;
    private bool _minimizedPlayback;
    private int _wheelDelta;
    private int _lastMediaCommand;
    private long _lastMediaAt;
    private bool _lastMediaWasMessage;

    private void ApplyInput(InputProfile profile)
    {
        _input = profile.Checked();
        BackTen.Content = AheadTen.Content = _input.Jump.ToString();
        var back = $"后退 {_input.Jump} 秒";
        var ahead = $"前进 {_input.Jump} 秒";
        BackTen.ToolTip = back + "（←）";
        AheadTen.ToolTip = ahead + "（→）";
        AutomationProperties.SetName(BackTen, back);
        AutomationProperties.SetName(AheadTen, ahead);
    }

    private void BindDesktopInput()
    {
        if (_inputWindow != null || Window.GetWindow(this) is not { } host) return;
        _inputWindow = host;
        host.StateChanged += HandleWindowChange;
        host.LocationChanged += MoveNotices;
        host.LocationChanged += DeferWindowBars;
        host.Activated += CheckWindowBars;
        _inputSource = PresentationSource.FromVisual(host) as HwndSource;
        _inputSource?.AddHook(MediaMessage);
        if (_input.Taskbar) _taskbar = new TaskbarPlayback(host, this);
    }

    private void UnbindDesktopInput()
    {
        _taskbar?.Detach();
        _taskbar = null;
        if (_inputWindow != null) _inputWindow.StateChanged -= HandleWindowChange;
        if (_inputWindow != null) _inputWindow.LocationChanged -= MoveNotices;
        if (_inputWindow != null) _inputWindow.LocationChanged -= DeferWindowBars;
        if (_inputWindow != null) _inputWindow.Activated -= CheckWindowBars;
        if (_inputSource is { IsDisposed: false }) _inputSource.RemoveHook(MediaMessage);
        _inputWindow = null;
        _inputSource = null;
        _minimizedPlayback = false;
    }

    private bool PauseWhenHidden => Room == null && !_openingRoom && _input.Minimize != MinimizeAction.Continue &&
        _inputWindow?.WindowState == WindowState.Minimized;

    private void HandleWindowChange(object? sender, EventArgs e)
    {
        if (_inputWindow?.WindowState == WindowState.Minimized)
        {
            StopHolding(sender, e);
            HideBufferHint();
            ClearAction();
            SeekHint.IsOpen = false;
            CancelPreview();
        }
        if (_stopping || _switching || !_ready || Engine is not { } mpv || Room != null || _openingRoom) return;
        bool paused = _pauseTarget ?? mpv.Get("pause") == "yes";
        if (PauseWhenHidden)
        {
            _singleClick.Stop();
            if (paused || _minimizedPlayback) return;
            ReleaseSpeed();
            if (SetPaused(mpv, true)) _minimizedPlayback = true;
        }
        else if (_minimizedPlayback)
        {
            _minimizedPlayback = false;
            // 窗口还原可能先于下一次轮询。只撤销本窗口触发的暂停，定时到点和手动暂停优先。
            CheckSleepTimer(mpv);
            if (paused && _input.Minimize == MinimizeAction.PauseAndResume && !_pausedByTimer)
                SetPaused(mpv, false);
        }
    }

    private bool SetPaused(MpvEngine mpv, bool pause)
    {
        if (!mpv.Command("set", "pause", pause ? "yes" : "no")) return false;
        _pauseTarget = pause;
        if (!pause) CancelHeavyPreview();
        _pauseUntil = Environment.TickCount64 + 420;
        Listen(mpv);
        UpdatePauseIcon(pause);
        return true;
    }

    internal bool SeekKey(Key key, ModifierKeys modifiers)
    {
        if (key is Key.Left or Key.Right)
        {
            var step = modifiers switch
            {
                ModifierKeys.Control => 1,
                ModifierKeys.Shift => _input.LongJump,
                _ => _input.Jump
            };
            Seek(key == Key.Left ? -step : step, true);
            return true;
        }
        if (modifiers != ModifierKeys.None) return false;
        int number = key switch
        {
            >= Key.D0 and <= Key.D9 => key - Key.D0,
            >= Key.NumPad0 and <= Key.NumPad9 => key - Key.NumPad0,
            _ => -1
        };
        if (number < 0 || !_ready || !Timeline.IsEnabled || RoomLocked) return false;
        Seek(Timeline.Maximum * number / 10);
        return true;
    }

    // 仅处理操作系统定向送到当前播放窗口的 WM_APPCOMMAND，不注册系统全局热键或接管系统音量。
    internal nint MediaMessage(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == MpvEngine.EventMessage)
        {
            handled = true;
            OnPlaybackSignal();
            return 0;
        }
        if (msg != 0x0319 || handled || !Transport((int)((lParam.ToInt64() >> 16) & 0xfff), true)) return 0;
        handled = true;
        return 1;
    }

    private bool Transport(int command, bool message = false)
    {
        if (!_input.MediaKeys || _stopping || !_ready || _switching || Engine is not { } mpv ||
            Keyboard.FocusedElement is TextBoxBase || command is not (11 or 12 or 13 or 14 or 46 or 47)) return false;
        if (ControlsLocked) { RemindUnlock(); return true; }
        // 一些驱动将同一次按键既发给 WPF 又发给窗口。仅合并来自不同通道的一对指令。
        long now = Environment.TickCount64;
        if (_lastMediaCommand == command && _lastMediaWasMessage != message && now - _lastMediaAt < 100)
        {
            _lastMediaCommand = 0;
            return true;
        }
        _lastMediaCommand = command;
        _lastMediaWasMessage = message;
        _lastMediaAt = now;
        if (command == 13) { Close(); return true; }
        if (RoomLocked) { ShowAction("进度由房主控制"); return true; }
        if (command is 11 or 12)
        {
            int delta = command == 11 ? 1 : -1;
            if (CanMove(delta)) RequestEpisode(delta);
            else ShowAction(delta == 1 ? "已是最后一项" : "已是第一项");
            return true;
        }
        bool paused = _pauseTarget ?? mpv.Get("pause") == "yes";
        _minimizedPlayback = false;
        if (command == 14 || command == 46 && paused || command == 47 && !paused)
            PlayPause(this, new RoutedEventArgs());
        return true;
    }

    private bool MediaKey(Key key) => key switch
    {
        Key.MediaNextTrack => Transport(11), Key.MediaPreviousTrack => Transport(12),
        Key.MediaStop => Transport(13), Key.MediaPlayPause => Transport(14), _ => false
    };

    private void WheelInput(object sender, MouseWheelEventArgs e)
    {
        if (ControlsLocked) { e.Handled = true; RemindUnlock(); return; }
        if (!_ready || _stopping || _switching || _input.Wheel == WheelAction.Ignore ||
            _input.Wheel == WheelAction.Volume && !Volume.IsEnabled) return;
        e.Handled = true;
        // 精密触控板可能把一格拆成多个小事件，累积到标准刻度后再操作。
        const int tick = 120;
        _wheelDelta += Math.Clamp(e.Delta, -10 * tick, 10 * tick);
        int steps = _wheelDelta / tick;
        _wheelDelta %= tick;
        if (steps == 0) return;
        if (_input.Wheel == WheelAction.Seek) Seek(steps * _input.Jump, true);
        else Volume.Value = Math.Clamp(Volume.Value + steps * _input.VolumeStep, 0, 100);
    }
}
