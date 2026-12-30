using System.Windows;
using Lumora.Windows.Server;

namespace Lumora.Windows.Playback;

internal partial class PlayerView
{
    internal SeasonPage? PlayingPage { get; private set; }
    internal string? CurrentId => _target?.Item.Id;
    private SeasonPage? _visiblePage;
    private bool _switching;
    private int _panelRevision;
    private readonly Dictionary<string, string> _seen = new();
    private bool FromLater => PlayingPage?.IsLater == true;

    private void PrepareLaterQueue()
    {
        QueueLabel.Text = "清单";
        PreviousItemButton.ToolTip = "上一项（P）";
        NextItemButton.ToolTip = "下一项（N）";
        EpisodeButton.ToolTip = "稍后看清单（E）";
        AutoLabel.Text = "连续播放清单";
        System.Windows.Automation.AutomationProperties.SetName(AutoPlay, AutoLabel.Text);
        PlayingNow.Content = "定位到当前影片";
        PlayingNow.ToolTip = "定位到正在播放的影片";
        CompactQueue.Visibility = ShowSeasons.Visibility = Visibility.Collapsed;
        UpdateQueue();
    }

    private async Task LoadSeasonAsync()
    {
        var ct = _lifetime.Token;
        try
        {
            PlayingPage ??= await SeasonPage.LocateAsync(_client!, _target!.Item, ct);
            if (!ct.IsCancellationRequested) UpdateQueue();
        }
        catch (Exception)
        {
            if (!ct.IsCancellationRequested) Notify("本季选集暂不可用，仍可播放本集");
        }
    }

    private bool CanMove(int delta) => IsLocal ? delta == 1 ? NextFileIndex < FileCount :
        delta == -1 && FileIndex > 0 : CurrentId is string id && PlayingPage?.CanMove(id, delta, RepeatList) == true;

    private void UpdateQueue()
    {
        bool visible = Queue.Visibility == Visibility.Visible;
        Queue.Visibility = (PlayingPage == null && !IsLocal) || Following ? Visibility.Collapsed : Visibility.Visible;
        if (visible != (Queue.Visibility == Visibility.Visible)) AdaptPlayer();
        PreviousItemButton.IsEnabled = CanMove(-1);
        NextItemButton.IsEnabled = CanMove(1);
        MiniNext.Visibility = CanMove(1) && !RoomLocked ? Visibility.Visible : Visibility.Collapsed;
        RenderRepeat();
    }

    private void PreviousEpisode(object sender, RoutedEventArgs e) => RequestEpisode(-1);
    private void NextEpisode(object sender, RoutedEventArgs e) => RequestEpisode(1);

    private void RequestEpisode(int delta, SeasonPage? selectedPage = null, MediaItem? choice = null)
    {
        if (IsLocal) { RequestRelativeFile(delta); return; }
        if (_stopping || _switching || !_ready || PlayingPage == null || Engine == null || RoomLocked ||
            (choice == null && !CanMove(delta)) || choice?.Id == CurrentId) return;
        CancelWaiting();
        HideNotices();
        CancelDrag();
        ReleaseSpeed();
        _singleClick.Stop();
        PauseForSwitch();
        _operation = SwitchAsync(delta, selectedPage, choice);
    }

