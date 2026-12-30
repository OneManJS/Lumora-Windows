namespace Lumora.Windows.Playback;

// 某些设备切至 4:2:2 时丢弃了首个关键帧，软解会停在原位直至下一组图像。
// 仅在刚刚失去直解、时钟连续不动且缓存覆盖上一段时，允许在当前时刻补一次定位。
internal sealed class TransportGap
{
    internal enum Step { None, Sample, Retry }
    private long _lastDirect, _first;
    private double _position;
    private MpvEngine.CacheSample? _before;
    private bool _armed;
    internal bool Checking { get; private set; }
    internal bool Retried { get; private set; }

    internal void Reset()
    {
        _armed = Checking = false;
        _before = null;
    }

    internal Step Watch(string? path, string? format, double position, double duration, double speed,
        long now, MpvEngine.CacheSample? cache)
    {
        if (Retried) return Step.None;
        if (speed != 1 || !double.IsFinite(position) || !double.IsFinite(duration) ||
            position < 1 || duration - position < 1)
        {
            Reset();
            return Step.None;
        }
        if (path == "d3d11va" && format is "nv12" or "p010" or "p010le")
        {
            Reset();
            _armed = true;
            _lastDirect = now;
            _position = position;
            return Step.None;
        }
        if (!_armed || now - _lastDirect > 1050 || position < _position - .002 || position > _position + .7)
        {
            Reset();
            return Step.None;
        }
        if (path != "no" || format is not ("yuv422p" or "yuv422p10" or "yuv444p" or "yuv444p10"))
            return Step.None;
        if (!Checking)
        {
            Checking = true;
            _first = now;
            _position = position;
            _before = cache;
            return Step.Sample;
        }
        if (Math.Abs(position - _position) > .002 || now - _first > 420)
        {
            Reset();
            return Step.None;
        }
        if (now - _first < 90 || cache is not { RewindSeconds: >= 1 } || ReferenceEquals(_before, cache))
            return Step.None;
        Reset();
        Retried = true;
        return Step.Retry;
    }
}
