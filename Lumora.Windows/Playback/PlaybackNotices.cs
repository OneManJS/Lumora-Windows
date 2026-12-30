using System.IO;
using System.Windows;
using Lumora.Windows.Server;

namespace Lumora.Windows.Playback;

internal partial class PlayerView
{
    private sealed record ReturnPoint(double Position, bool Restart, long Until);
    private ReturnPoint? _returnPoint;
    private bool _resumeHint;
    private long _movingUntil;
    private CancellationTokenSource? _noticeArt;
    private string? _noticeItem;
    private LocalEntry? _noticeFile;
    internal PlaybackNotice? JumpNotice { get; private set; }
    internal PlaybackNotice? NextNotice { get; private set; }

    private bool CanPresentNotice => _ready && !_stopping && !_switching && !IsMini && !Looping && !ControlsLocked &&
        !_dragging && !_seekPending && _picturePress == null && !SeekHint.IsOpen && _openMenu == null &&
        Room == null && !_openingRoom && !SidePanel.IsVisible && _inputWindow?.WindowState != WindowState.Minimized &&
        Environment.TickCount64 >= _movingUntil;

    private void HideNotices()
    {
        JumpNotice?.Hide();
        NextNotice?.Hide();
    }

    private void MoveNotices(object? sender, EventArgs e)
    {
        // Popup 属于独立窗口，不跟随宿主移动。移动时收起，窗口稳定后重新按视频区域定位。
        _movingUntil = Environment.TickCount64 + 120;
        HideNotices();
    }

    private void ClearNotices()
    {
        _returnPoint = null;
        _resumeHint = false;
        HideNotices();
        ClearNextArt();
    }

    private void RememberJump(double start, double target, bool skip)
    {
        _resumeHint = false;
        _returnPoint = null;
        JumpNotice?.Hide();
        if (Room != null || _openingRoom || Looping || !double.IsFinite(start) || start < 0 ||
            Math.Abs(target - start) < (skip ? .25 : target == 0 ? 3 : 30)) return;
        _returnPoint = new(start, false, Environment.TickCount64 + 7000);
    }

    private void UpdateReturnPoint()
    {
        if (_resumeHint && Timeline.IsEnabled)
        {
            _resumeHint = false;
            if (_start >= 3 && _start < Timeline.Maximum && !RestartRequested && Room == null && !_openingRoom)
                _returnPoint = new(0, true, Environment.TickCount64 + 7000);
        }
        if (_returnPoint is not { } point) return;
        if (Environment.TickCount64 >= point.Until || Room != null || _openingRoom || Looping)
        {
            _returnPoint = null;
            JumpNotice?.Hide();
            return;
        }
        if (!CanPresentNotice || !Timeline.IsEnabled)
        {
            JumpNotice?.Hide();
            return;
        }
        if (JumpNotice == null)
        {
            JumpNotice = new PlaybackNotice(VideoArea, false);
            JumpNotice.Act.Click += (_, _) => UseReturnPoint(false);
            JumpNotice.Dismiss.Click += (_, _) => { _returnPoint = null; JumpNotice.Hide(); };
        }
        var note = point.Restart ? $"已续播至 {Clock(_start)}" : $"跳转前  {Clock(point.Position)}";
        if (JumpNotice.Note.Text != note)
        {
            JumpNotice.Note.Text = note;
            JumpNotice.Act.Content = point.Restart ? "从头播放" : "返回原处";
            JumpNotice.Act.ToolTip = point.Restart ? "回到开头（Home）" : "撤销跳转（Ctrl+Z）";
        }
        JumpNotice.Present(VideoArea, OverlayBars, _inputWindow?.IsActive == true);
    }

    internal bool UseReturnPoint(bool undoOnly)
    {
        if (_returnPoint is not { } point || point.Restart && undoOnly || Environment.TickCount64 >= point.Until ||
            !Timeline.IsEnabled || !_ready || _switching || _stopping || _dragging || Room != null || _openingRoom ||
            Looping || _seekPending) return false;
        _returnPoint = null;
        JumpNotice?.Hide();
        // 从头看之后仍能撤销一次，执行撤销本身不会再生成下一条提示。
        Seek(point.Position, remember: point.Restart);
        return true;
    }

