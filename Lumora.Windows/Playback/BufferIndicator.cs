using System.Globalization;
using System.Windows;

namespace Lumora.Windows.Playback;

// 用单调时钟累计实际等待时间。忽略首帧预读、手动暂停、主动跳转和短于 650 毫秒的波动。
internal sealed class BufferWait
{
    internal const int Minimum = 650;
    internal int Count { get; private set; }
    internal long Current { get; private set; }
    internal long Total => _total + (Current >= Minimum ? Current : 0);
    private long? _since;
    private long _total;

    internal void Update(long now, bool waiting)
    {
        if (!waiting)
        {
            _total = Total;
            _since = null;
            Current = 0;
            return;
        }
        _since ??= now;
        var duration = Math.Max(0, now - _since.Value);
        if (Current < Minimum && duration >= Minimum) Count++;
        Current = duration;
    }

    internal void Reset()
    {
        _total = Current = Count = 0;
        _since = null;
    }
}

internal partial class PlayerView
{
    private const string BufferLayer = "732";
    internal BufferWait WaitStats { get; } = new();
    internal bool ShowingWait { get; private set; }
    private long _drawWaitAt;
    private readonly TransferRate _rateMeter = new();

    // 外部 HLS 清单的分片由内核直接读取。直放和网盘原画使用代理实际收到的正文，排除本机复用量。
    private string? ReadSpeed(MpvEngine mpv) => _relay is { ExternalPlaylist: false }
        ? NetworkBuffer.Speed(mpv, _rateMeter.BytesPerSecond ?? -1) : NetworkBuffer.Speed(mpv);

    private void HideBufferHint()
    {
        if (!ShowingWait) return;
        ShowingWait = false;
        _drawWaitAt = 0;
        Engine?.Command("osd-overlay", BufferLayer, "none", "");
    }

    private void UpdateBufferHint(MpvEngine mpv, bool buffering)
    {
        if (_client == null) return;
        long now = Environment.TickCount64;
        _rateMeter.Observe(now, _relay?.ReceivedBytes ?? 0);
        WaitStats.Update(now, buffering && !_seekPending && mpv.Get("seeking") != "yes");
        if (WaitStats.Current < BufferWait.Minimum || _stopping || _switching || _dragging ||
            _picturePress != null || !Video.IsVisible || _inputWindow?.WindowState == WindowState.Minimized)
        {
            HideBufferHint();
            return;
        }
        if (now < _drawWaitAt) return;
        _drawWaitAt = now + 210;
        int width = Math.Clamp((int)Math.Round(Video.ActualWidth / Math.Max(1, Video.ActualHeight) * 720), 400, 4096);
        var speed = ReadSpeed(mpv);
        var time = $"已等待 {WaitStats.Current / 1000d:0.0} 秒";
        var info = speed is null or "预读空闲" || IsMini ? time : $"{time}   ·   {speed}";
        double percent = mpv.Number("cache-buffering-state", -1);
        var title = percent is > 0 and < 100 ? $"正在缓冲  {Math.Floor(percent)}%" : "正在缓冲";
        var text = DrawWait(width, title, info, WaitStats.Current / 210, IsMini);
        ShowingWait = mpv.Command("osd-overlay", BufferLayer, "ass-events", text,
            width.ToString(CultureInfo.InvariantCulture), "720", "4");
    }

    // 与字幕、弹幕、手势各用独立通道。这里只绘制本机生成的数字和固定文案。
    private static string DrawWait(int width, string title, string detail, long frame, bool small)
    {
        int center = width / 2;
        int pulseLeft = center - (title.Contains('%') ? 108 : 67);
        if (small)
            return $@"{{\an5\pos({center},360)\bord3\shad1\1c&HFFFFFF&\3c&H180F0A&\fnMicrosoft YaHei\fs46\b1}}{title}";
        string Pulse(int n)
        {
            int h = 10 + 7 * Math.Abs(2 - (int)((frame + n) % 5));
            return $@"{{\an7\pos({pulseLeft + n * 8},{338 - h / 2})\bord0\shad0\1c&H72B4FF&\p1}}m 0 0 l 5 0 5 {h} 0 {h}";
        }
        return $@"{{\an7\pos({center - 175},301)\bord0\shad0\1c&H170F0D&\alpha&H25&\p1}}m 17 0 l 333 0 b 343 0 350 7 350 17 l 350 101 b 350 111 343 118 333 118 l 17 118 b 7 118 0 111 0 101 l 0 17 b 0 7 7 0 17 0
{Pulse(0)}
{Pulse(1)}
{Pulse(2)}
{Pulse(3)}
{{\an5\pos({center + 21},337)\bord0\shad0\1c&HFFFFFF&\fnMicrosoft YaHei\fs29\b1}}{title}
{{\an5\pos({center},383)\bord0\shad0\1c&HF2E5D9&\fnMicrosoft YaHei\fs22}}{detail}".Replace("\r", "");
    }
}
