using System.Windows;
using System.Windows.Input;

namespace Lumora.Windows.Playback;

/// <summary>滑动时只计算预览位置。变更灵敏度时以当前点重新定标，松开修饰键不会跳回鼠标正下方。</summary>
internal sealed class TimelineScrub
{
    private static readonly double[] Spacing = [1, .5, .25, .1, .05, .025, .01, .005, .002, .001];
    private readonly double _duration, _span, _last;
    private double _anchor, _origin;
    private bool _raised;

    internal double Target { get; private set; }
    internal bool Fine { get; private set; }
    internal double SecondsPerTick { get; }
    internal Point Pointer { get; private set; }
    internal const int TickWidth = 40;

    internal TimelineScrub(double duration, double width, double playhead, Point point, bool control)
    {
        _duration = duration;
        _span = Math.Max(1, width - 12);
        _last = SeekCadence.LastTarget(duration);
        // 在长片上每 40 个逻辑像素最多移动一秒。短片也至少比普通滑动细四倍。
        double maxStep = duration / _span * TickWidth / 4;
        SecondsPerTick = Spacing.FirstOrDefault(s => s <= maxStep, maxStep);
        Pointer = point;
        _anchor = Coordinate(point.X);
        var thumb = Math.Clamp(playhead / duration, 0, 1) * _span;
        double selected = Math.Abs(thumb - _anchor) <= 6 ? playhead : _anchor / _span * duration;
        _origin = Target = Math.Clamp(selected, 0, _last);
        Fine = control;
    }

    private double Coordinate(double x) => Math.Clamp(x - 6, 0, _span);

    internal void Move(Point point, bool control)
    {
        // 上提约半个工具栏进入精调，回到进度条附近还原。留出迟滞，避免手抖反复切换。
        _raised = point.Y <= (_raised ? -12 : -42);
        bool fine = _raised || control;
        double x = Coordinate(point.X);
        if (Fine != fine)
        {
            _anchor = Coordinate(Pointer.X);
            _origin = Target;
            Fine = fine;
        }
        if (fine)
        {
            Target = Math.Clamp(Target + (point.X - Pointer.X) * SecondsPerTick / TickWidth, 0, _last);
        }
        else if (x > _anchor)
        {
            Target = Math.Min(_last, _origin + (x - _anchor) / (_span - _anchor) * (_duration - _origin));
        }
        else if (x < _anchor) Target = _origin * x / _anchor;
        else Target = _origin;
        Pointer = point;
    }
}

internal partial class PlayerView
{
    private TimelineScrub? _scrub;

    internal double TimeAt(double x) =>
        Math.Clamp((x - 6) / Math.Max(1, Timeline.ActualWidth - 12), 0, 1) * Timeline.Maximum;

    private static bool FineKey => (Keyboard.Modifiers & ModifierKeys.Control) != 0;

    private void BeginDrag(object sender, MouseButtonEventArgs e)
    {
        // 阻止 Slider 在来宾或切换中的禁用路径自行处理点击，造成进度条短暂跳动。
        e.Handled = true;
        BeginScrub(e.GetPosition(Timeline), FineKey);
    }

    internal void BeginScrub(Point point, bool control)
    {
        if (!CanEditTime || ControlsLocked || Timeline.ActualWidth <= 12 || Timeline.Maximum <= 0) return;
        _singleClick.Stop();
        ReleaseSpeed();
        Focus();
        if (!Timeline.CaptureMouse()) return;
        _scrub = new TimelineScrub(Timeline.Maximum, Timeline.ActualWidth, Timeline.Value, point, control);
        _dragging = true;
        MoveScrub(point, control);
        WakeControls();
    }

    private void PreviewPosition(object sender, MouseEventArgs e)
    {
        if (!Timeline.IsEnabled || Timeline.ActualWidth <= 12 || _switching || _stopping || ControlsLocked) return;
        var point = e.GetPosition(Timeline);
        if (_scrub != null) MoveScrub(point, FineKey);
        else if (!_dragging)
        {
            SetPreview(TimeAt(point.X), point.X);
            SeekHint.IsOpen = true;
        }
    }

    internal void MoveScrub(Point point, bool control)
    {
        if (_scrub is not { } drag) return;
        if (!Timeline.IsMouseCaptured || RoomLocked || _switching || _stopping || !Timeline.IsEnabled)
        {
            CancelDrag();
            return;
        }
        drag.Move(point, control);
        Timeline.Value = drag.Target;
        TimeLabel.Text = $"{Clock(drag.Target)}  /  {Clock(Timeline.Maximum)}";
        ScrubScale.Update(drag, Timeline.Maximum);
        SetPreview(drag.Target, point.X);
        SeekHint.IsOpen = true;
    }

    private void EndDrag(object sender, MouseButtonEventArgs e)
    {
        if (_scrub == null) return;
        e.Handled = true;
        FinishScrub(e.GetPosition(Timeline), FineKey);
    }

    internal void FinishScrub(Point point, bool control)
    {
        if (_scrub is not { } drag) return;
        var valid = Timeline.IsMouseCaptured && Timeline.IsEnabled && !RoomLocked && !ControlsLocked &&
            !_stopping && !_switching;
        drag.Move(point, control);
        // 当前已经在安全出画区间之后时，继续向片尾拖动不能反向跳回去。
        var last = SeekCadence.LastTarget(Timeline.Maximum);
        bool atEnd = PlaybackPosition >= last && drag.Target >= last;
        CancelDrag();
        if (valid && !atEnd) Seek(drag.Target);
    }

    private void LostDrag(object sender, MouseEventArgs e)
    {
        if (_scrub != null) CancelDrag();
    }

    private void HidePosition(object sender, MouseEventArgs e)
    {
        if (_scrub == null) SeekHint.IsOpen = false;
    }

    private void HidePositionOnCollapse(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (Timeline.IsVisible || SeekHint == null) return;
        if (_scrub != null) CancelDrag();
        else SeekHint.IsOpen = false;
    }

    private void CancelDrag()
    {
        CancelPicture();
        _dragging = false;
        if (_scrub != null)
        {
            _scrub = null;
            ScrubScale.Visibility = Visibility.Collapsed;
            Timeline.Value = _seekTarget ?? PlaybackPosition;
            TimeLabel.Text = $"{Clock(Timeline.Value)}  /  {Clock(Timeline.Maximum)}";
        }
        SeekHint.IsOpen = false;
        if (Timeline.IsMouseCaptured) Timeline.ReleaseMouseCapture();
    }
}
