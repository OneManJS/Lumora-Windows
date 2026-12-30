using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace Lumora.Windows.Playback;

internal partial class PlayerView
{
    private readonly DispatcherTimer _singleClick = new() { Interval = TimeSpan.FromMilliseconds(210) };
    private long _responsiveUntil, _pauseUntil, _seekUntil;
    private bool? _pauseTarget;
    private double? _seekTarget;
    private readonly SeekCadence _seeks = new();
    private int _lastVolume = -1;
    private int _actionTop = 16;

    private void ConfigureInput()
    {
        BindHoldSpeed();
        RefreshCommentButton();
        PreviewKeyUp += (_, e) =>
        {
            if (_scrub != null && e.Key is Key.LeftCtrl or Key.RightCtrl) MoveScrub(_scrub.Pointer, FineKey);
            if (e.Key is Key.Left or Key.Right) FlushSeek(Environment.TickCount64, released: true);
        };
        _singleClick.Tick += (_, _) =>
        {
            _singleClick.Stop();
            if (!_stopping && !_switching && _ready) PlayPause(this, new RoutedEventArgs());
        };
    }

    private void WakeControls()
    {
        _lastMove = Environment.TickCount64;
        _responsiveUntil = _lastMove + 360;
        _timer.Interval = TimeSpan.FromMilliseconds(20);
        if (OverlayBars && !ControlsLocked)
        {
            if (!_barsOn) ShowOverlays(this, EventArgs.Empty);
            Cursor = null;
        }
    }

    private void PlayPause(object sender, RoutedEventArgs e)
    {
        if (RoomLocked) { ShowAction("进度由房主控制"); return; }
        if (!_ready || _switching || Engine == null) return;
        CancelWaiting();
        ReleaseSpeed();
        var pause = !(_pauseTarget ?? Engine.Get("pause") == "yes");
        if (!SetPaused(Engine, pause)) return;
        _minimizedPlayback = false;
        if (!pause) _pausedByTimer = false;
        ShowAction(pause ? "已暂停" : "继续播放", pause ? ActionGlyph.Pause : ActionGlyph.Play);
    }

    private void UpdatePauseIcon(bool paused)
    {
        var next = paused ? "\uE768" : "\uE769";
        if (Equals(PlayButton.Content, next)) return;
        PlayButton.Content = next;
        if (!RoomLocked) PlayButton.ToolTip = paused ? "继续播放（空格）" : "暂停（空格）";
    }

    private void UpdatePause(bool paused)
    {
        if (_pauseTarget == paused || Environment.TickCount64 >= _pauseUntil) _pauseTarget = null;
        UpdatePauseIcon(_pauseTarget ?? paused);
    }

    private void ToggleMute(object sender, RoutedEventArgs e)
    {
        if (Bitstream) { ShowAction("请使用功放调整音量"); return; }
        if (Engine is not { } mpv) return;
        var muted = mpv.Get("mute") == "yes";
        mpv.Command("set", "mute", muted ? "no" : "yes");
        ShowAction(muted ? $"音量  {Volume.Value:0}%" : "已静音", muted ? ActionGlyph.Volume : ActionGlyph.Mute,
            (int)Math.Round(Volume.Value));
    }

    private void ChangeVolume(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (Engine == null || _stopping) return;
        int volume = (int)Math.Round(e.NewValue);
        if (_lastVolume == volume) return;
        _lastVolume = volume;
        Engine.SetNumber("volume", volume);
        if (volume > 0 && Engine.Get("mute") == "yes") Engine.Command("set", "mute", "no");
        ShowAction($"音量  {volume}%", ActionGlyph.Volume, volume);
    }

    private void StepSpeed(double step)
    {
        if (Engine is { } engine) SetSpeed(SpeedPad.Snap(NormalSpeed(engine) + step));
    }

    private void SetSpeed(double speed)
    {
        if (RoomLocked || Engine == null || !_ready || _stopping || _switching || ControlsLocked) return;
        ReleaseSpeed();
        if (speed != 1) RestorePcm("变速播放已改用 PCM");
        SetNormalSpeed(speed);
        ShowAction($"倍速  {speed:0.0#}×", ActionGlyph.Speed);
    }

