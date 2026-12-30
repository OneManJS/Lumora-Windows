namespace Lumora.Windows.Playback;

internal enum FlowState { Collecting, Playing, Paused, Seeking, Buffering }
internal enum FlowIssue { None, Decoder, Render, Both, Sync }

/// <summary>内核的丢帧计数是累计值。只比较同一段连续播放内的相邻样本，跳过切换后的预热。</summary>
internal sealed class PlaybackFlow
{
    internal readonly record struct Stream(string? Video, string? Audio, string? Codec, string? Path,
        string? Format, string? Width, string? Height, double Speed, RenderProfile Render, DecoderMode Decoder,
        string? Gamma = null, string? Primaries = null, bool WatchPace = false);

    internal readonly record struct Readout(long Time, double Position, long Decoded, long Rendered, double AvSyncMs);
    internal readonly record struct Period(int Duration, long DecodeDrops, long RenderDrops, double PeakMs,
        double Pace = double.NaN)
    {
        internal long Drops => DecodeDrops + RenderDrops;
    }

    internal const int Capacity = 6;
    private readonly Period[] _history = new Period[Capacity];
    private Stream _source;
    private Readout? _previous, _start;
    private long _settledAt;
    private double _peak = -1;
    private int _count;
    internal ReadOnlySpan<Period> History => _history.AsSpan(0, _count);
    internal FlowState State { get; private set; }
    internal FlowIssue Issue { get; private set; }
    internal Period Total { get; private set; }
    internal double? SlowPace { get; private set; }
    internal bool ReadyToRead(long now) => _previous is not { } last || now - last.Time >= 175;

    internal void Reset(FlowState next = FlowState.Collecting)
    {
        _previous = _start = null;
        _peak = -1;
        State = next;
        // 暂停后仍可核对之前的播放情况，继续、定位或换片时重新统计。
        if (next == FlowState.Paused) return;
        _count = 0;
        SlowPace = null;
        Issue = FlowIssue.None;
        Total = new Period(0, 0, 0, -1);
    }

    internal void Record(Stream source, Readout sample)
    {
        if (sample.Decoded < 0 || sample.Rendered < 0 || !double.IsFinite(sample.Position) || sample.Position < 0)
        {
            Reset();
            return;
        }
        if (_previous is not { } last || source != _source || sample.Time <= last.Time ||
            sample.Time - last.Time > 1400 || sample.Decoded < last.Decoded || sample.Rendered < last.Rendered ||
            sample.Position < last.Position - .2 ||
            sample.Position - last.Position > (sample.Time - last.Time) * source.Speed / 1000 + .65)
        {
            Reset();
            _source = source;
            _previous = sample;
            _settledAt = sample.Time + 750;
            return;
        }

        _previous = sample;
        if (sample.Time < _settledAt) return;
        if (_start is not { } start) { _start = sample; return; }
        if (double.IsFinite(sample.AvSyncMs)) _peak = Math.Max(_peak, Math.Abs(sample.AvSyncMs));
        long interval = sample.Time - start.Time;
        if (interval < 900) return;
        _start = sample;
        if (_count == Capacity)
        {
            _count--;
            Array.Copy(_history, 1, _history, 0, _count);
        }
        double pace = source.WatchPace && source.Speed is >= .25 and <= 4
            ? Math.Max(0, sample.Position - start.Position) * 1000 / (interval * source.Speed)
            : double.NaN;
        _history[_count++] = new Period((int)interval, sample.Decoded - start.Decoded,
            sample.Rendered - start.Rendered, _peak, pace);
        _peak = -1;
        State = FlowState.Playing;
        Summarize();
    }

    private void Summarize()
    {
        int ms = 0, sync = 0, decode = 0, render = 0;
        long d = 0, r = 0;
        double peak = -1;
        foreach (var item in History)
        {
            ms += item.Duration;
            d += item.DecodeDrops;
            r += item.RenderDrops;
            peak = Math.Max(peak, item.PeakMs);
            if (item.DecodeDrops >= 2) decode++;
            if (item.RenderDrops >= 2) render++;
            if (item.PeakMs >= 150) sync++;
        }
        Total = new Period(ms, d, r, peak);
        // 连续两段都偏慢才提示。只反映进度相对所选倍速的变化，不能据此判定 CPU 或显卡故障。
        SlowPace = null;
        if (_count >= 2 && History[^1].Pace < .9 && History[^2].Pace < .9)
        {
            var a = History[^2];
            var b = History[^1];
            double ratio = (a.Pace * a.Duration + b.Pace * b.Duration) / (a.Duration + b.Duration);
            if (ratio < .8) SlowPace = ratio;
        }
        // 偶发丢帧和单次音画差尖峰只展示数值，不能据此断言某个部件存在故障。
        Issue = (decode >= 2, render >= 2) switch
        {
            (true, true) => FlowIssue.Both,
            (true, _) => FlowIssue.Decoder,
            (_, true) => FlowIssue.Render,
            _ => sync >= 2 ? FlowIssue.Sync : FlowIssue.None
        };
    }
}
