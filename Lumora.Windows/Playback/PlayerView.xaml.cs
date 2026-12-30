using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Lumora.Windows.Server;

namespace Lumora.Windows.Playback;

internal partial class PlayerView : UserControl
{
    private readonly LibraryClient? _client;
    private MediaRelay? _relay;
    private PlaybackReporter? _report;
    private PlaybackPositions.Stop? _localStop;
    internal event Action<PlaybackPositions.Stop>? PositionChanged;
    internal bool SaveFailed => _saveFailed;
    internal Task PendingReports { get; set; } = Task.CompletedTask;
    private bool _saveFailed;
    private PlaybackTarget? _target;
    internal Func<CancellationToken, Task<MediaItem>>? ResolveTarget { get; set; }
    internal bool RestartRequested { get; set; }
    private double _start;
    private Task _operation = Task.CompletedTask;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private readonly CancellationTokenSource _lifetime = new();
    private bool _dragging, _fullscreen, _ready, _stopping, _completed, _failed, _seekPending;
    private Point _mouse;
    private long _lastMove, _lastReport, _noticeUntil, _nextCodecCheck;
    private Sample? _last, _reported;
    private string _codec = "";
    private string? _aid, _sid;
    private int _trackRevision = -1;
    private int? _audioIndex, _subIndex;
    private readonly Dictionary<string, int> _external = new();
    internal MpvEngine? Engine { get; private set; }
    private MpvEngine? _pendingVideo;
    internal string? Error { get; private set; }
    internal bool Silent { get; set; }
    internal DecoderMode Decoder { get; set; }
    private bool _subtitlesOff;
    internal bool Completed => _completed;

    private PlayerView()
    {
        InitializeComponent();
        SetupRepeat();
        ConfigureRoom();
        ConfigureSurface();
        _timer.Tick += Tick;
        Loaded += BeginPlayback;
    }

    internal PlayerView(LibraryClient client) : this()
    {
        _client = client;
        PartyButton.Visibility = Visibility.Visible;
    }

    public PlayerView(LibraryClient client, PlaybackTarget target, double start, SeasonPage? page = null) : this(client)
    {
        Prepare(target, start, page);
    }

    internal void Prepare(PlaybackTarget target, double start, SeasonPage? page = null)
    {
        if (_target != null || IsLoaded) throw new InvalidOperationException("播放器已打开。");
        PlayingPage = page;
        BindTarget(target, start);
        if (FromLater) PrepareLaterQueue();
    }

    private void BindTarget(PlaybackTarget target, double start)
    {
        if (_target != null && _target.Item.Id != target.Item.Id) Loading.Artwork = null;
        _target = target;
        _skipTimer.Reset();
        _keepPaused = false;
        UpdateVersions();
        _retryTracks = null;
        _start = start;
        var item = target.Item;
        Movie.Text = item.Type == "Episode" ? string.Join("   ·   ", new[]
        {
            item.SeriesName, item.ParentIndexNumber is int s && item.IndexNumber is int n ? $"S{s:00} E{n:00}" : null,
            item.Name
        }.Where(label => !string.IsNullOrWhiteSpace(label))) : item.Name;
        UpdateTitle();
    }

    private void BeginPlayback(object sender, RoutedEventArgs e)
    {
        Loaded -= BeginPlayback;
        if (_stopping) return;
        BindDesktopInput();
        Focus();
        UpdateTitle();
        _operation = StartPlaybackAsync(_initialTuning);
    }

