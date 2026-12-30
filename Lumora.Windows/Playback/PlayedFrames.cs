using System.Windows;
using System.Windows.Media.Imaging;

namespace Lumora.Windows.Playback;

// 最多 64 张 224 × 126 BGR 缩略图，像素合计不超过 6.9 MiB。只在当前视频内使用。
internal sealed class PlayedFrames
{
    internal sealed record Frame(double Position, BitmapSource Picture);
    private readonly List<Frame> _recent = new(64);
    internal int Count => _recent.Count;
    internal void Clear() => _recent.Clear();

    internal Frame? Nearby(double position, double distance = 3.5)
    {
        Frame? best = null;
        foreach (var frame in _recent)
        {
            var diff = Math.Abs(position - frame.Position);
            if (diff > distance) continue;
            distance = diff;
            best = frame;
        }
        return best;
    }

    internal void Add(double position, BitmapSource picture)
    {
        if (!double.IsFinite(position) || position < 0 || picture.PixelWidth > 224 || picture.PixelHeight > 126) return;
        if (_recent.Count == 64) _recent.RemoveAt(0);
        _recent.Add(new Frame(position, picture));
    }
}

internal partial class PlayerView
{
    internal PlayedFrames HistoryFrames { get; } = new();
    private long _nextFrame;
    private int _frameRevision, _frameErrors;
    private double _frameDrops;
    private bool _collectFrames;

    private void ResetFrames()
    {
        _frameRevision++;
        _nextFrame = Environment.TickCount64 + 800;
        _frameErrors = 0;
        _frameDrops = 0;
        HistoryFrames.Clear();
    }

    private void SetFrameMode(bool enabled)
    {
        if (_collectFrames == enabled) return;
        _collectFrames = enabled;
        ResetFrames();
        CancelPreview();
        ShowAction(enabled ? "已开启回看预览" : "已关闭并清空回看画面");
    }

    private void CollectFrame(MpvEngine mpv, double position, bool paused)
    {
        if (!_collectFrames || paused || _frameErrors >= 2 || _dragging || _seekPending || _pauseTarget == true ||
            !Timeline.IsEnabled || _capturing != null || _openingRoom || Room != null || Looping || IsMini) return;
        var now = Environment.TickCount64;
        if (now < _nextFrame) return;
        _nextFrame = now + 350;
        if (mpv.Get("paused-for-cache") == "yes" || mpv.Get("vo-configured") != "yes" ||
            mpv.Get("seeking") == "yes" || Window.GetWindow(this)?.WindowState == WindowState.Minimized) return;
        var drops = mpv.Number("frame-drop-count") + mpv.Number("decoder-frame-drop-count");
        bool busy = drops > _frameDrops || Math.Abs(mpv.Number("avsync")) > .12;
        _frameDrops = drops;
        if (busy) { _nextFrame = now + 15000; return; }
        if (HistoryFrames.Nearby(position, 5.8) != null) return;
        double width = mpv.Number("width"), height = mpv.Number("height");
        if (width is < 2 or > 4096 || height is < 2 or > 4096 || width * height > 4096 * 2160) return;
        var scale = System.Windows.Media.VisualTreeHelper.GetDpi(Video);
        bool scaled = Video.ActualWidth * scale.DpiScaleX < width && Video.ActualHeight * scale.DpiScaleY < height;
        int revision = _frameRevision;
        _nextFrame = now + 2600;
        if (!mpv.RequestFrame(scaled, image =>
        {
            if (revision != _frameRevision || _stopping || _switching || Engine != mpv || Room != null) return;
            if (image == null) { _frameErrors++; return; }
            long elapsed = Environment.TickCount64 - now;
            if (elapsed > 500) { _nextFrame = now + 15000; return; }
            if (_seekPending || _dragging || Math.Abs(mpv.Number("time-pos", -10) - position) > 1) return;
            _frameErrors = 0;
            HistoryFrames.Add(position, image);
        })) _frameErrors++;
    }

    private bool ShowRecentFrame(double time, int chapter, PreviewSource? wanted)
    {
        double range = _scrub is { Fine: true } && IsLocal && _localPreview ? .1 : 3.5;
        if (!_collectFrames || HistoryFrames.Nearby(time, range) is not { } frame ||
            ChapterAt(frame.Position) != chapter ||
            wanted != null && Math.Abs(time - frame.Position) >= time - wanted.Start) return false;
        if (!ReferenceEquals(ChapterStill.Source, frame.Picture))
        {
            CancelPreview();
            ChapterCaption.Text = $"已播画面   约 {Clock(frame.Position)}";
            ChapterStill.Source = frame.Picture;
            PreviewPicture.Visibility = Visibility.Visible;
        }
        AlignPreview();
        return true;
    }
}
