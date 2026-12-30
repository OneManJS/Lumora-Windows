using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Lumora.Windows.Server;

namespace Lumora.Windows;

public partial class MainWindow
{
    private static readonly Dictionary<CatalogOrder, string> OrderNames = new()
    {
        [CatalogOrder.DateCreated] = "入库时间", [CatalogOrder.SortName] = "名称",
        [CatalogOrder.ProductionYear] = "出品年份", [CatalogOrder.CommunityRating] = "评分"
    };

    private void UpdateCatalogTools()
    {
        UpdateFilters();
        CatalogTools.Visibility = _view.CanFilter ? Visibility.Visible : Visibility.Collapsed;
        if (!_view.CanFilter) return;
        LayoutButton.Content = IsList ? "\uE80A" : "\uE8FD";
        LayoutButton.ToolTip = IsList ? "切换海报视图" : "切换列表视图";
        var selected = _view.Played switch { true => Watched, false => Unwatched, _ => AllItems };
        foreach (var button in new[] { AllItems, Unwatched, Watched })
        {
            button.Background = button == selected ? (Brush)FindResource("Selected") : Brushes.Transparent;
            button.Foreground = (Brush)FindResource(button == selected ? "Accent" : "Quiet");
        }
        SortLabel.Text = OrderNames[_view.Order];
        Direction.Content = _view.Ascending ? "\uE74A" : "\uE74B";
        Direction.ToolTip = _view.Ascending ? "当前升序，点击改为降序" : "当前降序，点击改为升序";
    }

    private async void FilterPlayed(object sender, RoutedEventArgs e)
    {
        bool? filter = sender == AllItems ? null : sender == Watched;
        if (_view.Played != filter) await NavigateAsync(_view with { Played = filter, Offset = 0 }, false);
    }

    private async void ReverseOrder(object sender, RoutedEventArgs e) =>
        await ApplyOrderAsync(_view with { Ascending = !_view.Ascending, Offset = 0 });

    private Task ApplyOrderAsync(View next)
    {
        StoreBrowserSettings(_browse.Remember(next));
        return NavigateAsync(next, false);
    }

    private void ChooseOrder(object sender, RoutedEventArgs e)
    {
        var page = _page;
        var menu = new ContextMenu { PlacementTarget = SortButton, Placement = PlacementMode.Bottom };
        foreach (var (key, name) in OrderNames)
        {
            var entry = new MenuItem { Header = name, IsChecked = key == _view.Order };
            entry.Click += async (_, _) =>
            {
                if (page != null && page == _page && Client != null && !_quitting) await SetOrderAsync(key);
            };
            menu.Items.Add(entry);
        }
        menu.IsOpen = true;
    }

    internal Task SetOrderAsync(CatalogOrder order) => _view.CanFilter && _view.Order != order && Enum.IsDefined(order)
        ? ApplyOrderAsync(_view with { Order = order, Ascending = order == CatalogOrder.SortName, Offset = 0 })
        : Task.CompletedTask;
}
