using Lumora.Windows.Server;

namespace Lumora.Windows;

public partial class MainWindow
{
    private readonly List<PosterShelf> _channelShelves = [];
    private readonly Dictionary<Shelf, int> _shelfStarts = [];

    private PosterShelf CreateShelf(string name, View view)
    {
        var shelf = new PosterShelf(this, name, _shelfStarts.GetValueOrDefault(view.Shelf),
            first => _shelfStarts[view.Shelf] = first);
        shelf.More.Click += async (_, _) =>
        {
            RememberPage();
            await NavigateAsync(view, false);
        };
        return shelf;
    }

    private async Task LoadChannelsAsync(LibraryClient client, CancellationToken ct)
    {
        // 首页只取频道首屏，分批加载，首行始终优先。服务端已有的筛选和排序负责选片。
        var movies = new View(Shelf.Movies, "电影", Order: CatalogOrder.CommunityRating);
        var series = new View(Shelf.Series, "剧集");
        foreach (var view in new[] { movies, series })
        {
            if (ct.IsCancellationRequested) return;
            try
            {
                var response = await client.BrowseAsync(view, ct, 9);
                if (ct.IsCancellationRequested) return;
                var items = response.Items.Where(i => view != movies || i.CommunityRating is > 0).Take(9).ToArray();
                if (items.Length == 0) continue;
                var heading = view == movies ? "电影高分榜" : "追剧精选";
                var shelf = CreateShelf(heading, view);
                ChannelRows.Children.Add(shelf.Heading);
                _channelShelves.Add(shelf);
                ChannelRows.Children.Add(shelf);
                foreach (var item in items)
                {
                    var card = CreateCard(item, seriesPick: view == series);
                    if (view == movies) card.SetRank(shelf.Children.Count + 1);
                    shelf.Children.Add(card);
                }
                ResizeChannels(ListScroll.ViewportWidth - 52);
                var cards = shelf.Children.OfType<PosterCard>().Where(c => c.Item.ImageTag != null).ToArray();
                await LoadPostersAsync(client, cards, ct);
                if (view == series && items.Length == 1 && !ct.IsCancellationRequested &&
                    items[0].BackdropImageTags is { Length: > 0 })
                {
                    var art = await PosterCard.LoadImageAsync(client, items[0], ct, true);
                    if (!ct.IsCancellationRequested) ((PosterCard)shelf.Children[0]).SetSeriesLight(art);
                }
            }
            catch (Exception) { /* 频道暂不可用时不妨碍正在浏览的内容。 */ }
        }
    }

    private void ResizeChannels(double width)
    {
        if (width < 200) return;
        int columns = Math.Max(3, (int)Math.Round(width / _viewer.PosterWidth));
        foreach (var shelf in _channelShelves)
        {
            int count = shelf.Children.Count;
            if (count == 0) continue;
            bool wide = ((PosterCard)shelf.Children[0]).SeriesEpisodes != null;
            if (wide) shelf.FitSeries(width);
            else shelf.Fit(width, columns);
        }
    }
}