    private async Task SwitchAsync(int delta, SeasonPage? page, MediaItem? choice)
    {
        _switching = true;
        _timer.Stop();
        DismissMenu();
        _panelRevision++;
        if (!IsMini) Controls.Visibility = Visibility.Visible;
        Controls.IsEnabled = SidePanel.IsEnabled = false;
        Info.Text = FromLater ? "正在切换影片…" : "正在切换剧集…";
        Cursor = null;
        var ct = _lifetime.Token;
        var engine = Engine!;
        bool paused = _pauseTarget ?? engine.Get("pause") == "yes";
        var tuning = CurrentTuning(engine);
        if (!_completed && !paused) engine.Command("set", "pause", "yes");
        try
        {
            // 只先解析目标集的元数据。若查不到，手动切集仍可回到原视频。
            var upcoming = delta == 1 && _upcoming != null ? await _upcoming : null;
            ct.ThrowIfCancellationRequested();
            if (upcoming != null) (page, choice) = (upcoming.Page, upcoming.Item);
            else if (choice == null || page == null)
                (page, choice) = await PlayingPage!.MoveAsync(_client!, CurrentId!, delta, ct, RepeatList);
            if (choice.Id == CurrentId || page.IsLater != FromLater || page.IsLater && page != PlayingPage ||
                !page.IsLater && choice.Type != "Episode")
                throw new LibraryException("播放列表已更新，请重新选择。");
            var item = upcoming?.Item ?? await _client!.PlaybackDetailsAsync(choice.Id, ct, fresh: page.IsLater);
            ct.ThrowIfCancellationRequested();
            if (!page.Accepts(choice, item))
                throw new LibraryException("返回的影片与所选条目不符。");
            // 资料校验通过才交接视频输出。每集重新创建代理、播放会话和内核事件队列。
            await StopSessionAsync(keepVideo: CanShareVideo(item.DefaultSource));
            if (_stopping) return;
            if (Error != null) { Close(); return; }
            if (_last != null) _seen[CurrentId!] = _completed ? "已看" : $"上次看到 {Clock(_last.Position)}";
            ResetMedia();
            NewItemTimer();
            PlayingPage = page;
            BindTarget(new PlaybackTarget(item, item.DefaultSource),
                TimeSpan.FromTicks(item.ResumeTicks).TotalSeconds);
            UpdateQueue();
            if (SidePanel.IsVisible && EpisodePanel.IsVisible) RenderEpisodes(page);
            await StartPlaybackAsync(tuning);
        }
        catch (Exception ex)
        {
            if (_stopping) return;
            if (_completed || Engine == null)
            {
                Error = (FromLater ? "切换影片失败。" : "切集失败。") + LibraryClient.Error(ex);
                Close();
                return;
            }
            CheckSleepTimer(engine);
            if (!paused && !_pausedByTimer)
            {
                if (PauseWhenHidden) _minimizedPlayback = true;
                else SetPaused(engine, false);
            }
            Notify((FromLater ? "切换影片失败。" : "切集失败。") + LibraryClient.Error(ex));
            _timer.Start();
        }
        finally
        {
            _switching = false;
            if (!_stopping)
            {
                SidePanel.IsEnabled = true;
                Controls.IsEnabled = _ready;
                EpisodePager.IsEnabled = true;
                _lastMove = Environment.TickCount64;
            }
        }
    }

    private void ResetMedia()
    {
        Flow.Reset();
        if (_selectedTab == KeysTab) HideSidePanel(this, new RoutedEventArgs());
        _ready = _completed = _failed = _dragging = _seekPending = false;
        _aid = _sid = null;
        _trackRevision = -1;
        ResetCaptions();
        _audioIndex = _subIndex = null;
        _last = _reported = null;
        _active = null;
        _sourceSegments = _segments = [];
        ClearLoop(false);
        _skipTimer.ClearCountdown();
        _chapters.Clear();
        _external.Clear();
        _noticeUntil = _lastReport = _statsAt = 0;
        Chapters.Visibility = Skip.Visibility = Visibility.Collapsed;
        StopAuto.Visibility = Visibility.Collapsed;
        Timeline.IsEnabled = SeekHint.IsOpen = false;
        DrawMarkers();
        Timeline.Value = 0;
        TimeLabel.Text = "00:00  /  --:--";
        Info.Text = "正在载入…";
    }

    private void ToggleEpisodes(object sender, RoutedEventArgs e)
    {
        if (IsLocal) { ToggleFileList(); return; }
        if (PlayingPage == null || RoomLocked) return;
        if (EpisodePanel.IsVisible) { HideSidePanel(sender, e); return; }
        ShowSidePanel(true);
        RenderEpisodes(PlayingPage);
    }
}