    private async Task StartPlaybackAsync(PlaybackTuning? tuning, bool retry = false)
    {
        _latestTuning = tuning;
        try
        {
            BeginLoading();
            _resumeHint = !retry && !_changingVersion;
            var handle = Video.Handle;
            if (handle == 0) throw new InvalidOperationException("视频窗口未就绪。");
            var ct = _lifetime.Token;
            if (IsLocal) await RestoreLocalAsync(ct);
            ct.ThrowIfCancellationRequested();
            if (ResolveTarget is { } resolve)
            {
                PlaybackStatus.Text = LoadingText.Text = "正在读取片源…";
                var item = await resolve(ct);
                ct.ThrowIfCancellationRequested();
                ResolveTarget = null;
                BindTarget(new PlaybackTarget(item, item.DefaultSource),
                    RestartRequested ? 0 : TimeSpan.FromTicks(item.ResumeTicks).TotalSeconds);
                Loading.Header = OpeningLabel();
                Loading.Artwork ??= CachedOpeningArt();
                PlaybackStatus.Text = LoadingText.Text = "正在打开影片…";
            }
            if (_target is { } target)
            {
                _latestTuning = tuning = RecallTracks(target.Item, tuning);
                _relay = new MediaRelay(_client!, target);
                _report = new PlaybackReporter(_client!, target, PendingReports);
                _localStop = null;
                if (target.Item.Type == "Episode" && !Following && !_switching && !FromLater) _ = LoadSeasonAsync();
            }
            var relay = _relay;
            bool paused = _roomStartPaused || _keepPaused || _pausedByTimer || Following || _prebufferSeconds > 0, follow = Following;
            ConfigureProfile(tuning?.Rate ?? 1);
            // 同一输出连续换片时先确认首帧，再按实际解码路径与分辨率决定是否给渲染器预留时间。
            _stageLocalHandoff = !paused && _pendingVideo != null && IsLocal && _start <= 0 && Decoder == DecoderMode.Auto &&
                !Render.SoftwareDisplay && (tuning?.Rate ?? 1) == 1 && !Output.Passthrough && Room == null && !_openingRoom;
            _checkBeforePlay = !paused && (_stageLocalHandoff || _sleepUntil != null || _input.Minimize != MinimizeAction.Continue);
            paused |= _checkBeforePlay;
            var settings = new MpvEngine.Settings(handle, _start, Silent, _file, Decoder, tuning, paused, follow,
                Output, Network, Render, _defaults?.Threads ?? DecoderThreads.Auto);
            // 反向代理初始化和加载解码库都可能涉及磁盘与驱动调用，不能占用 WPF 的输入循环。
            var ready = relay == null ? Task.CompletedTask : Task.Run(() => relay.StartAsync(ct), ct);
            var idle = _pendingVideo;
            var engine = Task.Run(() => MpvEngine.Open(settings, idle), idle == null ? ct : CancellationToken.None);
            _pendingVideo = null;
            try { await Task.WhenAll(ready, engine); }
            finally { if (engine.IsCompletedSuccessfully) Engine = engine.Result; }
            if (_stopping) return;
            _stageLocalHandoff &= idle?.Video == Engine!.Video;
            _roomStartPaused = false;
            if (!Engine!.Command("loadfile", _file ?? _relay!.Video, "replace"))
                throw new InvalidOperationException("无法载入视频。");
            Listen(Engine);
            _timer.Start();
        }
        catch (Exception ex)
        {
            if (!_stopping) Fail(ex switch
            {
                DllNotFoundException or BadImageFormatException or EntryPointNotFoundException =>
                    "缺少兼容的 libmpv-2.dll，请解压完整的 Windows x64 客户端。",
                LibraryException or System.Net.Http.HttpRequestException => LibraryClient.Error(ex),
                InvalidOperationException => ex.Message,
                _ => "播放初始化失败，请检查本地网络及播放器组件。"
            });
        }
    }

