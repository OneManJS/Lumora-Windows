using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Lumora.Windows.Server;
using Lumora.Windows.Together;

namespace Lumora.Windows.Playback;

internal partial class PlayerView
{
    internal RoomSession? Room { get; private set; }
    private bool _openingRoom;
    private bool _roomStartPaused;
    private string? _partyItem;
    private int _unread;
    private long _waitDeadline, _stableAt;
    private string? _waitMembers;
    private bool Following => Room is { Hosting: false, State: not null };
    private bool RoomLocked => _openingRoom || Following || Room?.Reconnecting == true;

    private void ConfigureRoom()
    {
        RoomView.CreateRequested += CreateRoom;
        RoomView.LeaveRequested += LeaveRoom;
        RoomView.WaitRequested += WaitForEveryone;
        RoomView.AlignRequested += () =>
        {
            _manualAlign = true;
            RoomView.ShowHint("正在校准房间进度");
        };
    }

    internal void OpenRoomPanel()
    {
        ShowRoom();
        RoomView.ShowHint("切换影片前请先退出当前房间");
    }

    private void ToggleRoom(object sender, RoutedEventArgs e)
    {
        if (RoomView.IsVisible) { HideSidePanel(sender, e); return; }
        ShowRoom();
    }

    private void ShowRoom()
    {
        if (IsMini) SetMini(false);
        _panelRevision++;
        _unread = 0;
        SidePanel.Width = 344;
        PanelTitle.Text = "一起看";
        HideOptions();
        StatsPanel.Visibility = EpisodePanel.Visibility = Visibility.Collapsed;
        SidePanel.Visibility = Controls.Visibility = RoomView.Visibility = Visibility.Visible;
        InfoButton.Background = Brushes.Transparent;
        EpisodeButton.Foreground = Brushes.White;
        RoomView.LogScroll.ScrollToEnd();
        Cursor = null;
        RefreshRoomBadge();
    }

    private async void CreateRoom()
    {
        if (_stopping || _switching || _openingRoom || _client == null || Room != null || _target == null) return;
        if (Engine is not { } mpv || !_ready || _seekPending || mpv.Number("time-pos", -1) < 0)
        {
            RoomView.CreateStatus.Text = "请等画面加载完成后再创建房间。";
            return;
        }
        ReleaseSpeed();
        CancelRepeats();
        _openingRoom = true;
        RoomView.Create.IsEnabled = false;
        RoomView.CreateStatus.Text = "正在创建房间…";
        mpv.Command("set", "pause", "yes");
        SetRoomControls();
        try
        {
            var timeline = new RoomTimeline(_target.ItemId, mpv.Number("time-pos"), false, NormalSpeed(mpv));
            var session = await RoomSession.CreateAsync(_client, timeline, _lifetime.Token);
            if (_stopping) await session.DisposeAsync();
            else AttachRoom(session);
        }
        catch (Exception ex)
        {
            if (Room != null) await DetachRoomAsync();
            if (!_stopping) RoomView.CreateStatus.Text = LibraryClient.Error(ex);
        }
        finally
        {
            _openingRoom = false;
            if (!_stopping) { RoomView.Create.IsEnabled = true; SetRoomControls(); }
        }
    }

    internal void AttachRoom(RoomSession session, string? itemId = null)
    {
        if (session.State == null || Room != null) throw new LibraryException("当前房间已失效。");
        if (SleepStatus != null) Notify("已加入一起看，定时暂停已取消");
        CancelSleep();
        _pausedByTimer = _minimizedPlayback = false;
        _roomStartPaused = Engine == null;
        ClearLoop(false);
        _partyItem = itemId ?? _target?.ItemId;
        Room = session;
        session.Changed += RoomChanged;
        session.Chatted += OnRoomChat;
        session.Notice += RoomView.ShowHint;
        session.Closed += RoomClosed;
        _timer.Interval = TimeSpan.FromMilliseconds(100);
        _manualAlign = true;
        _lastRoomSeek = -5000;
        _applied = null;
        RoomView.Bind(session);
        ShowRoom();
        RoomChanged();
    }

    private void OnRoomChat(RoomMessage message)
    {
        RoomView.Append(message);
        if (RoomView.IsVisible || message.Sender.Id == Room?.State?.Me) return;
        _unread++;
        RefreshRoomBadge();
        if (RoomView.MutePreview.IsChecked != true)
            Notify($"{message.Sender.Name}  ·  {message.Text.ReplaceLineEndings(" ")}");
    }

    private void RefreshRoomBadge()
    {
        PartyLabel.Text = Room?.State == null ? "一起看" : Room.Reconnecting ? "重连中" :
            _unread > 0 ? $"新消息 {_unread}" : $"一起看  {Room.State.Members.Length}";
        PartyButton.Foreground = Room == null ? Brushes.White : (Brush)FindResource("Accent");
    }

