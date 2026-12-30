using System.Globalization;
using System.Windows;
using System.Windows.Input;

namespace Lumora.Windows.Playback;

internal enum PictureMotion { Pressed, Holding, Scrub, Volume, Ignored }

/// <summary>以按下时的画面和进度为基准，锁定首次明确的方向。预览期间不改内核时间或音量。</summary>
internal sealed class PicturePress(Point origin, Size size, double position, double duration, int volume)
{
    internal PictureMotion Motion { get; private set; } = PictureMotion.Pressed;
    internal double Start { get; } = position;
    private readonly int _originalVolume = volume;
    internal double Target { get; private set; } = position;
    internal int Volume { get; private set; } = volume;

    internal void Hold() => Motion = PictureMotion.Holding;

    internal void Move(Point point, bool drag, bool seek, bool sound)
    {
        var delta = point - origin;
        if (Motion == PictureMotion.Pressed)
        {
            double x = Math.Abs(delta.X), y = Math.Abs(delta.Y);
            if (Math.Max(x, y) < 10) return;
            Motion = !drag ? PictureMotion.Ignored : x >= y ?
                seek ? PictureMotion.Scrub : PictureMotion.Ignored :
                sound ? PictureMotion.Volume : PictureMotion.Ignored;
        }
        if (Motion == PictureMotion.Scrub)
        {
            // 短片整幅对应全片，长片最多移动五分钟，避免轻微手抖跨过很长的剧情。
            double seconds = delta.X / Math.Max(1, size.Width) * Math.Min(duration, 300);
            Target = SeekCadence.Destination(Start, Start + seconds, duration) ?? Start;
        }
        else if (Motion == PictureMotion.Volume)
            Volume = (int)Math.Round(Math.Clamp(_originalVolume - delta.Y * 100 / Math.Max(1, size.Height), 0, 100));
    }
}

internal partial class PlayerView
{
    private const string PictureOverlay = "731";
    private PicturePress? _picturePress;
    private string? _pictureHint;
    private long _pictureAt;

    private void VideoClick(object sender, MouseButtonEventArgs e)
    {
        if (_failed || _stopping || _switching) return;
        e.Handled = true;
        Focus();
        BeginPicture(e.GetPosition(VideoArea), e.ClickCount);
    }

    internal void BeginPicture(Point origin, int clicks)
    {
        if (ControlsLocked) { RemindUnlock(); return; }
        _singleClick.Stop();
        CancelPicture();
        if (clicks == 2)
        {
            if (IsMini) SetMini(false);
            else FullScreen(this, new RoutedEventArgs());
            return;
        }
        if (clicks != 1 || !_ready || _stopping || _switching || _keyboardHold || _pressingRate ||
            _dragging || Engine == null || !VideoArea.CaptureMouse()) return;
        _picturePress = new PicturePress(origin, VideoArea.RenderSize, _seekTarget ?? PlaybackPosition,
            Timeline.Maximum, (int)Math.Round(Volume.Value));
        if (!IsMini && _input.Picture != PictureInput.ClickOnly) _holdTime.Start();
    }

    private void PictureMove(object sender, MouseEventArgs e)
    {
        if (_picturePress == null) return;
        if (e.LeftButton != MouseButtonState.Pressed) { CancelPicture(); return; }
        MovePicture(e.GetPosition(VideoArea));
        e.Handled = true;
    }

    private void PictureUp(object sender, MouseButtonEventArgs e)
    {
        if (_picturePress == null) return;
        e.Handled = true;
        EndPicture(e.GetPosition(VideoArea));
    }

    private void PictureLost(object sender, MouseEventArgs e)
    {
        if (!VideoArea.IsMouseCaptured) CancelPicture();
    }

    private void HoldPicture()
    {
        if (_picturePress is not { Motion: PictureMotion.Pressed } press || !VideoArea.IsMouseCaptured) return;
        press.Hold();
        HoldSpeed(false);
        UpdatePictureHint();
    }

    internal void MovePicture(Point point)
    {
        if (_picturePress is not { } press || press.Motion is PictureMotion.Holding or PictureMotion.Ignored) return;
        press.Move(point, !IsMini && _input.Picture == PictureInput.HoldAndDrag,
            Timeline.IsEnabled && !RoomLocked, Volume.IsEnabled && !Bitstream);
        if (press.Motion == PictureMotion.Pressed) return;
        _holdTime.Stop();
        if (IsFloating && press.Motion == PictureMotion.Ignored)
        {
            CancelPicture();
            MoveDesktop();
            return;
        }
        if (press.Motion == PictureMotion.Ignored) return;
        if (press.Motion == PictureMotion.Scrub)
        {
            _dragging = true;
            Timeline.Value = press.Target;
        }
        WakeControls();
        UpdatePictureHint();
    }

    internal void EndPicture(Point point)
    {
        if (_picturePress is not { } press) return;
        MovePicture(point);
        CancelPicture();
        if (!_ready || _switching || _stopping || Engine == null) return;
        switch (press.Motion)
        {
            case PictureMotion.Pressed:
                _singleClick.Start();
                break;
            case PictureMotion.Scrub:
                Seek(press.Target);
                break;
            case PictureMotion.Volume when Volume.IsEnabled && !Bitstream:
                Volume.Value = press.Volume;
                break;
        }
    }

    private void CancelPicture()
    {
        if (_picturePress != null) ReleaseSpeed();
    }

    private void ClearPicturePress()
    {
        if (_picturePress is not { } press) return;
        _picturePress = null;
        if (press.Motion == PictureMotion.Scrub)
        {
            _dragging = false;
            Timeline.Value = _seekTarget ?? PlaybackPosition;
        }
        if (VideoArea.IsMouseCaptured) VideoArea.ReleaseMouseCapture();
        if (_pictureHint == null) return;
        _pictureHint = null;
        _pictureAt = 0;
        Engine?.Command("osd-overlay", PictureOverlay, "none", "");
    }

    private void UpdatePictureHint()
    {
        if (_picturePress is not { } press || Engine is not { } engine || Environment.TickCount64 < _pictureAt) return;
        if (press.Motion is PictureMotion.Pressed or PictureMotion.Ignored) return;
        _pictureAt = Environment.TickCount64 + 32;
        int width = Math.Clamp((int)Math.Round(Video.ActualWidth / Math.Max(1, Video.ActualHeight) * 720), 400, 4096);
        string hint;
        switch (press.Motion)
        {
            case PictureMotion.Scrub:
                double delta = press.Target - press.Start;
                hint = GestureHint.Draw(width, Clock(press.Target),
                    $"{(delta < 0 ? "后退" : "前进")} {Math.Abs(delta):0.0} 秒  ·  松开跳转", press.Target / Timeline.Maximum);
                break;
            case PictureMotion.Volume:
                hint = GestureHint.Draw(width, $"{press.Volume}%", "音量  ·  松开调整", press.Volume / 100.0);
                break;
            case PictureMotion.Holding when _priorSpeed != null:
                hint = GestureHint.Hold(width, _defaults?.HoldRate ?? 2);
                break;
            default: return;
        }
        // 独立叠层跟随原生视频窗口缩放，不复用弹幕通道。
        if (_pictureHint == hint) return;
        _pictureHint = hint;
        engine.Command("osd-overlay", PictureOverlay, "ass-events", hint, width.ToString(CultureInfo.InvariantCulture), "720", "5");
    }
}