    private void UpdatePlayback()
    {
        if (Engine is not { } mpv || _stopping) return;
        if (_actionUntil != 0 && Environment.TickCount64 >= _actionUntil) ClearAction();
        CheckSleepTimer(mpv);
        foreach (var evt in mpv.Events())
        {
            switch (evt)
            {
                case PlayerEvent.Failed:
                    Fail(PlaybackFailure(mpv), true);
                    return;
                case PlayerEvent.Ended:
                    if (SwitchingAngle) { Fail(VideoFailure(mpv), true); return; }
                    if (!_ready && MissingVideoFrame(mpv)) { Fail(VideoFailure(mpv), true); return; }
                    _completed = _ready && _last != null && !_seekPending &&
                        (_last.Duration <= 0 || _last.Position >= _last.Duration - 1.5);
                    if (!_completed && (!_ready || _last is { Duration: > 0 } last && last.Position + 2 < last.Duration))
                        Fail(StreamFailure(_ready), true);
                    else if (_completed && !StopAfterItem && !_minimizedPlayback && !Looping && !RepeatCurrent && !RoomLocked &&
                             AutoPlay.IsChecked == true && CanMove(1)) RequestEpisode(1);
                    else Close();
                    return;
                case PlayerEvent.SeekFailed:
                    _returnPoint = null;
                    JumpNotice?.Hide();
                    if (Looping) ClearLoop(false);
                    _seeks.Clear();
                    _seekPending = false;
                    _seekTarget = null;
                    Notify("无法定位到此处");
                    break;
                case PlayerEvent.CommandFailed:
                    Notify("无法执行此次操作");
                    break;
                case PlayerEvent.Loaded:
                    RestoreTone(mpv);
                    LoadChapters(mpv);
                    ApplyInitialTracks(mpv);
                    _codec = DescribeVideo(mpv, ActualWidth);
                    break;
                case PlayerEvent.ChaptersChanged:
                    LoadChapters(mpv);
                    DrawMarkers();
                    break;
                case PlayerEvent.CacheChanged:
                    ShowCacheSample(mpv.Cache);
                    break;
                case PlayerEvent.Playing:
                    _firstFrameAvailable = true;
                    // 上一次跳转的出画事件可能在用户仍按住方向键时到达。
                    _seekPending = _seeks.Waiting;
                    break;
            }
        }
        FinishCaptionLoads(mpv);
        mpv.ApplyClearance(_captionClearance);
        if (!FinishAngle(mpv)) return;
        if (!_ready && _firstFrameAvailable && !mpv.ReadingTracks)
        {
            if (!ConfirmVideoFrame(mpv) || !FinishPrebuffer(mpv)) return;
            _codec = DescribeVideo(mpv, ActualWidth);
            _ready = true;
            ShowFrame();
            if (_triedBackup) ShowAction($"原视频轨无画面，已切换至视频轨 {mpv.CurrentAngle?.Id}");
        }
        if (!_ready)
        {
            if (mpv.Get("paused-for-cache") == "yes") LoadingText.Text = NetworkBuffer.Waiting(mpv);
            if (Following) Room?.Report("waiting");
            return;
        }
        var duration = mpv.Number("duration", _last?.Duration ?? 0);
        var position = mpv.Number("time-pos", -1);
        var paused = mpv.Get("pause") == "yes";
        var muted = mpv.Get("mute") == "yes";
        UpdatePause(paused);
        if (!paused) CancelHeavyPreview();
        Mute.Content = muted || Volume.Value == 0 ? "\uE74F" : "\uE767";
        if (duration > 0)
        {
            bool redraw = !Timeline.IsEnabled || Math.Abs(Timeline.Maximum - duration) > .1;
            Timeline.Maximum = duration;
            Timeline.IsEnabled = mpv.Get("seekable") == "yes";
            if (redraw && Timeline.IsEnabled)
            {
                if (_skipRule != null) RefreshSegments(duration);
                DrawMarkers();
            }
        }
        RenderComments(mpv, position, paused);
        UpdatePosition(position, duration, mpv);
        UpdateDialogue(mpv);
        if (MarksPane != null) TickMoments();
        bool buffering = !(_pauseTarget ?? paused) && mpv.Get("paused-for-cache") == "yes";
        UpdateBufferHint(mpv, buffering);
        SampleFlow(mpv, position, paused, buffering);
        RefreshSignal(mpv);
        _taskbar?.Update(_seekTarget ?? position, duration, _pauseTarget ?? paused, buffering);
        ShowBuffered(mpv, position, duration);
        var rate = mpv.Number("speed", 1);
        UpdateAudioOutput(mpv, rate);
        if (Room != null)
        {
            UpdateRoom(mpv, position, duration, paused, rate);
            if (_switching || _stopping || Engine != mpv) return;
            if (Following && Room?.State is { } state) rate = state.Timeline.Rate;
        }
        var rateText = $"{rate:0.0#}×";
        if (!Equals(Rate.Content, rateText)) Rate.Content = rateText;
        UpdateMarker(position, duration, paused);
        bool ending = ShowNextUp(position, duration, paused, rate);
        UpdateReturnPoint();
        var status = buffering ? NetworkBuffer.Waiting(mpv) :
            _seekPending ? "正在定位…" : _waitMembers != null ? "等待成员就绪" :
            _skipTimer.Pending ? paused ? "跳过倒计时已暂停" : $"{_skipTimer.Seconds} 秒后跳过{_active?.Name}" :
            Looping ? paused ? "循环已暂停" : "片段循环" :
            _pausedByTimer ? "定时已暂停" :
            paused ? "已暂停" :
            RepeatCurrent && SleepStatus == null ? RepeatLabel :
            ending ?
                $"{Math.Ceiling(Math.Max(0, duration - position) / Math.Max(.1, rate))} 秒后播放{(IsLocal || FromLater ? "下一个" : "下一集")}" :
            SleepStatus ?? (Bitstream ? "功放直通" : rate != 1 ? $"正在以 {rateText} 播放" : "");
        if (PlaybackStatus.Text != status) PlaybackStatus.Text = status;
        if (Environment.TickCount64 >= _noticeUntil)
        {
            if (Environment.TickCount64 >= _nextCodecCheck)
            {
                _codec = DescribeVideo(mpv, ActualWidth);
                RefreshQuality();
                _nextCodecCheck = Environment.TickCount64 + 2000;
            }
            Info.Text = _report is { Healthy: false } ? "进度同步失败" :
                buffering ? ReadSpeed(mpv) ?? "正在缓冲…" : PlaybackSignal();
        }
        RefreshStats(mpv);
        RefreshOptions();
        if (position >= 0 && !_seekPending && (!_pausedByTimer || paused) && mpv.Get("seeking") != "yes" &&
            !(_last == null && paused && _pauseTarget == false))
        {
            UpdateTracks(mpv);
            var sample = new Sample(position, duration, paused, rate, (int)Math.Round(Volume.Value), muted, _audioIndex,
                _subIndex, (int)Math.Round(mpv.Number("sub-delay") * 1000), SleepMode, _sleepUntil);
            long now = Environment.TickCount64;
            bool send = sample.ShouldSend(_last, _reported, now - _lastReport);
            if (send) { _reported = sample; _lastReport = now; }
            _report?.Record(sample, send);
            _last = sample;
            if (IsLocal) RefreshPlayingCard(sample, buffering);
            CollectFrame(mpv, position, paused);
        }
        UpdatePictureHint();
        FlushTone(mpv);
        if (_windowBarsDue != 0 && Environment.TickCount64 >= _windowBarsDue) ApplyWindowBars();
        if (OverlayBars) UpdateControls(paused);
    }

