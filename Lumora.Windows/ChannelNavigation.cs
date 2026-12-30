using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using Lumora.Windows.Server;

namespace Lumora.Windows;

public partial class MainWindow
{

    private static readonly View LatestView = new(Shelf.AllRecent, "新入库");
    private static readonly View BestView = new(Shelf.AllRecent, "高分榜", Order: CatalogOrder.CommunityRating);
    private static readonly View UnplayedView = new(Shelf.AllRecent, "未看", Played: false);

    // 导航统一使用 24 单位的线形图标，图标颜色和键盘焦点跟随按钮。
    private FrameworkElement NavigationIcon(Button button)
    {
        var shape = button.Tag is View view ? view.Shelf switch
        {
            Shelf.Recent => "M3,10 L10.6,3.5 Q12,2.4 13.4,3.5 L21,10 V19 Q21,21 19,21 H5 Q3,21 3,19 Z M9,16 H15",
            Shelf.Resume => "M3.2,8.5 A9.3,9.3 0 1 1 3,14 M2.6,4.5 V9.5 H7.4 M12,6.6 V12 L15.6,14.4",
            Shelf.Later => "M12,21.5 A9.5,9.5 0 1 1 12.1,21.5 Z M10,7.8 L16.3,12 L10,16.2 Z",
            Shelf.Movies => "M2.7,11 H21.3 V18 Q21.3,21 18,21 H6 Q2.7,21 2.7,18 Z M2.7,11 L2,7 Q1.8,5.5 3.5,5.2 L18.1,2.5 Q20,2.1 20.2,4 L20.7,7.6 Z M7,4.6 L10,9.5 M13.3,3.5 L16.3,8.2",
            Shelf.Series => "M5,6 H19 Q22,6 22,9 V18 Q22,21 19,21 H5 Q2,21 2,18 V9 Q2,6 5,6 Z M8,2 L12,6 L16,2 M10,10.7 L15,13.5 L10,16.3 Z",
            Shelf.Favorites => "M12,20.7 C10.4,19.1 2.4,14.6 2.4,8.7 C2.4,3.4 9,1.5 12,6.1 C15,1.5 21.6,3.4 21.6,8.7 C21.6,14.6 13.6,19.1 12,20.7 Z",
            _ => "M3,4 H7 V20 H3 Z M10.5,4 V20 M14,5 L18.3,4 L22,19 L17.6,20 Z"
        } : button == LocalLink ?
            "M2,8 V6 Q2,4 4,4 H9 L12,7 H20 Q22,7 22,9 V18 Q22,20 20,20 H4 Q2,20 2,18 Z M10,10.5 L15,13.5 L10,16.5 Z" :
            button == OpenSettings ?
            "M10,2 H14 L15,5 L17,6.1 L20,5.8 L22,9.3 L20,11.4 V13.1 L22,15.1 L20,18.3 L17,18 L15,19 L14,22 H10 L9,19 L7,18 L4,18.3 L2,15.1 L4,13.1 V11.4 L2,9.3 L4,5.8 L7,6.1 L9,5 Z M15.4,12 A3.4,3.4 0 1 1 8.6,12 A3.4,3.4 0 1 1 15.4,12" : null;
        var path = new System.Windows.Shapes.Path
        {
            Data = shape == null ? (Geometry)FindResource("WatchIcon") : Geometry.Parse(shape),
            Width = 24, Height = 24, StrokeThickness = 1.85, StrokeLineJoin = PenLineJoin.Round,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round
        };
        path.SetBinding(System.Windows.Shapes.Shape.StrokeProperty, new Binding(nameof(Foreground)) { Source = button });
        return new Viewbox { Child = path, VerticalAlignment = VerticalAlignment.Center };
    }

    private void StyleLink(Button button, bool compact, bool low)
    {
        if (button.Content is not StackPanel row || row.Children.Count != 2 || row.Children[1] is not TextBlock label) return;
        if (row.Children[0] is not Viewbox)
        {
            row.Children.RemoveAt(0);
            row.Children.Insert(0, NavigationIcon(button));
        }
        var icon = (Viewbox)row.Children[0];
        bool utility = button == LocalLink || button == OpenSettings;
        var text = button.Tag is View view ? view.Title : button == LocalLink ? "本地视频" :
            button == OpenSettings ? "偏好设置" : "一起看";
        label.Text = compact ? text switch
        {
            "我的收藏" => "收藏", "继续观看" => "续播", "偏好设置" => "设置", "本地视频" => "本地", _ => text
        } : text;
        label.Width = compact ? 62 : 105;
        label.TextTrimming = TextTrimming.CharacterEllipsis;
        label.VerticalAlignment = VerticalAlignment.Center;
        label.TextAlignment = compact ? TextAlignment.Center : TextAlignment.Left;
        label.Visibility = compact && low && utility ? Visibility.Collapsed : Visibility.Visible;
        label.FontSize = compact ? 12 : 15;
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        icon.Height = icon.Width = compact && low ? 19 : 22;
        icon.Margin = compact ? new Thickness(0, 0, 0, low ? 2 : 5) : new Thickness(0, 0, 14, 0);
        row.Orientation = compact ? Orientation.Vertical : Orientation.Horizontal;
        button.Padding = compact ? new Thickness(0, low ? 5 : 9, 0, low ? 5 : 9) :
            new Thickness(15, low ? 8 : 12, 6, low ? 8 : 12);
        button.HorizontalContentAlignment = compact ? HorizontalAlignment.Center : HorizontalAlignment.Left;
        button.Margin = new Thickness(0, 2, 0, 2);
        button.ToolTip = utility ? button == LocalLink ? "本地视频（Ctrl+O）" : "偏好设置" : text;
        System.Windows.Automation.AutomationProperties.SetName(button, text);
    }

    private async void ChangeChannel(object sender, RoutedEventArgs e)
    {
        var view = sender == Best ? BestView : sender == Latest ? LatestView :
            sender == WatchLater ? UnplayedView : Home;
        if (view == _view && SubPage.Content == null) { ListScroll.ScrollToTop(); return; }
        SearchBox.Clear();
        await NavigateAsync(view);
    }

    private void UpdateTabs(double width)
    {
        bool tabs = SubPage.Content == null && (_view == Home || (_view.Shelf == Shelf.AllRecent && _view.Title != "全部影片")) && width >= 704;
        Heading.Visibility = tabs ? Visibility.Collapsed : Visibility.Visible;
        HomeTabs.Visibility = tabs ? Visibility.Visible : Visibility.Collapsed;
        if (!tabs) return;
        var active = _view == Home ? ForYou : _view.Title == BestView.Title ? Best :
            _view.Title == UnplayedView.Title ? WatchLater : Latest;
        foreach (var button in HomeTabs.Children.OfType<Button>())
        {
            bool current = button == active;
            button.FontSize = width > 975 ? 17 : 15;
            button.Background = current ? (Brush)FindResource("ActionFill") : Brushes.Transparent;
            button.FontWeight = current ? FontWeights.Bold : FontWeights.Normal;
            button.Foreground = (Brush)FindResource(current ? "Ink" : "Quiet");
            double spacing = width > 975 ? 14 : width > 800 ? 10 : 8;
            button.Padding = new Thickness(spacing, 7, spacing, 7);
        }
    }
}