    private void VideoMenu(object sender, MouseButtonEventArgs e)
    {
        if (ControlsLocked) { e.Handled = true; RemindUnlock(); return; }
        CancelPicture();
        _singleClick.Stop();
        if (!_ready || Engine == null) return;
        if (IsMini) SetMini(false);
        PlaybackOptions(More, e);
        e.Handled = true;
    }

    private void Rewind(object sender, RoutedEventArgs e) => Seek(-_input.Jump, true);
    private void Forward(object sender, RoutedEventArgs e) => Seek(_input.Jump, true);

    private double PlaybackPosition => _ready && Engine?.Number("time-pos", -1) is double actual && actual >= 0
        ? actual : _last?.Position ?? _start;

    internal void Seek(double seconds, bool relative = false, bool remember = true, bool skip = false)
    {
        if (!_ready || _stopping || _scrub != null || RoomLocked || !Timeline.IsEnabled || Engine == null ||
            !double.IsFinite(seconds) || _switching || SwitchingAngle) return;
        CancelWaiting();
        var start = _seekTarget ?? PlaybackPosition;
        if (SeekCadence.Destination(start, relative ? start + seconds : seconds, Timeline.Maximum) is not double target ||
            _seekTarget == target) return;
        if (_loopB is double end && (target < _loopA || target >= end)) ClearLoop(false);
        _skipTimer.ManualSeek(target, _segments);
        _frameRevision++;
        if (_comments != null) ClearCommentOverlay();
        _seekTarget = target;
        _seekPending = true;
        Flow.Reset(FlowState.Seeking);
        _statsAt = 0;
        long now = Environment.TickCount64;
        if (_seeks.Accept(now, relative) && !DispatchSeek(target, now)) return;
        if (remember) RememberJump(start, target, skip);
        NextNotice?.Hide();
        Timeline.Value = target;
        TimeLabel.Text = $"{Clock(target)}  /  {Clock(Timeline.Maximum)}";
        ShowAction(relative ? $"{(seconds > 0 ? "快进" : "后退")} {Math.Abs(seconds):0} 秒    {Clock(target)}" : Clock(target),
            !relative ? ActionGlyph.Seek : seconds > 0 ? ActionGlyph.Forward : ActionGlyph.Back);
    }

    private bool DispatchSeek(double target, long now)
    {
        _seekUntil = now + 2500;
        if (Engine?.Command("seek", target.ToString("0.###", CultureInfo.InvariantCulture), "absolute+exact") == true)
        {
            Listen(Engine);
            return true;
        }
        _seekPending = false;
        _seekTarget = null;
        _seeks.Clear();
        return false;
    }

    private void FlushSeek(long now, bool released = false)
    {
        if (!_ready || _stopping || _switching || !_seeks.Take(now, released)) return;
        if (RoomLocked || _seekTarget is not double target)
        {
            _seekPending = false;
            _seekTarget = null;
            return;
        }
        DispatchSeek(target, now);
    }

    private void UpdatePosition(double position, double duration, MpvEngine mpv)
    {
        long now = Environment.TickCount64;
        RefreshInterval(mpv, now);
        FlushSeek(now);
        if (!_seeks.Waiting && _seekPending && _seekTarget != null && now >= _seekUntil && mpv.Get("seeking") == "no")
            _seekPending = false;
        if (!_seeks.Waiting && _seekTarget is double target && (now >= _seekUntil ||
            (!_seekPending && mpv.Get("seeking") != "yes" && Math.Abs(position - target) < .6))) _seekTarget = null;
        if (!_dragging && position >= 0) Timeline.Value = _seekTarget ?? position;
        var text = $"{Clock(_dragging ? Timeline.Value : _seekTarget ?? position)}  /  {(duration > 0 ? Clock(duration) : "--:--")}";
        if (TimeLabel.Text != text) TimeLabel.Text = text;
    }
}