    private void RoomChanged()
    {
        if (_stopping || Room?.State is not { } state) return;
        if (Room.Reconnecting || state.Owner == null)
        {
            Engine?.Command("set", "pause", "yes");
            _manualAlign = true;
            CancelWaiting();
        }
        if (_waitMembers != null && _waitMembers != MemberKey(state)) CancelWaiting();
        SetRoomControls();
        RefreshRoomBadge();
        RoomView.RefreshRoom();
    }

    private void SetRoomControls()
    {
        if (_ready && _skipRule != null && (Room == null && !_openingRoom || _segments != _sourceSegments))
        {
            RefreshSegments(Timeline.Maximum);
            UpdateMarker(PlaybackPosition, Timeline.Maximum, true);
            DrawMarkers();
        }
        bool enabled = !RoomLocked;
        MiniPlay.IsEnabled = enabled && _ready;
        MiniRail.IsHitTestVisible = enabled;
        MiniPlay.ToolTip = enabled ? "播放或暂停" : "进度由房主控制";
        Queue.IsEnabled = Rate.IsEnabled = PlayButton.IsEnabled = BackTen.IsEnabled = AheadTen.IsEnabled =
            Chapters.IsEnabled = Skip.IsEnabled = Timeline.IsHitTestVisible = enabled;
        PlayButton.ToolTip = enabled ? "播放 / 暂停（空格）" : "进度由房主控制";
        UpdateVersions();
        UpdateQueue();
    }

    private async void RoomClosed(string reason)
    {
        Engine?.Command("set", "pause", "yes");
        await DetachRoomAsync(reason);
        if (!_stopping) { ShowRoom(); Notify(reason); }
    }

    private async void LeaveRoom()
    {
        if (_switching || Room == null) return;
        if (Following) Engine?.Command("set", "pause", "yes");
        await DetachRoomAsync();
        if (!_stopping) HideSidePanel(this, new RoutedEventArgs());
    }

    private async Task DetachRoomAsync(string? reason = null)
    {
        var session = Room;
        if (session == null) return;
        CancelWaiting();
        session.Changed -= RoomChanged;
        session.Chatted -= OnRoomChat;
        session.Notice -= RoomView.ShowHint;
        session.Closed -= RoomClosed;
        Room = null;
        _partyItem = null;
        _unread = 0;
        _noticeUntil = 0;
        Info.Text = "";
        _timer.Interval = TimeSpan.FromMilliseconds(80);
        RoomView.Bind(null, reason);
        if (!_stopping)
        {
            if (_applied != null) Engine?.SetNumber("speed", _applied.Rate);
            Engine?.Command("set", "keep-open", "no");
            SetRoomControls();
            RefreshRoomBadge();
            if (PlayingPage == null && _target?.Item.Type == "Episode" && !_switching) _ = LoadSeasonAsync();
        }
        await session.DisposeAsync();
    }

    private static string MemberKey(RoomState state) => string.Join(",", state.Members.Select(m => m.Id));

    private void CancelWaiting()
    {
        _waitDeadline = _stableAt = 0;
        _waitMembers = null;
        RoomView.UpdateClock("");
    }

    private void WaitForEveryone()
    {
        if (_waitDeadline != 0) { CancelWaiting(); return; }
        if (Room is not { Hosting: true, Active: true, State: { } state } || state.Members.Length < 2 || Engine == null) return;
        Engine.Command("set", "pause", "yes");
        _waitMembers = MemberKey(state);
        _waitDeadline = Environment.TickCount64 + 60000;
        _stableAt = 0;
        RoomView.UpdateClock("取消等待  ·  60 秒");
    }

    private void CheckReadiness(RoomSession room, long now, bool paused, bool buffering)
    {
        if (_waitDeadline == 0) { RoomView.UpdateClock(""); return; }
        if (now >= _waitDeadline || !room.Active || room.State is not { } state || !paused && _waitDeadline - now < 59400)
        {
            if (now >= _waitDeadline) RoomView.ShowHint("仍有成员未就绪，已取消等待。");
            CancelWaiting();
            return;
        }
        RoomView.UpdateClock($"取消等待  ·  {(_waitDeadline - now + 999) / 1000} 秒");
        bool ready = paused && !buffering && !state.Timeline.Playing && state.Timeline.Item == _target?.ItemId &&
            Math.Abs(state.Timeline.Position - Timeline.Value) < .08 && state.Members.Length > 1 &&
            state.Members.Where(m => !m.Host).All(m => room.Statuses.GetValueOrDefault(m.Id) == "ready");
        if (!ready) { _stableAt = 0; return; }
        if (_stableAt == 0) _stableAt = now;
        if (now - _stableAt < 600) return;
        CancelWaiting();
        Engine?.Command("set", "pause", "no");
    }
}
