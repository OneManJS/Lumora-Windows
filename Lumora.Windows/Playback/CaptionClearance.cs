namespace Lumora.Windows.Playback;

internal readonly record struct CaptionClearance(double Top, double Bottom)
{
    internal static CaptionClearance FromBars(double height, double top, double bottom)
    {
        if (!double.IsFinite(height) || height < 200 || !double.IsFinite(top + bottom) || top <= 0 || bottom <= 0)
            return default;
        // 工具栏和视频区域都使用 WPF 逻辑高度，换算成比例后无需按屏幕 DPI 二次放大。
        return new CaptionClearance(100 * (top + 8) / height, 100 * (bottom + 8) / height);
    }

    internal double Place(double requested, double scale)
    {
        if (this == default) return requested;
        // mpv 的百分比位置控制文字下沿。上方给两行普通字幕留空间，下方扣除默认文字边距。
        // 以 720 高度字幕坐标估算。最小窗口的两行三倍字号需要将下沿推至约 52%。
        scale = Math.Clamp(scale, .5, 3);
        var upper = Math.Min(55, Math.Ceiling((Top + 11.5 * scale) / .94));
        var lower = Math.Max(75, 100 - Math.Ceiling(Math.Max(0, Bottom - 4 * scale) / .9));
        return Math.Clamp(requested, upper, lower);
    }
}

internal sealed partial class MpvEngine
{
    // 用户位置和临时避让位置分开保存。重试、面板上的百分比、连续点击都以用户位置为准。
    private sealed class CaptionLine(string key, double initial)
    {
        internal string Key { get; } = key;
        internal double Requested = initial;
        internal double Applied = initial;
    }

    private readonly CaptionLine _mainLine = new("sub-pos", 100);
    private readonly CaptionLine _secondLine = new("secondary-sub-pos", 0);
    private CaptionClearance _clearance;
    private (int Revision, string? Primary, string? Secondary, double Scale) _layoutState;

    private CaptionLine? PositionLine(string key) => key switch
    {
        "sub-pos" => _mainLine,
        "secondary-sub-pos" => _secondLine,
        _ => null
    };

    internal double Setting(string key, double fallback = 0) => PositionLine(key)?.Requested ?? Number(key, fallback);

    internal int ActionInset(bool hasSecondary)
    {
        // 位置指令异步生效。唤醒控制栏的同一次按键要按新位置绘制提示。
        int inset = Math.Max(16, (int)Math.Ceiling(7.2 * _clearance.Top));
        if (!hasSecondary) return inset;
        double position = _secondLine.Applied;
        if (position < 16)
            return Math.Max(inset, (int)Math.Round(7.2 * position + 108 * Math.Clamp(Number("sub-scale", 1), 1, 3)));
        return _clearance != default && position <= 55 ? Math.Max(inset, (int)Math.Ceiling(7.2 * position + 16)) : inset;
    }

    internal void ApplyClearance(CaptionClearance clearance)
    {
        if (clearance == default && _clearance == default) return;
        var state = (TrackRevision, Get("sid"), Get("secondary-sid"), Number("sub-scale", 1));
        if (clearance == _clearance && state == _layoutState) return;
        _layoutState = state;
        _clearance = clearance;
        PositionCaption(_mainLine);
        PositionCaption(_secondLine);
    }

    private void PositionCaption(CaptionLine line)
    {
        var id = line == _mainLine ? _layoutState.Primary : _layoutState.Secondary;
        var position = line.Requested;
        if (_clearance != default && id is not (null or "no" or "auto"))
        {
            // ASS 自带定位、图形字幕以及未知格式均不重排。
            var codec = TrackData.FirstOrDefault(track => track.GetValueOrDefault("type") == "sub" &&
                track.GetValueOrDefault("id") == id)?.GetValueOrDefault("codec");
            if (codec is "subrip" or "srt" or "webvtt" or "text" or "mov_text")
                position = _clearance.Place(position, _layoutState.Scale);
        }
        if (position == line.Applied) return;
        if (Command("set", line.Key, position.ToString("0.###", Invariant))) line.Applied = position;
    }
}

internal partial class PlayerView
{
    private CaptionClearance _captionClearance;

    internal void ReserveBarSpace(double top, double bottom)
    {
        _captionClearance = CaptionClearance.FromBars(Video.ActualHeight, top, bottom);
        Engine?.ApplyClearance(_captionClearance);
    }
}
