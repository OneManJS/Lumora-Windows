using System.Windows;
using Lumora.Windows.Server;

namespace Lumora.Windows.Playback;

internal sealed record Segment(double From, double To, bool Intro)
{
    internal bool Personal { get; init; }
    internal string Name => Intro ? "片头" : "片尾";
    internal string Range => $"{PlayerView.Clock(From)} – {PlayerView.Clock(To)}";
    internal bool Contains(double position) => From <= position && position < To;

    // 与片长重合的片尾留出最后一秒，让内核正常出帧、结束和上报。不能把主动跳过直接当成完播。
    internal double? Destination(double duration)
    {
        if (!double.IsFinite(duration) || duration <= 0 || To > duration + .5) return null;
        if (Intro && To >= duration - 1) return null;
        var target = Math.Min(To, duration - 1);
        return target > From + .25 ? target : null;
    }

    internal static Segment[] FromChapters(Chapter[] chapters)
    {
        List<Segment> result = [];
        // 有些服务端先列普通章节，再按类型追加标记。按时间配对，孤立的起止点不能扩大跳过范围。
        long? intro = null, credits = null;
        foreach (var chapter in chapters.Take(2048).Where(c => c.StartPositionTicks >= 0)
                     .OrderBy(c => c.StartPositionTicks))
        {
            var ticks = chapter.StartPositionTicks;
            switch (chapter.MarkerType?.Trim().ToLowerInvariant())
            {
                case "introstart": intro = ticks; break;
                case "creditsstart": credits = ticks; break;
                case "introend": Finish(ref intro, ticks, true); break;
                case "creditsend": Finish(ref credits, ticks, false); break;
            }
            if (result.Count >= 64) break;
        }
        return [.. result.OrderBy(s => s.From)];

        void Finish(ref long? start, long end, bool isIntro)
        {
            if (start is long from && from < end)
                result.Add(new Segment(TimeSpan.FromTicks(from).TotalSeconds, TimeSpan.FromTicks(end).TotalSeconds, isIntro));
            start = null;
        }
    }
}

/// <summary>一段在本次播放中最多倒计时一次，手动回看和暂停均优先于自动跳过。</summary>
internal sealed class SkipCountdown
{
    private readonly HashSet<Segment> _visited = [];
    private Segment? _pending;
    private long? _previous;
    private long _remaining;
    internal bool Pending => _pending != null;
    internal int Seconds => (int)((_remaining + 999) / 1000);

    internal void ClearCountdown()
    {
        _pending = null;
        _previous = null;
    }

    internal void Reset()
    {
        _visited.Clear();
        ClearCountdown();
    }

    internal void ManualSeek(double target, Segment[] segments)
    {
        ClearCountdown();
        foreach (var part in segments)
            if (part.Contains(target)) _visited.Add(part);
    }

    internal int? Update(Segment? part, bool automatic, bool playing, long now)
    {
        if (part != _pending || !automatic) ClearCountdown();
        if (part == null) return null;
        if (_visited.Add(part) && automatic)
        {
            _pending = part;
            _remaining = 3000;
        }
        if (_pending == null) return null;
        // 卡顿、暂停、窗口挂起期间不扣除时间。
        if (playing && _previous is long last) _remaining -= Math.Clamp(now - last, 0, 250);
        _previous = playing ? now : null;
        if (_remaining > 0) return Seconds;
        ClearCountdown();
        return 0;
    }
}

internal partial class PlayerView
{
    private readonly SkipCountdown _skipTimer = new();
    private Segment? _active;
    private bool _autoIntro, _autoCredits;

    private void UpdateMarker(double seconds, double duration, bool paused)
    {
        bool locating = _seekPending || Engine?.Get("seeking") == "yes";
        var part = !Timeline.IsEnabled || RoomLocked || locating ? null :
            _segments.FirstOrDefault(s => s.Contains(seconds) && s.Destination(duration) is double end && seconds + .25 < end);
        bool auto = part != null && (part.Personal ? _skipRule?.Values.Automatic == true :
            part.Intro ? _autoIntro : _autoCredits) && Room == null && !_openingRoom &&
            !IsMini && _loopA == null && !(_start > 0 && part.Contains(_start));
        bool running = !paused && _pauseTarget != true && !_dragging && Engine?.Get("paused-for-cache") != "yes";
        int? remaining = _skipTimer.Update(part, auto, running, Environment.TickCount64);
        bool changed = part != _active;
        _active = part;
        if (remaining == 0) { SkipCurrent(); return; }
        if (changed)
        {
            Skip.Visibility = part == null ? Visibility.Collapsed : Visibility.Visible;
            AdaptPlayer();
            if (part != null) _lastMove = Environment.TickCount64;
        }
        if (part == null) return;
        var label = remaining != null ? $"保留{part.Name}" : $"跳过{part.Name}";
        if (Equals(Skip.Content, label) && !changed) return;
        Skip.Content = label;
        Skip.ToolTip = $"{part.Range}　" + (remaining != null ? "点击取消自动跳过，按 K 立即跳过" : $"跳过{part.Name}（K）");
    }

    private void SkipMarker(object sender, RoutedEventArgs e)
    {
        if (_skipTimer.Pending)
        {
            _skipTimer.ClearCountdown();
            if (_active != null) UpdateMarker(Timeline.Value, Timeline.Maximum, true);
            ShowAction($"已保留{_active?.Name}");
        }
        else SkipCurrent();
    }

    private void SkipCurrent()
    {
        if (!CanEditTime || _seekPending || _seeks.Waiting || Engine?.Get("seeking") == "yes" ||
            _active is not { } part || part.Personal && (Room != null || _openingRoom) ||
            part.Destination(Timeline.Maximum) is not double end) return;
        double position = PlaybackPosition;
        if (!part.Contains(position) || position + .25 >= end) return;
        Seek(end, skip: true);
    }
}
