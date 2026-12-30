using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Lumora.Windows.Playback;
using Lumora.Windows.Server;
using Lumora.Windows.Together;

namespace Lumora.Windows;

public partial class MainWindow
{
    internal readonly Button Together = new() { ToolTip = "一起看" };

    private void AddRoomLink()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(new TextBlock { Text = "\uE716", Style = (Style)FindResource("Glyph") });
        row.Children.Add(new TextBlock { Text = "一起看" });
        Together.Content = row;
        Together.Style = (Style)FindResource("Nav");
        Together.Click -= OpenRooms;
        Together.Click += OpenRooms;
        Links.Children.Add(Together);
    }

    private void OpenRooms(object sender, RoutedEventArgs e)
    {
        if (Client == null) return;
        if (SubPage.Content is RoomLobby current) { current.InviteText.Focus(); return; }
        ShowLobby(Client, true);
    }

    private void ShowLobby(LibraryClient client, bool remember)
    {
        var lobby = new RoomLobby(client, _viewer.PosterWidth);
        lobby.BrowseRequested += async () => await NavigateAsync(new View(Shelf.Movies, "电影"));
        lobby.Selected += OpenItem;
        lobby.JoinRequested += input => EnterRoom(lobby, input, null);
        ShowSubPage(lobby, "一起看", remember);
        lobby.InviteText.Focus();
    }

    private async void CreateWatchParty(DetailPane pane)
    {
        if (pane != SubPage.Content || !pane.TogetherButton.IsEnabled || !CanStartPlayback()) return;
        pane.TogetherButton.IsEnabled = false;
        pane.TogetherText.Text = "准备中…";
        var ready = await pane.EnsureDetailsAsync();
        pane.TogetherText.Text = "一起看";
        pane.TogetherButton.IsEnabled = true;
        if (ready && pane == SubPage.Content && ActivePlayer == null) EnterRoom(null, null, pane);
    }

    private async void OpenFeatureParty(object sender, RoutedEventArgs e)
    {
        if (Client == null || _features.Length == 0 || !CanStartPlayback()) return;
        var item = _nextEpisode?.Item ?? _features[_feature];
        if (item.Type is "Series" or "Season") return;
        await SelectAsync(item);
        if (SubPage.Content is DetailPane pane && pane.Item.Id == item.Id) CreateWatchParty(pane);
    }

    private async void EnterRoom(RoomLobby? lobby, string? input, DetailPane? pane)
    {
        if (Client is not { } client || _page == null || _selection != null || !CanStartPlayback()) return;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_page.Token);
        _selection = request;
        var ct = request.Token;
        if (lobby != null)
        {
            lobby.ShowStatus("正在核对房间和影片权限…");
            lobby.IsEnabled = false;
        }
        if (pane != null)
        {
            pane.IsEnabled = false;
            pane.TogetherText.Text = "创建中…";
        }
        try
        {
            var media = pane?.Item;
            var source = pane?.SelectedSource;
            await using var room = pane != null && media != null
                ? await RoomSession.CreateAsync(client, new RoomTimeline(new PlaybackTarget(media, source).ItemId,
                    pane.StartPosition, false, _viewer.Speed), ct)
                : await RoomSession.JoinAsync(client, input!, ct);
            ct.ThrowIfCancellationRequested();
            PlayerView player;
            if (pane != null && media != null)
            {
                player = CreatePlayer(client, media, pane);
                player.AttachRoom(room);
            }
            else
            {
                player = await PrepareGuestAsync(client, room, ct);
                lobby!.InviteText.Clear();
            }
            ct.ThrowIfCancellationRequested();
            _selection = null;
            if (lobby != null) lobby.IsEnabled = true;
            if (pane != null) { pane.IsEnabled = true; pane.TogetherText.Text = "一起看"; }
            await PresentAsync(player);
        }
        catch (Exception ex)
        {
            if (ct.IsCancellationRequested) return;
            if (lobby != null) lobby.ShowStatus(LibraryClient.Error(ex), error: true);
            else ShowError(ex);
        }
        finally
        {
            if (request == _selection) _selection = null;
            if (lobby != null) lobby.IsEnabled = true;
            if (pane != null) { pane.IsEnabled = true; pane.TogetherText.Text = "一起看"; }
        }
    }

    internal async Task<PlayerView> PrepareGuestAsync(LibraryClient client, RoomSession room, CancellationToken ct)
    {
        var id = room.State?.Timeline.Item ?? throw new LibraryException("房间已结束。");
        room.Report("waiting");
        var detail = await client.DetailsAsync(id, ct);
        ct.ThrowIfCancellationRequested();
        if (room.State == null) throw new LibraryException(room.EndReason ?? "房间已结束。");
        var target = PlayerView.ResolveRoomTarget(detail, id);
        var player = TakePlayer(client, target, room.State.Timeline.Item == id ?
            room.Position(Environment.TickCount64) : 0);
        player.ApplySettings(_viewer);
        player.AttachRoom(room, id);
        return player;
    }
}
