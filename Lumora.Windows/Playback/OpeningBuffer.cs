using System.Windows;

namespace Lumora.Windows.Playback;

internal partial class PlayerView
{
    private bool _firstFrameAvailable, _skipPrebuffer;
    private bool _stageLocalHandoff;
    private long _directFrameUntil;
    private int _prebufferSeconds;
    private long _prebufferSince, _prebufferUpdated;
    private string _prebufferReport = "";

    internal static int BufferGoal(PrebufferMode mode, bool local, bool room) =>
        local || room ? 0 : mode switch
        {
            PrebufferMode.Short => 1,
            PrebufferMode.Stable => 3,
            _ => 0
        };

    private void ResetPrebuffer()
    {
        _angle = null;
        _triedBackup = false;
        _waitingVideoAt = 0;
        _firstFrameAvailable = _skipPrebuffer = false;
        _stageLocalHandoff = false;
        _directFrameUntil = 0;
        _prebufferSince = _prebufferUpdated = 0;
        bool room = Room != null || _roomStartPaused || _openingRoom;
        _prebufferSeconds = _keepPaused ? 0 : BufferGoal(Prebuffer, _file != null, room);
        _prebufferReport = room ? "房间同步" : _keepPaused ? "保留暂停" : _prebufferSeconds == 0 ? "快速开播" : "等待首帧";
        OpeningProgress.IsIndeterminate = true;
        OpeningProgress.Value = 0;
        SkipOpening.Visibility = Visibility.Collapsed;
    }

    private void SkipPrebuffer(object sender, RoutedEventArgs args)
    {
        if (!_ready && _firstFrameAvailable && _prebufferSeconds > 0) _skipPrebuffer = true;
    }

    internal static int DirectFrameDelay(string? decoder, double width, double height, double fps)
    {
        if (decoder != "d3d11va" || width <= 0 || height <= 0) return 0;
        double pixels = width * height;
        return pixels >= 20_000_000 ? 115 : pixels >= 6_000_000 && fps >= 48 ? 75 : 0;
    }

    // 从低负载录像切到 8K 或高帧率 4K，首帧已经可见，但视频输出和设备的调度还在切换。
    // 复用开播期间的界面计时器，在首帧短暂停留，期间允许关闭、最小化和定时暂停。
    private bool StagingDirectFrame(MpvEngine mpv)
    {
        if (!_stageLocalHandoff || PauseWhenHidden || _triedBackup) return false;
        if (_directFrameUntil == 0)
        {
            int delay = DirectFrameDelay(mpv.Get("hwdec-current"), mpv.Number("width"), mpv.Number("height"),
                mpv.Number("container-fps"));
            if (delay == 0) return false;
            _directFrameUntil = Environment.TickCount64 + delay;
            Video.Visibility = Visibility.Visible;
            Loading.Visibility = Visibility.Collapsed;
        }
        return Environment.TickCount64 < _directFrameUntil;
    }

    // 只在内核已解出首帧后计时。保持暂停即可继续预读，不需要第二次开流或下载另一份视频。
    private bool FinishPrebuffer(MpvEngine mpv)
    {
        CheckSleepTimer(mpv);
        if (_pausedByTimer || _prebufferSeconds == 0 && !_checkBeforePlay) return true;
        if (StagingDirectFrame(mpv)) return false;
        _checkBeforePlay = false;
        if (_prebufferSeconds == 0) return OpenAfterBuffer(mpv);
        var now = Environment.TickCount64;
        if (_prebufferSince == 0) _prebufferSince = now;
        long elapsed = now - _prebufferSince;
        var buffered = mpv.Number("demuxer-cache-duration", -1);
        bool full = mpv.Get("demuxer-cache-idle") == "yes" && elapsed >= 160;
        if (!_skipPrebuffer && !full && buffered < _prebufferSeconds && elapsed < 5000)
        {
            if (now < _prebufferUpdated) return false;
            _prebufferUpdated = now + 100;
            string available = buffered >= 0 ? $"{buffered:0.0} / {_prebufferSeconds} 秒" : $"目标 {_prebufferSeconds} 秒";
            _prebufferReport = $"预缓冲中  {available}";
            PlaybackStatus.Text = LoadingText.Text = _prebufferReport;
            WaitTime.Text = $"  ·  最多再等 {Math.Ceiling((5000 - elapsed) / 1000d)} 秒";
            OpeningProgress.IsIndeterminate = buffered < 0;
            OpeningProgress.Value = Math.Clamp(buffered / _prebufferSeconds, 0, 1);
            if (!IsMini) SkipOpening.Visibility = CancelOpening.Visibility = Visibility.Visible;
            RefreshStats(mpv);
            return false;
        }
        _prebufferReport = _skipPrebuffer ? "已跳过" : buffered >= _prebufferSeconds ? $"已预读 {_prebufferSeconds} 秒" :
            full ? "已读满可用缓存" : "达到 5 秒等待上限";
        return OpenAfterBuffer(mpv);
    }

    private bool OpenAfterBuffer(MpvEngine mpv)
    {
        if (PauseWhenHidden)
        {
            _minimizedPlayback = true;
            _prebufferReport = "最小化暂停";
            SkipOpening.Visibility = Visibility.Collapsed;
            return true;
        }
        if (!SetPaused(mpv, false))
        {
            Fail("预缓冲完成后未能继续播放，请重试。");
            return false;
        }
        _statsAt = 0;
        SkipOpening.Visibility = Visibility.Collapsed;
        return true;
    }
}
