using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using Lumora.Windows.Playback;
using Lumora.Windows.Server;

namespace Lumora.Windows;

public partial class MainWindow
{
    internal PlayerView? ActivePlayer { get; private set; }
    private readonly HashSet<PlayerView> _players = [];
    private bool _quitting;
    private long _playRevision;
    private PlayerView? _sparePlayer;

    private void PreparePlayerControls()
    {
        // 只在界面空闲时预排版一套控件。此时没有原生窗口、媒体请求或解码器。
        var client = Client;
        if (client == null || _sparePlayer != null) return;
        _ = Dispatcher.InvokeAsync(() =>
        {
            if (client != Client || _quitting || _lifetime.IsCancellationRequested ||
                ActivePlayer != null || _sparePlayer != null || !Catalog.IsEnabled) return;
            _sparePlayer = new PlayerView(client);
            _sparePlayer.AllowMini();
            _sparePlayer.Measure(RenderSize);
        }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }

    private PlayerView TakePlayer(LibraryClient client, PlaybackTarget target, double start, SeasonPage? page = null)
    {
        var player = client == Client ? _sparePlayer : null;
        if (player == null) player = new PlayerView(client, target, start, page);
        else
        {
            _sparePlayer = null;
            player.Prepare(target, start, page);
        }
        if (client == Client && _viewer.RememberTracks) player.Memory = _tracks;
        if (client == Client) player.MomentStore = _libraryMarks;
        return player;
    }

    internal Task DrainPlayersAsync() => Task.WhenAll(_players.Select(p => p.Finished));

    private async void StopPlayersBeforeClosing(object? sender, CancelEventArgs e)
    {
        if (_players.All(p => p.Finished.IsCompleted)) return;
        e.Cancel = true;
        if (_quitting) return;
        _quitting = true;
        ActivePlayer?.Close();
        Hide();
        await DrainPlayersAsync();
        Close();
    }

    private bool CanStartPlayback()
    {
        if (_quitting) return false;
        if (ActivePlayer == null) return true;
        if (!ActivePlayer.IsDocked) return false;
        if (ActivePlayer.Room != null)
        {
            ActivePlayer.SetMini(false);
            ActivePlayer.OpenRoomPanel();
            return false;
        }
        ActivePlayer.Close();
        return true;
    }

    private void AllowBrowsing(bool browsing)
    {
        Catalog.IsHitTestVisible = Welcome.IsHitTestVisible = GuestSettings.IsHitTestVisible = browsing;
        LoginButton.IsDefault = browsing;
        if (browsing)
        {
            _listArt?.Update();
            Catalog.ClearValue(KeyboardNavigation.TabNavigationProperty);
            Welcome.ClearValue(KeyboardNavigation.TabNavigationProperty);
        }
        else
        {
            KeyboardNavigation.SetTabNavigation(Catalog, KeyboardNavigationMode.None);
            KeyboardNavigation.SetTabNavigation(Welcome, KeyboardNavigationMode.None);
        }
    }

    internal async Task PresentAsync(PlayerView player)
    {
        if (_quitting || ActivePlayer != null) return;
        _motion.Stop();
        CloseHints();
        var revision = ++_playRevision;
        var watchRevision = _watchRevision;
        var before = Keyboard.FocusedElement as UIElement;
        var previousTitle = Title;
        var previousTop = Topmost;
        var client = Client;
        var origin = _page;
        // 快速换片（包括小窗换片）时，上一场播放可能尚在后台保存。
        if (_players.Count != 0)
        {
            player.PendingReports = DrainPlayersAsync();
            if (player.IsLocal)
                player.PreviousLocal = Task.WhenAll(_players.Where(p => p.IsLocal && p.IsStopping).Select(p => p.Finished));
        }
        _players.Add(player);
        ActivePlayer = player;
        AllowBrowsing(false);
        if (Client != null)
        {
            player.AllowMini();
            player.MiniChanged += AllowBrowsing;
        }
        if (player.Target?.Item is { } item)
        {
            var poster = Cards.Children.OfType<PosterCard>().FirstOrDefault(p => p.Item.Id == item.Id);
            player.Loading.Artwork = SubPage.Content is DetailPane pane && pane.Item.Id == item.Id ?
                pane.Backdrop.ImageSource ?? pane.Poster.ImageSource : _features.Length > 0 && _features[_feature].Id == item.Id ?
                Landscape.ImageSource ?? FeaturePoster.ImageSource : poster?.Image.Source;
        }
        player.Returning += Return;
        player.PositionChanged += UpdateLocal;
        TheaterLayer.Children.Add(player);
        try
        {
            await player.Finished;
        }
        finally
        {
            player.Returning -= Return;
            player.PositionChanged -= UpdateLocal;
            player.MiniChanged -= AllowBrowsing;
            TheaterLayer.Children.Remove(player);
            _players.Remove(player);
        }
        if (_quitting || revision != _playRevision || _lifetime.IsCancellationRequested || client != Client) return;
        if (player.Error != null && !player.Silent)
        {
            if (Client != null) ShowNotice(player.Error);
            else Welcome.LocalNotice(player.Error);
        }
        if (client == null || origin == null || origin != _page || player.Target == null ||
            player.LastSample == null || player.SaveFailed) return;
        var ct = origin.Token;
        var id = player.Target.Item.Id;
        try
        {
            // 停止上报完成后只复核正在看的条目，原有滚动位置、图片和选择均留在页面内。
            // 拾光按版本组共享最近进度，收藏仍属于打开的条目。不能用备用文件的收藏状态覆盖原海报。
            var fresh = await client.DetailsAsync(id, ct);
            if (ct.IsCancellationRequested || revision != _playRevision || watchRevision != _watchRevision) return;
            if (fresh.UserData is { } saved) UpdateProgress(id, saved);
            if (_view == Home) await ResumeAsync(client, ct);
        }
        catch (Exception) { /* 返回页面保持可用，后续刷新可重新获取进度。 */ }

        void UpdateLocal(PlaybackPositions.Stop stopped)
        {
            if (_quitting || client != Client || _playRevision != revision) return;
            var item = stopped.Target.Item;
            var state = SubPage.Content is DetailPane detail && detail.Item.Id == item.Id
                ? detail.Item.UserData : CurrentCards().FirstOrDefault(c => c.Item.Id == item.Id)?.Item.UserData;
            UpdateProgress(item.Id, stopped.Merge(state ?? item.UserData));
        }

        void Return(PlayerView stopped)
        {
            if (stopped != ActivePlayer) return;
            if (origin == _page && stopped is { LastSample: not null, Target: { } played } &&
                SubPage.Content is DetailPane detail) detail.RestorePlayedVersion(played);
            ActivePlayer = null;
            Title = previousTitle;
            Topmost = previousTop;
            AllowBrowsing(true);
            if (_quitting) return;
            PreparePlayerControls();
            if (stopped.IsDocked && !stopped.IsKeyboardFocusWithin) return;
            if (before is { IsVisible: true, IsEnabled: true }) before.Focus();
            else Focus();
        }
    }

    private void UpdateProgress(string id, WatchState saved)
    {
        UpdateCatalogProgress(id, saved);
        if (SubPage.Content is DetailPane pane && pane.Item.Id == id) pane.UpdateProgress(saved);
    }

    private void SyncHomeProgress(MediaItem item)
    {
        // 首页列表有短期缓存，继续观看是刚返回的实时结果，已由客户端合并待上报的停止位置。
        // 只用同一条目的有效断点，不能从缺席、下集推荐或其他版本推断清空。收藏仍以当前卡片为准。
        if (_view != Home || item.ResumeTicks <= 0 || item.UserData is not { } fresh || IsPlayingGroup(item)) return;
        var card = Cards.Children.OfType<PosterCard>().FirstOrDefault(c => c.Item.Id == item.Id);
        if (card == null || card.Item.Type != item.Type || card.Item.RunTimeTicks is > 0 &&
            card.Item.RunTimeTicks <= item.ResumeTicks) return;
        var current = card.Item.UserData;
        var state = fresh with { IsFavorite = current?.IsFavorite ?? fresh.IsFavorite };
        if (current != state) UpdateCatalogProgress(item.Id, state);
    }

    private void UpdateCatalogProgress(string id, WatchState saved)
    {
        RecordState(id, saved);
        foreach (var card in CurrentCards().Where(c => c.Item.Id == id))
        {
            card.UpdateProgress(saved);
            card.UpdateFavorite(card.Item);
        }
        if (_view.Shelf == Shelf.Later) UpdateLaterDuration();
        if (_view.Shelf == Shelf.Episodes)
        {
            RefreshNextEpisode();
            if (_compactEpisodes) DrawEpisodeNumbers();
        }
        for (int i = 0; i < _features.Length; i++)
        {
            if (_features[i].Id != id) continue;
            _features[i] = _features[i] with { UserData = saved };
            if (_feature == i && _view == Home) UpdateFeatureProgress(_features[i]);
        }
    }
}
