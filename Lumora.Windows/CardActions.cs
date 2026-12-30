using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Lumora.Windows.Server;

namespace Lumora.Windows;

public partial class MainWindow
{
    private readonly HashSet<string> _pendingFavorites = [];
    private ContextMenu? _cardMenu;

    private void ChooseCard(object sender, RoutedEventArgs e)
    {
        if (sender is not PosterCard card) return;
        if (_viewer.DirectMovie && card.Item.Type == "Movie") QuickPlayCard(card, e);
        else OpenItem(card, e);
    }

    private void UpdateMovieHint(PosterCard card)
    {
        if (card.Item.Type == "Movie")
            card.ToolTip = _viewer.DirectMovie ? $"播放《{card.Item.Name}》　右键或按 I 查看详情"
                : $"{card.Item.Name}　Ctrl + Enter 播放";
    }

    private async void QuickPlayCard(object sender, RoutedEventArgs e)
    {
        if (sender is PosterCard card) await SelectAsync(card.Item, card, direct: true);
    }

    private void BindActions(PosterCard card)
    {
        if (card.Item.Type == "Season") return;
        UpdateMovieHint(card);
        if (LaterList.Supports(card.Item))
        {
            card.SaveForLater = ToggleFromPoster;
            card.RefreshLater(_later.Ids.Contains(card.Item.Id));
        }
        if (card.QuickMenu != null)
            card.QuickMenu.Click += (_, e) => { e.Handled = true; ShowActions(card, false); };
        card.MouseRightButtonUp += (_, e) => { e.Handled = true; ShowActions(card, true); };
        card.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Apps || e.Key == Key.F10 && Keyboard.Modifiers == ModifierKeys.Shift)
            {
                ShowActions(card, false);
                e.Handled = true;
            }
            if (e.OriginalSource == card && e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control)
            {
                e.Handled = true;
                if (!e.IsRepeat) QuickPlayCard(card, e);
            }
            if (e.Key == Key.I && Keyboard.Modifiers == ModifierKeys.None)
            {
                e.Handled = true;
                if (!e.IsRepeat) OpenItem(card, e);
            }
        };
    }

    internal ContextMenu? ShowActions(PosterCard card, bool pointer, Button? anchor = null)
    {
        if (Client == null || _page == null || !(anchor ?? card).IsVisible) return null;
        if (_cardMenu != null) _cardMenu.IsOpen = false;
        var menu = _cardMenu = new ContextMenu
        {
            PlacementTarget = anchor ?? card.QuickMenu ?? card, Placement = pointer ? PlacementMode.MousePoint : PlacementMode.Bottom
        };
        menu.Closed += (_, _) => { if (menu == _cardMenu) _cardMenu = null; };
        var item = card.Item;
        bool series = item.Type == "Series";
        void Add(string text, Action run, bool enabled = true)
        {
            var entry = new MenuItem { Header = text, IsEnabled = enabled };
            entry.Click += (_, _) => { if ((anchor ?? card).IsVisible) run(); };
            menu.Items.Add(entry);
        }
        Add(card.QuickPlay?.ToolTip?.ToString() ?? "播放", () => QuickPlayCard(card, new RoutedEventArgs()));
        if (!series && item.ResumeTicks > 0)
            Add("从头播放", () => _ = SelectAsync(item, card, direct: true, restart: true));
        Add(series ? "选择剧集" : "查看详情", () => OpenItem(card, new RoutedEventArgs()));
        if (LaterList.Supports(item))
        {
            Add(_later.Ids.Contains(item.Id) ? "从稍后看移除" : "加入稍后看", () => ToggleLater(card.Item));
            if (_view.Shelf == Shelf.Later && Cards.Children.Contains(card))
                Add("移到最前", () => MoveLater(card, 0), Cards.Children.IndexOf(card) > 0);
        }
        if (!series) Add("一起看", () => InviteFromCard(card));
        Add(item.UserData?.IsFavorite == true ? "取消收藏" : series ? "收藏整部" : "加入收藏",
            () => ToggleQuickFavorite(card), !_pendingFavorites.Contains(item.Id));
        AddWatchActions(menu, anchor ?? card, item, _page.Token);
        if (_view.Shelf == Shelf.Resume && Cards.Children.Contains(card))
            AddHideResume(menu, card, item, _page.Token);
        menu.IsOpen = true;
        return menu;
    }

    private async void InviteFromCard(PosterCard card)
    {
        if (!CanStartPlayback()) return;
        await SelectAsync(card.Item, card);
        if (SubPage.Content is DetailPane pane && pane.Item.Id == card.Item.Id) CreateWatchParty(pane);
    }

    private IEnumerable<PosterCard> CurrentCards()
    {
        var cards = Cards.Children.OfType<PosterCard>();
        if (_savedRow != null) cards = cards.Concat(_savedRow.Children.OfType<PosterCard>());
        return cards.Concat(_channelShelves.SelectMany(row => row.Children.OfType<PosterCard>()));
    }

    private async void ToggleQuickFavorite(PosterCard card)
    {
        if (Client is not { } client || _page == null) return;
        var ct = _page.Token;
        var item = card.Item;
        if (!_pendingFavorites.Add(item.Id)) return;
        var saved = item.UserData?.IsFavorite != true;
        try
        {
            await client.FavoriteAsync(item.Id, saved, _lifetime.Token);
            if (client != Client || _lifetime.IsCancellationRequested) return;
            var current = CurrentCards().FirstOrDefault(c => c.Item.Id == item.Id)?.Item ?? item;
            var state = (current.UserData ?? new WatchState(0, false, false)) with { IsFavorite = saved };
            UpdateProgress(current.Id, state);
            if (_features.Length > 0 && _features[_feature].Id == current.Id) ShowFavorite(_features[_feature]);
            if (ct.IsCancellationRequested) return;
            if (_view.Shelf == Shelf.Favorites && !saved) await ReloadLibraryAsync();
            else if (_view == Home) await SavedAsync(client, ct);
        }
        catch (Exception ex) { if (!ct.IsCancellationRequested) ShowError(ex); }
        finally { _pendingFavorites.Remove(item.Id); }
    }
}