    private void UpdateTracks(MpvEngine mpv)
    {
        string? aid = mpv.Get("aid"), sid = mpv.Get("sid");
        // 轨道列表与选择编号由内核分开发送，两者都到达后再校正上报索引。
        bool refreshed = mpv.TrackRevision != _trackRevision;
        _trackRevision = mpv.TrackRevision;
        if (aid != _aid || refreshed)
        {
            _aid = aid;
            var selected = mpv.Tracks("audio").FirstOrDefault(t => t.Selected);
            _audioIndex = selected?.Index;
        }
        string? secondary = mpv.Get("secondary-sid");
        if (sid != _sid || secondary != _secondaryId || refreshed)
        {
            _sid = sid;
            _secondaryId = secondary;
            var captions = mpv.Tracks("sub");
            var selected = captions.FirstOrDefault(t => t.Selected);
            _lastMain = PinCaption(selected);
            _lastSecondary = PinCaption(captions.FirstOrDefault(t => t.Secondary));
            SubtitleButton.Content = _lastSecondary != null ? "双字幕" : "字幕";
            _subIndex = selected == null ? -1 : selected.Index;
            var path = selected?.ExternalFile;
            if (path != null && _external.TryGetValue(path, out var index)) _subIndex = index;
        }
    }

    private static string DescribeVideo(MpvEngine mpv, double windowWidth = double.PositiveInfinity)
    {
        var width = mpv.Number("width");
        if (width <= 0) return "音频";
        var resolution = $"{width} × {mpv.Number("height")}";
        if (windowWidth < 960) return resolution;
        var codec = SignalOverview.CodecName(mpv.Get("video-format"));
        if (windowWidth < 1100) return $"{resolution}    {codec}";
        var path = mpv.Get("hwdec-current") switch
        {
            null or "" => "等待解码", "no" => "软件解码", var hw => hw.ToUpperInvariant()
        };
        return $"{resolution}    {codec}    {path}";
    }

    internal static string Clock(double seconds)
    {
        var time = TimeSpan.FromSeconds(Math.Clamp(seconds, 0, 1e10));
        return time.TotalHours >= 1 ? $"{(int)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}" : $"{time.Minutes:00}:{time.Seconds:00}";
    }

    private void Notify(string message)
    {
        Info.Text = message;
        _noticeUntil = Environment.TickCount64 + 2600;
    }

