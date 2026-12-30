using System.Windows;

namespace Lumora.Windows.Playback;

internal partial class PlayerView
{
    private bool _localPreview = true;
    private const int LocalStillLimit = 24;
    private readonly record struct LocalStillKey(long Slot, int Chapter, StillMode Mode)
    {
        internal bool Fine => Mode is StillMode.Fine or StillMode.Fine4K;
        internal bool Heavy => Mode is StillMode.Fine4K or StillMode.Key8K;
    }
    private readonly OrderedDictionary<LocalStillKey, PlayedFrames.Frame> _localStills = [];
    private LocalStillKey? _localWanted;
    private int _localFrameFailures;
    private bool _skipFine4K;
    private Task<PlayedFrames.Frame?>? _readingLocal;
    internal int LocalStillCount => _localStills.Count;
    internal int LocalReads { get; private set; }
    internal bool ReadingLocal => _readingLocal is { IsCompleted: false };

    private bool PausedForStill => _pauseTarget != false && _last?.Paused == true;

    private void CancelHeavyPreview()
    {
        if (_localWanted is not { Heavy: true }) return;
        CancelPreview();
        AlignPreview();
    }

    internal void SetLocalPreview(bool enabled)
    {
        if (_localPreview == enabled) return;
        _localPreview = enabled;
        ClearLocalStills();
        ShowAction(enabled ? "已开启本地悬停预览" : "已关闭并清空本地悬停预览");
    }

    private void ClearLocalStills()
    {
        CancelPreview();
        _localFrameFailures = 0;
        _skipFine4K = false;
        _localStills.Clear();
    }

    private bool PreviewLocal(double time, int chapter)
    {
        if (!_localPreview || _file is not { } file || !_ready || _stopping || _switching || !Timeline.IsEnabled ||
            !double.IsFinite(time) || time < 0 || Engine is not { } engine || _localFrameFailures >= 2 ||
            IsMini || SwitchingAngle || _inputWindow?.WindowState == WindowState.Minimized) return false;
        var mode = PreviewBudget.Choose(engine.Number("width"), engine.Number("height"), _scrub is { Fine: true },
            PausedForStill, engine.Get("video-format"), engine.Get("hwdec-current"),
            engine.Get("video-params/hw-pixelformat"), Environment.ProcessorCount);
        if (mode == StillMode.Fine4K && _skipFine4K)
            mode = engine.Get("video-format") == "av1" ? StillMode.KeyAv1 : StillMode.Key;
        if (mode == StillMode.None || Math.Abs(engine.Number("avsync")) > .12) return false;
        // 精调按传给解码器的毫秒缓存，避免相邻两帧恰好落进同一格。
        var slot = (long)(mode is StillMode.Fine or StillMode.Fine4K ? Math.Round(time * 1000) : Math.Floor(time));
        var key = new LocalStillKey(slot, chapter, mode);
        if (_localWanted == key)
        {
            AlignPreview();
            return true;
        }
        CancelPreview();
        _localWanted = key;
        if (_localStills.TryGetValue(key, out var frame)) ShowLocalStill(frame);
        else
        {
            _thumbnail = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            // 接近片尾时避开 EOF，取图不移动正片。
            double target = Math.Clamp(time, 0, Math.Max(0, Timeline.Maximum - .12));
            var angle = engine.VideoAngles.Count > 1 ? engine.CurrentAngle : null;
            _ = FetchLocalStillAsync(file, target, key, angle, _thumbnail.Token);
            AlignPreview();
        }
        return true;
    }

    private void ShowLocalStill(PlayedFrames.Frame frame)
    {
        ChapterCaption.Text = _localWanted switch
        {
            { Fine: true } => $"预览帧   {PreciseClock(frame.Position)}",
            { Mode: StillMode.Key or StillMode.KeyAv1 or StillMode.Key8K } => $"关键帧   {PreciseClock(frame.Position)}",
            { } key when key.Slot == (long)frame.Position => "本地预览",
            _ => $"预览帧   约 {Clock(frame.Position)}"
        };
        ChapterStill.Source = frame.Picture;
        PreviewPicture.Visibility = Visibility.Visible;
        AlignPreview();
    }

    private async Task FetchLocalStillAsync(string file, double target, LocalStillKey key,
        VideoAngle? angle, CancellationToken ct)
    {
        try
        {
            // 快速扫过不启动解码。就算上一条已经取消，也先等它完全释放，始终最多一个取图任务。
            int delay = key.Mode switch
            {
                StillMode.Key8K => 430, StillMode.Fine4K => 280, StillMode.Key or StillMode.KeyAv1 => 240, _ => 175
            };
            await Task.Delay(delay, ct);
            if (_readingLocal != null) await _readingLocal.WaitAsync(ct);
            if (!Current()) return;
            if (!PreviewBudget.Available(key.Mode))
            {
                // 内存压力解除后允许在同一刻度重试，不记录为文件损坏。
                CancelHeavyPreview();
                return;
            }
            LocalReads++;
            var work = _readingLocal = Task.Run(() =>
            {
                try { return MpvEngine.ReadLocalFrame(file, target, key.Mode, ct, angle); }
                catch (Exception) { return null; } // 某些媒体只能用主播放器解码，保留时间提示。
            });
            var result = await work;
            if (_readingLocal == work) _readingLocal = null;
            if (!Current()) return;
            if (result == null)
            {
                if (key.Mode == StillMode.Fine4K)
                {
                    // 长关键帧间隔可能超过取图时限。同一文件退回低开销预览，不再重复尝试。
                    _skipFine4K = true;
                    PreviewLocal(target, key.Chapter);
                    return;
                }
                _localFrameFailures++;
                return;
            }
            if (ChapterAt(result.Position) != key.Chapter) return;
            _localFrameFailures = 0;
            if (_localStills.Count >= LocalStillLimit) _localStills.RemoveAt(0);
            _localStills[key] = result;
            ShowLocalStill(result);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }

        bool Current() => !ct.IsCancellationRequested && !_stopping && !_switching && _ready &&
            _localPreview && _file == file && _localWanted == key && SeekHint.IsOpen &&
            (!key.Heavy || PausedForStill) && !IsMini && _inputWindow?.WindowState != WindowState.Minimized;
    }
}
