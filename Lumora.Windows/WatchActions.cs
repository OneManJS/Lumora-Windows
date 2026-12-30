using System.Windows;
using System.Windows.Controls;
using Lumora.Windows.Server;

namespace Lumora.Windows;

public partial class MainWindow
{
    private UIElement? _watchFocus;
    private long _watchRevision;

    private bool IsPlayingGroup(MediaItem item) =>
        ActivePlayer?.Target is { } target && (PlayingResume(item.Id) ||
            target.Item.MediaSources?.Any(s => s.ItemId == item.Id) == true ||
            item.MediaSources?.Any(s => s.ItemId == target.ItemId) == true);

    private void AddWatchActions(ContextMenu menu, Button origin, MediaItem item, CancellationToken ct)
    {
        if (item.Type is not ("Movie" or "Video" or "Episode")) return;
        void Add(string label, bool played)
        {
            var choice = new MenuItem { Header = label };
            menu.Opened += (_, _) => choice.IsEnabled = !IsPlayingGroup(item) && _resumeWrite == null;
            choice.Click += (_, _) =>
            {
                if (ct.IsCancellationRequested || !origin.IsVisible || !origin.IsEnabled) return;
                if (origin is PosterCard card && (card.Item.Id != item.Id || card.Item.UserData != item.UserData)) return;
                AskWatch(origin, item, played);
            };
            menu.Items.Add(choice);
        }
        if (item.UserData?.Played == true) Add("标为未看", false);
        else
        {
            Add("标为已看", true);
            if (item.ResumeTicks > 0) Add("清空观看进度", false);
        }
    }

    private void AskWatch(Button origin, MediaItem item, bool played)
    {
        if (Client is not { } client || _page == null || _quitting || WatchLayer.Content != null ||
            item.Type is not ("Movie" or "Video" or "Episode") || !origin.IsVisible) return;
        if (IsPlayingGroup(item)) { ShowNotice("请先结束这部影片的播放"); return; }
        if (_resumeWrite != null) { ShowNotice("请等继续观看更新完成"); return; }
        var ct = _page.Token;
        var prompt = new WatchPrompt(item, played);
        _watchFocus = origin;
        if (_cardMenu != null) _cardMenu.IsOpen = false;
        CloseHints();
        prompt.Dismiss.Click += (_, _) =>
        {
            if (prompt == WatchLayer.Content && !prompt.Busy) CloseWatchPrompt();
        };
        prompt.Confirm.Click += async (_, _) =>
        {
            if (prompt == WatchLayer.Content && !prompt.Busy) await ConfirmWatchAsync(client, prompt, ct);
        };
        prompt.Loaded += (_, _) => { if (WatchLayer.Content == prompt) prompt.Dismiss.Focus(); };
        WatchLayer.Content = prompt;
        WatchLayer.Visibility = Visibility.Visible;
    }

    private void CloseWatchPrompt()
    {
        if (WatchLayer.Content == null) return;
        WatchLayer.Visibility = Visibility.Collapsed;
        WatchLayer.Content = null;
        if (_watchFocus is { IsVisible: true, IsEnabled: true } button) button.Focus();
        _watchFocus = null;
    }

    private async Task ConfirmWatchAsync(LibraryClient client, WatchPrompt prompt, CancellationToken ct)
    {
        bool Current() => !ct.IsCancellationRequested && !_quitting && Client == client && WatchLayer.Content == prompt;
        if (!Current()) return;
        var item = prompt.Item;
        bool played = prompt.MarkPlayed;
        prompt.Update(null, "正在核对服务器进度…", true);
        try
        {
            await Task.WhenAll(_players.Where(p => p.IsStopping).Select(p => p.Finished)).WaitAsync(ct);
            if (!Current()) return;
            var latest = await client.ReadWatchAsync(item.Id, ct);
            if (!Current()) return;
            if (IsPlayingGroup(item))
            {
                prompt.Update(null, "该影片正在播放，请先结束播放。", false);
                return;
            }
            bool same = latest.Played == played && (played ||
                latest.PlaybackPositionTicks == 0 && latest.PlayCount == 0);
            if (!same)
            {
                var expected = prompt.Snapshot;
                if (latest.Played != expected.Played || latest.PlayCount != expected.PlayCount ||
                    latest.PlaybackPositionTicks != expected.PlaybackPositionTicks)
                {
                    // 其他设备的进度可能已变化。更新提示，不能用旧卡片直接清除刚写入的观看数据。
                    var change = latest.PlayCount != expected.PlayCount ? "播放次数" :
                        latest.Played != expected.Played ? "观看状态" : "观看进度";
                    prompt.Update(latest.Watch, $"{change}已更新，请核对后再次确认。", false);
                    prompt.Dismiss.Focus();
                    return;
                }
                prompt.Update(null, "正在保存…", true);
                latest = await client.ChangeWatchAsync(item, played, ct);
                if (!Current()) return;
            }
            CloseWatchPrompt();
            await ApplyWatchAsync(client, item, latest.Watch, ct);
        }
        catch (Exception ex)
        {
            // 回包丢失时不自动重放标记。再次确认会先读取服务器状态。
            if (Current()) prompt.Update(null, LibraryClient.Error(ex), false);
        }
    }

    private async Task ApplyWatchAsync(LibraryClient client, MediaItem item, WatchState state, CancellationToken ct)
    {
        _watchRevision++;
        client.Recent.Clear();
        client.Positions.Discard(item);
        _pages.Clear();
        if (_hiddenResume?.Id == item.Id) ClearResumeUndo();
        UpdateProgress(item.Id, state);
        for (int i = 0; i < _trail.Count; i++)
            if (_trail[i].Item is { } previous && previous.Id == item.Id)
                _trail[i] = (previous with { UserData = state }, _trail[i].Offset);
        if (SubPage.Content != null)
        {
            _libraryChanged = true;
            return;
        }
        if (_view == Home) await ResumeAsync(client, ct);
        else if (_view.Shelf == Shelf.Resume || _view.Played.HasValue)
        {
            var view = _view.Offset > 0 && Cards.Children.Count == 1 && !Next.IsEnabled
                ? _view with { Offset = Math.Max(0, _view.Offset - LibraryClient.PageSize) } : _view;
            await NavigateAsync(view, false, ListScroll.VerticalOffset, ShelfScroll.HorizontalOffset, _visiblePages);
        }
    }
}
