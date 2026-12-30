using System.Globalization;
using Lumora.Windows.Server;
using Lumora.Windows.Together;

namespace Lumora.Windows.Playback;

internal partial class PlayerView
{
    private RoomTimeline? _applied;
    private bool _manualAlign;
    private long _lastRoomSeek;
    private long _bufferSince;
    private long _lastCorrection;

    private void PauseForSwitch()
    {
        if (Room is { Hosting: true, Active: true } room && Engine is { } mpv && _target != null)
            room.Sync(new RoomTimeline(_target.ItemId, mpv.Number("time-pos", _last?.Position ?? 0), false, mpv.Number("speed", 1)), true);
    }

    private void UpdateRoom(MpvEngine mpv, double position, double duration, bool paused, double rate)
    {
        if (Room is not { State: { } state } room || _target == null || _stopping || _switching) return;
        long now = Environment.TickCount64;
        bool seeking = _seekPending || mpv.Get("seeking") == "yes";
        bool buffering = mpv.Get("paused-for-cache") == "yes" || position < 0;
        if (!room.Active || state.Owner == null)
        {
            if (!paused) mpv.Command("set", "pause", "yes");
            RoomView.UpdateClock("");
            return;
        }
        if (room.Hosting)
        {
            if (position >= 0 && !seeking)
                room.Sync(new RoomTimeline(_target.ItemId, position, !paused && !buffering, rate));
            CheckReadiness(room, now, paused, buffering || seeking);
            return;
        }
        RoomView.UpdateClock("");
        if (_partyItem != state.Timeline.Item)
        {
            room.Report("waiting");
            _operation = FollowItemAsync(room, state.Timeline.Item);
            return;
        }
        var next = state.Timeline;
        var eof = mpv.Get("eof-reached") == "yes";
        if (eof && duration > 0 && _last is { } last && last.Position >= duration - 1.5 && !seeking) _completed = true;
        if (!eof) _completed = false;
        if (seeking || buffering)
        {
            if (_bufferSince == 0) _bufferSince = now;
            if (now - _bufferSince > 350) room.Report(buffering ? "waiting" : "aligning");
            if (!next.Playing && !paused) mpv.Command("set", "pause", "yes");
            return;
        }
        _bufferSince = 0;
        double expected = room.Position(now);
        if (duration > 0) expected = Math.Clamp(expected, 0, Math.Max(0, duration - .04));
        double drift = expected - position;
        bool changed = _applied == null || _applied.Playing != next.Playing || _applied.Item != next.Item;
        bool exact = _manualAlign || changed || !next.Playing;
        bool canSeek = Timeline.IsEnabled && (_manualAlign || changed || now - _lastRoomSeek >= (next.Playing ? 2500 : 450));
        bool locate = canSeek && Math.Abs(drift) > (exact ? .08 : .65);
        if (locate)
        {
            _lastRoomSeek = now;
            _seekPending = mpv.Command("seek", expected.ToString("0.###", CultureInfo.InvariantCulture), "absolute+exact");
            _completed = false;
        }
        // 时间线只由房主推进。来宾短时微调音画时钟，不改用户默认倍速，不把修正值报回服务器。
        var corrected = next.Rate;
        if (!exact && !locate && next.Playing && Math.Abs(drift) is >= .10 and <= .65)
            corrected *= 1 + Math.Clamp(drift * .24, -.05, .05);
        if (Math.Abs(corrected - rate) > .002 && (exact || locate || now - _lastCorrection > 400))
        {
            mpv.SetNumber("speed", corrected);
            _lastCorrection = now;
        }
        if (next.Playing == paused && (!eof || locate))
            mpv.Command("set", "pause", next.Playing ? "no" : "yes");
        room.Report(locate || Math.Abs(drift) > .65 ? Timeline.IsEnabled ? "aligning" : "blocked" :
            (next.Playing ? paused ? "waiting" : "playing" : paused ? "ready" : "aligning"));
        _manualAlign = false;
        _applied = next;
    }

    internal static PlaybackTarget ResolveRoomTarget(MediaItem item, string requestedId)
    {
        if (item.Type is not ("Movie" or "Episode" or "Video")) throw new LibraryException("该条目不能加入一起看。");
        var version = item.MediaSources?.FirstOrDefault(s => s.ItemId == requestedId) ??
            item.MediaSources?.FirstOrDefault(s => string.IsNullOrWhiteSpace(s.ItemId) || s.ItemId == item.Id);
        if (version == null && item.MediaSources is { Length: > 0 })
            throw new LibraryException("未找到房主选择的影片版本。");
        return new PlaybackTarget(item, version);
    }

    private async Task FollowItemAsync(RoomSession room, string id)
    {
        _switching = true;
        _timer.Stop();
        DismissMenu();
        _panelRevision++;
        SidePanel.IsEnabled = Controls.IsEnabled = false;
        var token = _lifetime.Token;
        var old = Engine!;
        old.Command("set", "pause", "yes");
        var tuning = CurrentTuning(old) with { Rate = room.State!.Timeline.Rate };
        Info.Text = "正在跟随房主切换影片…";
        try
        {
            var detail = await _client!.DetailsAsync(id, token);
            if (_stopping || Room != room || room.State?.Timeline.Item != id) return;
            var target = ResolveRoomTarget(detail, id);
            await StopSessionAsync();
            if (_stopping) return;
            if (Room != room || room.State == null || Error != null) { Close(); return; }
            ResetMedia();
            PlayingPage = null;
            _partyItem = id;
            _manualAlign = true;
            _applied = null;
            BindTarget(target, room.State.Timeline.Item == id ? room.Position(Environment.TickCount64) : 0);
            UpdateQueue();
            await StartPlaybackAsync(tuning);
        }
        catch (Exception ex)
        {
            if (_stopping) return;
            room.Report("blocked");
            await DetachRoomAsync();
            if (Engine == null) Fail("无法切换到房主的影片。");
            else Notify($"已停止跟随。{LibraryClient.Error(ex)}");
        }
        finally
        {
            _switching = false;
            if (!_stopping)
            {
                SidePanel.IsEnabled = true;
                Controls.IsEnabled = _ready;
                if (Engine != null) _timer.Start();
            }
        }
    }
}
