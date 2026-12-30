using System.Windows;
using System.Windows.Controls;
using Lumora.Windows.Server;

namespace Lumora.Windows;

public partial class MainWindow
{
    // 一个连续浏览区最多保留三页。大库继续向后翻时释放前一区的卡片，避免无界堆积 WPF 元素。
    private const int MaxCatalogPages = 3;
    private int _visiblePages = 1;
    private bool _addingPage, _manualPage;

    private void BeginCatalogRange()
    {
        _visiblePages = 1;
        _manualPage = _addingPage = false;
        TopOfList.Visibility = Visibility.Collapsed;
        Next.Visibility = Previous.Visibility = Visibility.Visible;
    }

    private bool CanContinue => _view.CanFilter && _view.Shelf != Shelf.Favorites &&
        !_manualPage && !_addingPage && _visiblePages < MaxCatalogPages && Next.IsEnabled;

    private void ContinueOnScroll(ScrollChangedEventArgs e)
    {
        if (!_view.CanFilter) return;
        TopOfList.Visibility = ListScroll.VerticalOffset > 260 ? Visibility.Visible : Visibility.Collapsed;
        if (e.VerticalChange <= 0 || _catalogBusy || SubPage.Content != null || !CanContinue ||
            ListScroll.ScrollableHeight - ListScroll.VerticalOffset > Math.Min(245, ListScroll.ViewportHeight * .32) ||
            Client is not { } client || _page == null) return;
        _ = ExtendCatalogAsync(client, _page.Token);
    }

    private void ScrollToStart(object sender, RoutedEventArgs e)
    {
        _motion.Stop();
        ListScroll.ScrollToTop();
    }

    private async Task ExtendCatalogAsync(LibraryClient client, CancellationToken ct)
    {
        if (!CanContinue || ct.IsCancellationRequested) return;
        _addingPage = true;
        var next = _view with { Offset = _view.Offset + LibraryClient.PageSize * _visiblePages };
        var caption = PageInfo.Text;
        PageInfo.Text = $"正在加载第 {next.Offset / LibraryClient.PageSize + 1} 页…";
        try
        {
            var page = await ReadPageAsync(client, next, ct);
            ct.ThrowIfCancellationRequested();
            // 入库与删除可能改变偏移。重复条目只显示一次，后续偏移仍以服务器原始页号为准。
            var seen = Cards.Children.OfType<PosterCard>().Select(card => card.Item.Id).ToHashSet();
            var items = page.Items.Take(LibraryClient.PageSize).Where(item => seen.Add(item.Id)).ToArray();
            if (items.Length == 0)
            {
                _manualPage = true;
                Next.IsEnabled = page.Items.Length > LibraryClient.PageSize;
                PageInfo.Text = caption;
                return;
            }
            // 只扩展一次目录高度。可见卡片的按钮模板及图片交由视口分批呈现。
            foreach (var item in items) Cards.Children.Add(CreateCard(item, defer: true));
            ResizeCards();
            _listArt?.Update();
            _visiblePages++;
            Next.IsEnabled = page.Items.Length > LibraryClient.PageSize;
            var first = _view.Offset / LibraryClient.PageSize + 1;
            PageInfo.Text = $"第 {first} – {first + _visiblePages - 1} 页　·　{Cards.Children.Count} 项";
            if (!Next.IsEnabled && !Previous.IsEnabled)
                Next.Visibility = Previous.Visibility = Visibility.Collapsed;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception)
        {
            if (ct.IsCancellationRequested) return;
            _manualPage = true;
            PageInfo.Text = "加载更多失败，请点击下一页重试";
        }
        finally
        {
            if (!ct.IsCancellationRequested) _addingPage = false;
        }
    }
}
