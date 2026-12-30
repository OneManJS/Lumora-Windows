using System.Windows;
using Lumora.Windows.Server;

namespace Lumora.Windows.Playback;

internal partial class PlayerView
{
    private sealed record Upcoming(SeasonPage Page, MediaItem Item);
    private Task<Upcoming?>? _upcoming;
    private CancellationTokenSource? _nextRequest;

    // 短预告片也应先安静播放大部分内容，避免一开播就出现下一项。
    internal static double PreviewTail(double duration) =>
        double.IsFinite(duration) && duration > 0 ? Math.Min(15, duration / 4) : 0;

    private bool ShowNextUp(double position, double duration, bool paused, double rate)
    {
        var tail = PreviewTail(duration);
        bool ending = !Looping && !RepeatCurrent && !StopAfterItem && tail > 0 && position >= duration - tail &&
            AutoPlay.IsChecked == true && CanMove(1) && !RoomLocked && !_switching;
        UpdateNextNotice(ending, position, duration, paused, rate);
        bool show = ending && !_seekPending && !_dragging && NextNotice?.Open != true;
        var visible = show ? Visibility.Visible : Visibility.Collapsed;
        if (StopAuto.Visibility != visible)
        {
            StopAuto.Visibility = visible;
            AdaptPlayer();
        }
        if (!ending)
        {
            ClearUpcoming();
            return false;
        }
        if (!_seekPending && !_dragging && !paused && _upcoming == null && _client != null &&
            CurrentId is { } id && PlayingPage is { IsLater: false })
        {
            _nextRequest = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            _upcoming = ReadUpcomingAsync(_client, PlayingPage, id, _nextRequest.Token, RepeatList);
        }
        return show;
    }

    private static async Task<Upcoming?> ReadUpcomingAsync(LibraryClient client, SeasonPage page,
        string id, CancellationToken ct, bool repeat)
    {
        try
        {
            // 只预取下一集的描述。未到片尾不打开媒体、不启动第二个解码器、不上报观看。
            var (nextPage, nextItem) = await page.MoveAsync(client, id, 1, ct, repeat);
            if (nextItem.Type != "Episode" || nextItem.Id == id) return null;
            var detail = await client.PlaybackDetailsAsync(nextItem.Id, ct);
            return nextPage.Accepts(nextItem, detail) ? new Upcoming(nextPage, detail) : null;
        }
        catch (Exception) { return null; } // 用户切换时仍会按正常流程重试，并显示当时的错误。
    }

    private void ClearUpcoming()
    {
        NextNotice?.Hide();
        if (_noticeItem != null || _noticeFile != null) ClearNextArt();
        _nextRequest?.Cancel();
        _nextRequest?.Dispose();
        _nextRequest = null;
        _upcoming = null;
    }

    private void CancelAutoPlay(object sender, RoutedEventArgs e)
    {
        if (_switching || _stopping || sender == NextNotice?.CancelNext && NextNotice?.Showing != true) return;
        AutoPlay.IsChecked = false;
        StopAuto.Visibility = Visibility.Collapsed;
        ClearUpcoming();
        AdaptPlayer();
        ShowAction("已取消本次连播");
    }
}
