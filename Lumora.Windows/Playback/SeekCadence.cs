namespace Lumora.Windows.Playback;

/// <summary>方向键首击立即定位。连续输入期间合并中间目标，松开时提交末次目标。</summary>
internal sealed class SeekCadence
{
    private const int Quiet = 105, Refresh = 280;
    private long? _lastInput;
    private long _lastSent, _due;
    internal bool Waiting { get; private set; }

    internal static double LastTarget(double duration) => duration - Math.Min(1, duration * .2);

    internal static double? Destination(double current, double requested, double duration)
    {
        // 定位到最后几帧时，三倍速下结束事件可能早于有效采样。留出出画时间，不凭请求判定完播。
        double last = LastTarget(duration);
        if (current >= last && requested >= current) return null;
        return Math.Clamp(requested, 0, last);
    }

    internal bool Accept(long now, bool relative)
    {
        bool repeat = relative && _lastInput is long last && now - last < Quiet;
        _lastInput = relative ? now : null;
        Waiting = repeat && now - _lastSent < Refresh;
        if (Waiting) _due = Math.Min(now + Quiet, _lastSent + Refresh);
        else _lastSent = now;
        return !Waiting;
    }

    internal bool Take(long now, bool released = false)
    {
        if (!Waiting || !released && now < _due) return false;
        Waiting = false;
        _lastSent = now;
        return true;
    }

    internal void Clear()
    {
        Waiting = false;
        _lastInput = null;
    }
}