    private void UpdateNextNotice(bool ending, double position, double duration, bool paused, double rate)
    {
        if (!ending || !CanPresentNotice)
        {
            NextNotice?.Hide();
            return;
        }
        if (NextNotice == null)
        {
            NextNotice = new PlaybackNotice(VideoArea, true);
            NextNotice.Act.Click += PlayUpcoming;
            NextNotice.CancelNext.Click += CancelAutoPlay;
        }
        if (IsLocal)
        {
            var next = _files[NextFileIndex];
            if (_noticeFile != next)
            {
                _noticeFile = next;
                NextNotice.Title.Text = Path.GetFileName(next.Path);
                NextNotice.Badge.Text = $"下一个   ·   {NextFileIndex + 1} / {FileCount}";
            }
        }
        else
        {
            var item = UpcomingItem();
            var id = item?.Id ?? "";
            if (_noticeItem != id)
            {
                ClearNextArt();
                _noticeItem = id;
                NextNotice.Badge.Text = FromLater ? $"下一项   ·   {PlayingPage!.IndexOf(id) + 1} / {PlayingPage.Items.Length}" :
                    item?.IndexNumber is int n ? $"下一集   ·   第 {n} 集" : "下一集";
                NextNotice.Title.Text = item?.Name ?? PlayingPage?.View.Title ?? "连续播放本季";
                if (item?.ImageTag is { Length: > 0 } && _client != null)
                {
                    _noticeArt = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
                    _ = ReadNoticeArtAsync(_client, item, _noticeArt.Token);
                }
            }
        }
        double remaining = Math.Max(0, duration - position);
        var note = paused ? "已暂停" : Engine?.Get("paused-for-cache") == "yes" ? "正在缓冲" :
            _skipTimer.Pending ? "即将跳过片尾" : $"{Math.Max(1, Math.Ceiling(remaining / Math.Max(.1, rate)))} 秒后播放";
        if (NextNotice.Note.Text != note) NextNotice.Note.Text = note;
        NextNotice.Present(VideoArea, OverlayBars, _inputWindow?.IsActive == true, remaining / PreviewTail(duration));
    }

    private MediaItem? UpcomingItem()
    {
        if (_upcoming is { IsCompletedSuccessfully: true, Result: { } loaded }) return loaded.Item;
        if (PlayingPage == null || CurrentId == null) return null;
        int index = PlayingPage.IndexOf(CurrentId);
        if (RepeatList && index == PlayingPage.Items.Length - 1 && index > 0 &&
            !PlayingPage.HasMore && PlayingPage.View.Offset == 0) return PlayingPage.Items[0];
        return index >= 0 && index + 1 < PlayingPage.Items.Length ? PlayingPage.Items[index + 1] : null;
    }

    private async Task ReadNoticeArtAsync(LibraryClient client, MediaItem item, CancellationToken ct)
    {
        try
        {
            await Task.Delay(180, ct);
            var image = await PosterCard.LoadImageAsync(client, item, ct);
            if (!ct.IsCancellationRequested && !_stopping && _noticeItem == item.Id && NextNotice != null)
                NextNotice.Artwork.Source = image;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    private void ClearNextArt()
    {
        _noticeArt?.Cancel();
        _noticeArt?.Dispose();
        _noticeArt = null;
        _noticeItem = null;
        _noticeFile = null;
        if (NextNotice?.Artwork.Source != null) NextNotice.Artwork.Source = null;
    }

    private void PlayUpcoming(object sender, RoutedEventArgs e)
    {
        if (NextNotice?.Showing != true || !CanPresentNotice || AutoPlay.IsChecked != true || StopAfterItem ||
            !CanMove(1) || RoomLocked) return;
        if (IsLocal)
        {
            if (_noticeFile != null && _files[NextFileIndex] == _noticeFile)
                RequestFile(_noticeFile, playNow: true);
            return;
        }
        if ((_noticeItem ?? "") == (UpcomingItem()?.Id ?? "")) RequestEpisode(1);
    }
}
