using System.Windows;
using Lumora.Windows.Server;

namespace Lumora.Windows.Playback;

internal partial class PlayerView
{
    private PlaybackTuning? _latestTuning;
    private Task _releaseOnFailure = Task.CompletedTask;
    private RetryTracks? _retryTracks;
    private bool _tryWarp;

    private sealed record RetryTracks(double AudioDelay, double SubtitleDelay, double SubtitlePosition,
        double SecondaryDelay, double SecondaryPosition, string? Audio, CaptionPin? Main, CaptionPin? Secondary);

    private string StreamFailure(bool interrupted)
    {
        if (_file != null)
            return interrupted ? "文件在片尾前中断，请检查文件是否完整。" : "无法读取此文件，请检查路径、权限或媒体格式。";
        if (_relay?.MediaChanged == true) return "续读时片源版本或位置已变化，请返回详情重新选择。";
        if (_relay?.CloudHint is { } hint) return hint;
        if (_relay?.CloudFailure == true)
            return "网盘直链不可用，请重试或检查网盘账号和文件状态。";
        return _relay?.VideoError switch
        {
            -1 => "与媒体服务器的连接中断，请检查网络后重试。",
            401 => "登录已失效，请返回媒体库重新登录。",
            403 => "当前账号没有播放权限，请联系服务器管理员。",
            404 or 410 => "服务器找不到此版本，请返回详情选择其他片源。",
            416 => "片源不支持当前播放位置，请返回详情从头播放。",
            429 => "服务器暂时限制了请求次数，请稍后重试。",
            504 or 408 => "读取片源超时，请检查网络后重试。",
            >= 500 and < 600 => $"媒体服务暂时不可用（HTTP {_relay.VideoError}），请稍后重试。",
            >= 400 and < 500 => $"服务器拒绝了播放请求（HTTP {_relay.VideoError}）。",
            _ => interrupted ? "播放在片尾前中断，请检查网络或更换片源。" : "无法打开这段视频，请重试或更换片源。"
        };
    }

    private void SaveRetryOptions(MpvEngine mpv)
    {
        _latestTuning = CurrentTuning(mpv);
        var tracks = mpv.Tracks("sub");
        _retryTracks = new RetryTracks(mpv.Number("audio-delay"), mpv.Number("sub-delay"), mpv.Setting("sub-pos", 100),
            mpv.Number("secondary-sub-delay"), mpv.Setting("secondary-sub-pos"),
            mpv.Tracks("audio").FirstOrDefault(t => t.Selected)?.Id ?? _aid,
            PinCaption(tracks.FirstOrDefault(t => t.Selected)) ?? _lastMain,
            PinCaption(tracks.FirstOrDefault(t => t.Secondary)) ?? _lastSecondary);
    }

    private void Fail(string message, bool mediaError = false)
    {
        if (_stopping || _failed) return;
        _failed = true;
        _taskbar?.Waiting(failed: true);
        _completed = false;
        Error = message;
        _client?.Recent.Clear();
        // 房间仍由原有退出流程负责通知服务器，避免在其他成员继续播放时私自重建会话。
        if (Room != null || _openingRoom) { Close(); return; }
        _timer.Stop();
        _singleClick.Stop();
        CancelDrag();
        CancelPreview();
        if (_ready && Engine != null)
        {
            _keepPaused = _pauseTarget ?? _last?.Paused == true;
            SaveRetryOptions(Engine);
        }
        _ready = false;
        if (_last is { Position: >= 0 } last) _start = last.Position;
        if (IsMini) SetMini(false);
        if (_fullscreen) FullScreen(this, new RoutedEventArgs());
        else ApplyWindowBars();
        if (SidePanel.IsVisible) HideSidePanel(this, new RoutedEventArgs());
        Video.Visibility = Visibility.Hidden;
        Loading.Visibility = Visibility.Collapsed;
        PlayerLinks.IsEnabled = Controls.IsEnabled = false;
        FailureText.Text = message;
        PlaybackStatus.Text = Info.Text = "播放中断";
        RetryPlayback.Content = _start > 0 ? "重试并继续" : "重新尝试";
        RetryPosition.Text = _start > 0 ? $"将从 {Clock(_start)} 继续" : "";
        RetryPosition.Visibility = _start > 0 ? Visibility.Visible : Visibility.Collapsed;
        RetryFromStart.Visibility = _start > 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateVersions();
        ShowFailureFile();
        _tryWarp = Engine?.EndError == -15 && !Render.SoftwareDisplay;
        RetrySoftware.Content = _tryWarp ? "软件呈现" : "尝试软解";
        RetrySoftware.ToolTip = _tryWarp ? "本次播放改用 Windows WARP、软件解码和 SDR，可能增加处理器负载" :
            "本次播放改用软件解码和 PCM 声音输出";
        RetrySoftware.Visibility = mediaError && (_relay?.VideoError ?? 0) == 0 &&
            (_tryWarp || Decoder != DecoderMode.Software || Output.Passthrough) ? Visibility.Visible : Visibility.Collapsed;
        Recovery.Header = FailureLabel();
        Loading.Artwork ??= CachedOpeningArt();
        Recovery.Visibility = Visibility.Visible;
        RetryPlayback.Focus();
        _releaseOnFailure = ReleaseFailureAsync();
    }

    private async Task ReleaseFailureAsync()
    {
        try { await StopSessionAsync(); }
        catch (Exception) { _saveFailed = true; }
    }

    private void TryAgain(object sender, RoutedEventArgs e)
    {
        if (_stopping || !_failed || Recovery.Visibility != Visibility.Visible) return;
        if (sender == RetryFromStart)
        {
            _start = 0;
            RestartRequested = true;
            _keepPaused = false;
        }
        if (sender == RetrySoftware)
        {
            if (!RetrySoftware.IsVisible) return;
            Decoder = DecoderMode.Software;
            if (_tryWarp)
            {
                Render = (Render with { Backend = DisplayBackend.Warp }).Effective();
                Output = Output with { Picture = PictureMode.Sdr, Curve = SdrCurve.Balanced };
            }
            Output = Output with { Audio = AudioMode.Automatic };
        }
        // 重试一旦被接受，上一轮的错误不再代表当前状态。释放旧内核可能比再次点击返回更迟。
        Error = null;
        Recovery.Visibility = Visibility.Collapsed;
        Loading.Visibility = Visibility.Visible;
        PlaybackStatus.Text = LoadingText.Text = "正在重新连接…";
        _taskbar?.Waiting();
        Focus();
        _operation = RetryAsync();
    }

    private async Task RetryAsync()
    {
        await _releaseOnFailure;
        if (_stopping) return;
        Error = null;
        ResetMedia();
        // 即使重试的是同一版本，服务端也需要新的会话 ID，避免旧的停止覆盖新一轮进度。
        if (_target is { } target) _target = new PlaybackTarget(target.Item, target.Version);
        await StartPlaybackAsync(_latestTuning, retry: true);
    }
}
