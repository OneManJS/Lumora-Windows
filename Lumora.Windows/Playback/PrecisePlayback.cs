using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Lumora.Windows.Playback;

internal partial class PlayerView
{
    private double? _loopA, _loopB;
    private TextBox? _timeEntry;
    private int _loopRevision;
    private bool Looping => _loopB.HasValue;
    private bool CanEditTime => _ready && !_stopping && !_switching && Engine != null &&
        Timeline.IsEnabled && !RoomLocked && !_dragging;

    internal static string PreciseClock(double value)
    {
        var ms = (long)Math.Round(Math.Clamp(value, 0, 1e10) * 1000);
        return Clock(ms / 1000) + $".{ms % 1000:000}";
    }

    internal static double? ParseTime(string text, double duration)
    {
        if (!double.IsFinite(duration) || duration <= 0) return null;
        var parts = text.Trim().Replace('：', ':').Split(':');
        if (parts.Length is 0 or > 3) return null;
        double result = 0;
        for (int i = 0; i < parts.Length; i++)
        {
            var part = parts[i];
            int dot = part.IndexOf('.');
            if (part.Length is 0 or > 12 || dot >= 0 && (i != parts.Length - 1 || dot == 0 ||
                part.Length - dot is < 2 or > 4)) return null;
            if (!double.TryParse(part, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var units) ||
                !double.IsFinite(units) || units < 0 || i > 0 && units >= 60) return null;
            result = result * 60 + units;
        }
        return result < duration ? result : null;
    }

    private void EditTime()
    {
        if (!CanEditTime) { ShowAction(RoomLocked ? "进度由房主控制" : "此时无法定位"); return; }
        ShowOptions(KeysTab);
        if (_timeEntry is not { } entry) return;
        // 首次展开设置时，输入框还在等滚动容器完成布局。
        _ = Dispatcher.InvokeAsync(() =>
        {
            if (_timeEntry != entry || !entry.IsVisible || !CanEditTime) return;
            entry.Focus();
            entry.SelectAll();
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void FrameStep(bool forward)
    {
        if (Room != null || _openingRoom) { ShowAction("一起看时不能逐帧"); return; }
        if (!CanEditTime || Engine is not { } engine || _seekPending || engine.Get("seeking") == "yes") return;
        if (engine.Number("width") <= 0) { ShowAction("当前没有视频画面"); return; }
        ReleaseSpeed();
        if (Looping) ClearLoop(false);
        _skipTimer.ClearCountdown();
        _seekTarget = null;
        if (!(_pauseTarget ?? engine.Get("pause") == "yes")) PlayPause(this, new RoutedEventArgs());
        if (!forward && PlaybackPosition < .001) { ShowAction("已是首帧"); return; }
        // 使用解码器逐帧命令，不能用固定帧率推算可变帧率影片的相邻画面。
        engine.CommandWithReply(ok =>
        {
            if (!ok && Engine == engine && !_stopping) ShowAction("当前片源无法逐帧定位");
        }, forward ? "frame-step" : "frame-back-step");
        WakeControls();
    }

    private void MarkLoop(bool end)
    {
        if (_afterItem) { ShowAction("已设为播完就停，请先取消定时"); return; }
        if (Room != null || _openingRoom) { ShowAction("一起看时不能循环片段"); return; }
        if (!CanEditTime || Engine is not { } engine || _seekPending || engine.Get("seeking") == "yes")
        {
            ShowAction("请等定位完成后再设置");
            return;
        }
        var time = Math.Round(PlaybackPosition, 3);
        if (!end)
        {
            if (time > Timeline.Maximum - Math.Max(.5, Math.Min(1, Timeline.Maximum * .2)))
            {
                ShowAction("离片尾太近，请提前设置起点");
                return;
            }
            ClearLoop(false);
            _loopA = time;
            _skipTimer.ClearCountdown();
            DrawMarkers();
            ShowAction($"起点 A   {PreciseClock(time)}    按 B 设终点");
            return;
        }
        if (_loopA is not double start) { ShowAction("请先按 A 设置起点"); return; }
        if (time - start < .5) { ShowAction("终点应在起点至少 0.5 秒之后"); return; }
        BeginLoop(engine, start, time);
    }

    private void BeginLoop(MpvEngine engine, double start, double time)
    {
        if (RepeatCurrent) ApplyRepeat(engine, RepeatMode.None);
        _loopA = start;
        _loopB = time;
        var revision = ++_loopRevision;
        void Checked(bool success)
        {
            if (success || _stopping || revision != _loopRevision || Engine != engine) return;
            ClearLoop(false);
            ShowAction("当前片源不支持片段循环");
        }
        // 使用内核时间戳边界。重播不受 WPF 轮询间隔或高倍速影响，暂停设点仍保持暂停。
        engine.CommandWithReply(Checked, "set", "ab-loop-a", start.ToString("0.###", CultureInfo.InvariantCulture));
        if (revision != _loopRevision) return;
        engine.CommandWithReply(Checked, "set", "ab-loop-b", time.ToString("0.###", CultureInfo.InvariantCulture));
        if (revision != _loopRevision) return;
        Seek(start);
        DrawMarkers();
        ShowAction($"片段循环   {PreciseClock(start)} – {PreciseClock(time)}");
    }

    private void ClearLoop(bool notify)
    {
        if (_loopA == null) return;
        _loopRevision++;
        if (Looping)
        {
            Engine?.Command("set", "ab-loop-b", "no");
            Engine?.Command("set", "ab-loop-a", "no");
        }
        _loopA = _loopB = null;
        _dialogueLoop = null;
        DrawMarkers();
        if (notify) ShowAction("已取消片段循环");
    }

    private void DrawLoop(double length)
    {
        if (_loopA is not double a) return;
        var scale = length / Timeline.Maximum;
        void Band(double from, double width, Brush brush)
        {
            var band = new Border { Width = Math.Max(3, width), Height = 4, Background = brush };
            Canvas.SetLeft(band, Math.Clamp(from, 0, length - 3));
            TimelineMarks.Children.Add(band);
        }
        if (_loopB is double b)
        {
            Band(a * scale, (b - a) * scale, Brushes.MediumTurquoise);
            Band(b * scale - 1, 3, Brushes.White);
        }
        Band(a * scale - 1, 3, Brushes.White);
    }
}
