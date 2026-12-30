using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Lumora.Windows.Server;

namespace Lumora.Windows.Together;

internal partial class RoomLobby : UserControl, IDisposable
{
    private readonly CancellationTokenSource _lifetime = new();
    private readonly int _posterWidth;
    private const string Privacy = "加入后，房间成员可以看到你的用户名。";
    internal event Action<string>? JoinRequested;
    internal event Action? BrowseRequested;
    internal event RoutedEventHandler? Selected;

    public RoomLobby(LibraryClient client, int width)
    {
        InitializeComponent();
        _posterWidth = width;
        Status.Text = Privacy;
        InviteText.TextChanged += (_, _) =>
        {
            Placeholder.Visibility = InviteText.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            Clear.Visibility = InviteText.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            ShowStatus(Privacy);
        };
        Scene.SizeChanged += (_, _) =>
        {
            Seats.Visibility = Scene.ActualWidth >= 855 ? Visibility.Visible : Visibility.Collapsed;
            NarrowShade.Visibility = Scene.ActualWidth >= 785 ? Visibility.Collapsed : Visibility.Visible;
        };
        Picks.SizeChanged += (_, _) => Resize();
        _ = LoadAsync(client, _lifetime.Token);
    }

    private void Resize()
    {
        if (Picks.ActualWidth < 200) return;
        var columns = Math.Clamp((int)Math.Round(Picks.ActualWidth / _posterWidth), 3, 8);
        int i = 0;
        foreach (var card in Picks.Children.OfType<PosterCard>())
        {
            card.Resize(Math.Floor(Picks.ActualWidth / columns));
            card.Visibility = i++ < columns ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private async Task LoadAsync(LibraryClient client, CancellationToken ct)
    {
        try
        {
            var result = await client.BrowseAsync(new View(Shelf.Movies, "电影"), ct, 8);
            if (ct.IsCancellationRequested) return;
            foreach (var item in result.Items.Take(8))
                Picks.Children.Add(new PosterCard(item, (sender, e) => Selected?.Invoke(sender, e)));
            if (Picks.Children.Count == 0)
            {
                PickStatus.Text = "暂无可选电影，也可以从剧集播放页发起一起看。";
                return;
            }
            PickStatus.Visibility = Visibility.Collapsed;
            Resize();
            await Task.WhenAll(Picks.Children.OfType<PosterCard>().Where(c => c.Item.ImageTag != null).Select(async card =>
            {
                var art = await PosterCard.LoadImageAsync(client, card.Item, ct);
                if (!ct.IsCancellationRequested) card.SetPoster(art);
            }));
        }
        catch (Exception)
        {
            if (!ct.IsCancellationRequested && Picks.Children.Count == 0)
                PickStatus.Text = "暂时无法加载推荐。可从媒体库选片，或在上方直接加入房间。";
        }
    }

    internal void ShowStatus(string message, bool error = false)
    {
        Status.Text = message;
        Status.Foreground = error ? Brushes.LightPink : (Brush)FindResource("Quiet");
    }

    private void ClearInput(object sender, RoutedEventArgs e)
    {
        InviteText.Clear();
        InviteText.Focus();
    }

    private void BrowseMovies(object sender, RoutedEventArgs e) => BrowseRequested?.Invoke();
    private void Join(object sender, RoutedEventArgs e) => JoinRequested?.Invoke(InviteText.Text);
    private void JoinKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        Join(sender, e);
    }

    public void Dispose()
    {
        _lifetime.Cancel();
        _lifetime.Dispose();
        InviteText.Clear();
    }
}