    internal async void Close()
    {
        if (_stopping) return;
        _stopping = true;
        ClearNotices();
        if (IsFloating) SetFloating(false, restoreScreen: false);
        UnbindDesktopInput();
        ReleaseSpeed();
        if (Window.GetWindow(this) is { } host) host.Deactivated -= StopHolding;
        if (Recovery.Visibility == Visibility.Visible) Error = null;
        Engine?.Command("set", "pause", "yes");
        _timer.Stop();
        _singleClick.Stop();
        CancelDrag();
        _lifetime.Cancel();
        SeekHint.IsOpen = false;
        CancelPreview();
        Controls.IsEnabled = false;
        SidePanel.IsEnabled = false;
        if (_fullscreen) FullScreen(this, new RoutedEventArgs());
        else if (OverlayBars && Window.GetWindow(this) is { } overlayHost) ExitOverlay(overlayHost);
        Visibility = Visibility.Hidden;
        RememberPosition();
        Returning?.Invoke(this);
        // 先还给用户原来的页面。保留隐藏的 HWND，待解码内核停止后再从可视树移除。
        await Task.Yield();
        try
        {
            await DetachRoomAsync();
            await _operation;
            await _releaseOnFailure;
            await StopSessionAsync();
        }
        catch (Exception) { Error ??= "未能正常结束播放。"; }
        finally
        {
            await PendingReports;
            if (_saveFailed) Error ??= "服务器未确认保存部分播放进度。";
            if (_localSaveFailed) Error ??= "未能保存部分本地播放进度，请检查本机目录权限。";
            _lifetime.Dispose();
            _finished.TrySetResult();
        }
    }

    private void RememberPosition()
    {
        if (_report == null || _localStop != null || _client == null || _target == null || _last == null) return;
        _localStop = _client.Positions.Remember(_target, _last, _completed && !_failed);
        PositionChanged?.Invoke(_localStop);
    }

    private async Task SaveLastSampleAsync(PlaybackReporter report, PlaybackPositions.Stop? saved)
    {
        try
        {
            await report.StopAsync(_completed, _failed);
            if (!report.Healthy) _saveFailed = true;
            else if (saved != null) _client!.Positions.Confirm(saved);
        }
        catch (Exception) { _saveFailed = true; }
    }

    private bool CanShareVideo(Source? next)
    {
        static bool Playlist(Source? source) => source?.Container?.Trim().ToLowerInvariant() is
            "m3u8" or "m3u" or "hls" or "mpd" or "dash";
        return _relay is { ExternalPlaylist: false, VideoError: 0 } &&
            !Playlist(_target?.Version) && !Playlist(next);
    }

    private async Task StopSessionAsync(bool keepVideo = false)
    {
        _timer.Stop();
        if (SwitchingAngle) keepVideo = false;
        _angle = null;
        if (Dialogue != null || MarksPane != null) HideSidePanel(this, new RoutedEventArgs());
        ResetMoments();
        if (RepeatCurrent) Repeat = RepeatMode.None;
        DismissMenu();
        ReleaseSpeed();
        ClearAction();
        ClearNotices();
        ClearUpcoming();
        ClearLocalStills();
        HideBufferHint();
        WaitStats.Reset();
        _rateMeter.Reset();
        var preview = _readingLocal;
        ResetFrames();
        RemoveComments();
        // 服务端停止写入与解码器关闭可以并行。即使保留视频输出，流地址和进度会话也不能沿用。
        RememberPosition();
        var local = IsLocal ? SaveLocalAsync() : Task.CompletedTask;
        if (_report != null) PendingReports = SaveLastSampleAsync(_report, _localStop);
        try
        {
            if (_pendingVideo != null)
            {
                await _pendingVideo.DisposeAsync();
                _pendingVideo = null;
            }
            if (Engine != null)
            {
                if (keepVideo && !_stopping && !_failed && _ready && Room == null && !_openingRoom &&
                    !Output.Passthrough && !Bitstream && _relay?.ExternalPlaylist != true)
                    _pendingVideo = await Engine.HandoffAsync(_completed, _lifetime.Token);
                else await Engine.DisposeAsync();
            }
        }
        finally
        {
            Engine = null;
            _report = null;
            if (preview != null) await preview;
            await local;
            await _momentWrite;
            if (_relay != null)
            {
                try { await _relay.DisposeAsync(); }
                catch (Exception) { Error ??= "本地流服务未能正常关闭。"; }
                _relay = null;
            }
        }
    }
}
