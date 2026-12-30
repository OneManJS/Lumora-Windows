using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Lumora.Windows.Playback;
using Lumora.Windows.Server;
using Lumora.Windows.Together;

namespace Lumora.Windows;

public partial class MainWindow
{
    private readonly DispatcherTimer _noticeTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private readonly List<(MediaItem? Item, double Offset)> _trail = [];
    private CancellationTokenSource? _selection;
    private bool _libraryChanged;

    private void RememberPage() =>
        _stack.Push((_view, ListScroll.VerticalOffset, ShelfScroll.HorizontalOffset, _series, _visiblePages));

    private Task ReloadLibraryAsync()
    {
        _pages.Clear();
        return NavigateAsync(_view, false, ListScroll.VerticalOffset, ShelfScroll.HorizontalOffset, _visiblePages);
    }

    private void ShowError(Exception ex) => ShowNotice(LibraryClient.Error(ex));

    private void ShowNotice(string text)
    {
        _noticeTimer.Stop();
        Notice.Text = text;
        Toast.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (text.Length != 0) _noticeTimer.Start();
    }

    private void RestoreHeading()
    {
        Heading.Text = _view.Shelf is Shelf.Seasons or Shelf.Episodes ? "剧集详情" : _view.Title;
        Heading.ToolTip = _view.Title;
        Back.Visibility = _stack.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void CancelSelection()
    {
        _selection?.Cancel();
        _selection = null;
    }

    private void ShowSubPage(FrameworkElement pane, string title, bool remember = true)
    {
        CloseHints();
        CancelSelection();
        if (remember && SubPage.Content is DetailPane or RoomLobby)
        {
            if (_trail.Count == 10) _trail.RemoveAt(0);
            _trail.Add(SubPage.Content is DetailPane previous ?
                (previous.Item, previous.Scroll.VerticalOffset) : (null, 0));
        }
        if (SubPage.Content is IDisposable old) old.Dispose();
        LibraryBody.Visibility = Visibility.Hidden;
        SubPage.Content = pane;
        SubPage.Visibility = Back.Visibility = Visibility.Visible;
        Heading.Text = title;
        Heading.ToolTip = title;
        RefreshButton.Visibility = pane is SettingsPane or RoomLobby ? Visibility.Hidden : Visibility.Visible;
        Highlight();
        UpdateBar();
    }

    private void ClearSubPage()
    {
        CancelSelection();
        _trail.Clear();
        _libraryChanged = false;
        if (SubPage.Content is IDisposable pane) pane.Dispose();
        SubPage.Content = null;
        SubPage.Visibility = Visibility.Collapsed;
        RefreshButton.Visibility = Visibility.Visible;
        LibraryBody.Visibility = Visibility.Visible;
        RestoreHeading();
        Highlight();
        UpdateBar();
    }

    private void OpenDetail(LibraryClient client, MediaItem item, ImageSource? art, bool remember = true, double offset = 0, bool refresh = true)
    {
        var pane = new DetailPane(client, item, art, _viewer.PosterWidth, PlayDetail, OpenItem, ShowError,
            () => { _libraryChanged = true; _pages.Clear(); });
        pane.TogetherButton.Click += (_, _) => CreateWatchParty(pane);
        BindLaterButton(pane);
        pane.Watched.Click += (_, _) =>
        {
            if (pane == SubPage.Content && pane.HasDetails)
                AskWatch(pane.Watched, pane.Item, pane.Item.UserData?.Played != true);
        };
        _ = new CatalogScrolling(pane.Scroll);
        pane.Scroll.ScrollChanged += (_, args) => { if (args.VerticalChange != 0) UpdateHeaderBackground(); };
        ShowSubPage(pane, item.Type == "Episode" ? "单集详情" : "影片详情", remember);
        pane.Prepare(refresh);
        if (offset > 0) pane.Scroll.ScrollToVerticalOffset(offset);
    }

    private async Task SelectAsync(MediaItem item, PosterCard? card = null, bool direct = false, bool remember = true, bool restart = false)
    {
        if (Client is not { } client || _page == null || _selection != null) return;
        if (item.Type == "Season" || (item.Type == "Series" && !direct))
        {
            RememberPage();
            if (item.Type == "Series") _series = item;
            var next = item.Type == "Series" ? new View(Shelf.Seasons, item.Name, item.Id) :
                new View(Shelf.Episodes, item.Name, _view.Id ?? item.SeriesId, item.Id);
            await NavigateAsync(next, false);
            return;
        }
        ShowNotice("");
        if (direct)
        {
            await PlaySelectionAsync(client, item, null, restart);
            return;
        }
        card ??= Cards.Children.OfType<PosterCard>().FirstOrDefault(c => c.Item.Id == item.Id);
        OpenDetail(client, item, card?.Image.Source, remember);
    }

    private async void PlayDetail(DetailPane pane)
    {
        if (Client == null || pane != SubPage.Content) return;
        CancelSelection();
        try { await PlaySelectionAsync(Client, pane.Item, pane); }
        catch (Exception ex) { ShowError(ex); }
    }

    internal PlayerView CreatePlayer(LibraryClient client, MediaItem item, DetailPane? pane, SeasonPage? queue = null)
    {
        double start = pane?.FromBeginning == true ? 0 :
            pane?.StartPosition ?? TimeSpan.FromTicks(item.ResumeTicks).TotalSeconds;
        var source = pane?.SelectedSource ?? item.DefaultSource;
        var page = _view.Shelf == Shelf.Episodes && item.Type == "Episode" ? new SeasonPage(_view,
            Cards.Children.OfType<PosterCard>().Select(c => c.Item).ToArray(), Next.IsEnabled) : null;
        var player = TakePlayer(client, new PlaybackTarget(item, source), start, queue ?? page);
        player.ApplySettings(_viewer, pane?.SelectedAudio, pane?.SelectedSubtitle, pane?.SubtitlesOff == true);
        return player;
    }

    private async Task PlaySelectionAsync(LibraryClient client, MediaItem item, DetailPane? pane, bool restart = false,
        bool continuous = false)
    {
        if (!CanStartPlayback()) return;
        var queue = pane == null ? LaterQueue(item) : null;
        var player = CreatePlayer(client, item, pane, queue);
        if (queue != null) player.AutoPlay.IsChecked = continuous;
        if (pane == null || !pane.HasDetails)
        {
            player.ResolveTarget = async ct =>
            {
                if (pane == null)
                {
                    var pick = item.Type == "Series" ? await client.PickEpisodeAsync(item, ct) : item;
                    var detail = await client.PlaybackDetailsAsync(pick.Id, ct, fresh: queue != null);
                    if (!string.Equals(detail.Id, pick.Id, StringComparison.OrdinalIgnoreCase) ||
                        queue != null && !queue.Accepts(pick, detail))
                        throw new LibraryException("片源与所选影片不匹配，请刷新媒体库。");
                    return detail;
                }
                if (!await pane.EnsureDetailsAsync().WaitAsync(ct)) throw new LibraryException("无法读取当前片源，请重试。");
                return pane.Item;
            };
            player.RestartRequested = restart || pane?.FromBeginning == true;
        }
        await PresentAsync(player);
    }

    private async void GoBack(object sender, RoutedEventArgs e)
    {
        CancelSelection();
        if (SubPage.Content != null)
        {
            if (_trail.Count > 0 && Client != null)
            {
                var (item, offset) = _trail[^1];
                _trail.RemoveAt(_trail.Count - 1);
                if (item != null) OpenDetail(Client, item, null, false, offset, false);
                else ShowLobby(Client, false);
            }
            else if (_libraryChanged) await ReloadLibraryAsync();
            else ClearSubPage();
        }
        else if (_stack.TryPop(out var previous))
        {
            if (_series?.Id != previous.Series?.Id) _series = previous.Series;
            await NavigateAsync(previous.Page, false, previous.Scroll, previous.Left, previous.Pages);
        }
    }

    private async Task RefreshPageAsync()
    {
        Client?.Recent.Clear();
        if (SubPage.Content is DetailPane pane) await SelectAsync(pane.Item, remember: false);
        else if (SubPage.Content == null) await ReloadLibraryAsync();
    }
}
