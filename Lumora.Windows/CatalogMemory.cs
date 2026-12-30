using System.Windows;
using System.Windows.Media;
using Lumora.Windows.Server;

namespace Lumora.Windows;

public partial class MainWindow
{
    // 只保存当前账号刚浏览的有界列表。续播和收藏总是重新查询，刷新或退出即丢弃。
    private const int PageCapacity = 12;
    private const long PageLifetime = 45000;
    private sealed record RecentPage(ItemPage Page, long Loaded, long LastUse);
    private readonly Dictionary<View, RecentPage> _pages = [];
    private bool _catalogBusy;
    private int _pageSerial;

    private async Task<ItemPage> ReadPageAsync(LibraryClient client, View view, CancellationToken ct)
    {
        if (view.Shelf == Shelf.Later)
            return await client.LaterItemsAsync(_later.Ids.ToArray(), ct);
        var now = Environment.TickCount64;
        var key = view with { Title = "" };
        if (_pages.TryGetValue(key, out var entry) && now - entry.Loaded < PageLifetime)
        {
            _pages[key] = entry with { LastUse = now };
            return entry.Page;
        }
        _pages.Remove(key);
        var page = await client.BrowseAsync(view, ct, view == Home ? 14 : LibraryClient.PageSize + 1);
        ct.ThrowIfCancellationRequested();
        if (client == Client && view.Shelf is not (Shelf.Favorites or Shelf.Resume) &&
            page.Items.Length is > 0 and <= LibraryClient.PageSize + 1)
        {
            if (_pages.Count >= PageCapacity) _pages.Remove(_pages.MinBy(pair => pair.Value.LastUse).Key);
            var loaded = Environment.TickCount64;
            _pages[key] = new RecentPage(page, loaded, loaded);
        }
        return page;
    }

    private void RecordState(string id, WatchState state)
    {
        foreach (var (key, entry) in _pages.ToArray())
        {
            if (key.Played.HasValue) { _pages.Remove(key); continue; }
            var items = entry.Page.Items;
            for (int i = 0; i < items.Length; i++)
                if (items[i].Id == id) items[i] = items[i] with { UserData = state };
        }
    }

    private async Task ShowSkeletonAsync(int serial, CancellationToken ct)
    {
        // 快请求不显示占位，避免切换页签时闪动。
        try { await Task.Delay(110, ct); }
        catch (OperationCanceledException) { return; }
        if (ct.IsCancellationRequested || !_catalogBusy || serial != _pageSerial) return;
        double width = Math.Max(360, ListScroll.ActualWidth - 54);
        double tile = width / Math.Max(3, Math.Round(width / _viewer.PosterWidth));
        var brush = (DrawingBrush)PageSkeleton.Fill.Clone();
        brush.Viewport = new Rect(0, 0, tile, tile * 1.6);
        PageSkeleton.Fill = brush;
        PageSkeleton.Margin = new Thickness(30, CatalogStrip.Margin.Top == 0 ? 80 : 10, 24, 0);
        PageSkeleton.Visibility = Visibility.Visible;
    }

    private void LoadingPage(CancellationToken ct)
    {
        _catalogBusy = true;
        Empty.Text = "";
        PageSkeleton.Visibility = RetryCatalog.Visibility = ResetEmptyFilter.Visibility = Visibility.Collapsed;
        _ = ShowSkeletonAsync(++_pageSerial, ct);
    }

    private void EndPage()
    {
        _catalogBusy = false;
        PageSkeleton.Visibility = Visibility.Collapsed;
    }

    private static View ChannelTitle(View view)
    {
        if (view.Shelf != Shelf.AllRecent) return view;
        var title = view.Played == false ? UnplayedView.Title :
            (view.Order, view.Ascending) switch
            {
                (CatalogOrder.CommunityRating, false) => BestView.Title,
                (CatalogOrder.DateCreated, false) => LatestView.Title,
                _ => "全部影片"
            };
        return view with { Title = title };
    }
}
