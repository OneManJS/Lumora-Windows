namespace Lumora.Windows.Playback;

/// <summary>使用最近约一秒的上游字节差值，避免断流时屏幕一直显示上一次成功传输的速度。</summary>
internal sealed class TransferRate
{
    // UI 线程采样。无论倍速、弹幕或拖动带来多少帧，每秒最多采样 10 次。
    private readonly Queue<(long At, long Bytes)> _points = new(12);
    private long _next;
    internal double? BytesPerSecond { get; private set; }

    internal void Observe(long now, long bytes)
    {
        if (now < _next) return;
        _next = now + 100;
        while (_points.TryPeek(out var old) && (now - old.At > 1100 || bytes < old.Bytes)) _points.Dequeue();
        BytesPerSecond = _points.TryPeek(out var start) && now - start.At >= 350
            ? (bytes - start.Bytes) * 1000d / (now - start.At) : null;
        _points.Enqueue((now, bytes));
    }

    internal void Reset()
    {
        _points.Clear();
        _next = 0;
        BytesPerSecond = null;
    }
}
