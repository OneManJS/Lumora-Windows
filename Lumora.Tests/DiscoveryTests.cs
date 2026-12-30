using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Lumora.Windows;
using Lumora.Windows.Server;

internal static partial class Program
{
    private static async Task TestCatalogFiltersAsync(MainWindow main)
    {
        Button? Option(string value) => main.Filters.Children.OfType<Button>().FirstOrDefault(b => b.Tag as string == value);
        Click(main.ShowFilters);
        await Until(() => Option("科幻") != null, "无法读取真实题材目录");
        Click(Option("科幻")!);
        await Until(() => main.Cards.Children.Count == 2, "题材组合未看筛选未生效");
        Check(main.Cards.Children.OfType<PosterCard>().All(c => c.Item.Genres?.Contains("科幻") == true),
            "按媒体库实际题材筛选");
        Click(main.YearOptions);
        await Until(() => Option("2026") != null, "无法读取真实年份目录");
        Click(Option("2026")!);
        await Until(() => main.Cards.Children.Count == 2 && main.YearOptions.Content as string == "2026", "年份未生效");
        Click(main.RangeOptions);
        await Task.Delay(250);
        Capture(main, "filters");
        Click(Option("DolbyVision")!);
        await Until(() => main.Empty.Text.Contains("重置"), "杜比视界筛选错误地命中 SDR 样本");
        Check(main.Cards.Children.Count == 0, "年份、题材、观看状态与动态范围可组合");
        Click(main.ResetFilters);
        await Until(() => main.Cards.Children.Count == 9, "组合筛选一键重置失败");
        Click(main.ShowFilters);
    }

    private static async Task CheckDiscoveryAsync(MainWindow main)
    {
        var first = (Button)main.FeatureSteps.Children[0];
        var firstImage = main.Cards.Children.OfType<PosterCard>().Single(c => c.Item.Name == "日落之后").Image.Source;
        Check(firstImage != null && first.Content is Border { Background: System.Windows.Media.ImageBrush brush } &&
            ReferenceEquals(brush.ImageSource, firstImage), "精选缩略图直接复用首屏海报");
        void Move(Key key)
        {
            var step = main.FeatureSteps.Children.OfType<Button>().Single(item => Equals(item.Tag, "current"));
            var ev = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(main),
                Environment.TickCount, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            step.RaiseEvent(ev);
            Check(ev.Handled, $"选片区接收 {key}，不触发目录翻页");
        }
        Move(Key.Left);
        Check(Equals(((Button)main.FeatureSteps.Children[^1]).Tag, "current"), "从第一部往前可循环到最后一部");
        Move(Key.Right);
        Move(Key.End);
        Move(Key.Home);
        Check(Equals(first.Tag, "current") && main.FeatureCount.Text == "01 / 06", "宽屏缩略图和紧凑序号同步");
        var second = (Button)main.FeatureSteps.Children[1];
        Click(second);
        Check(ReferenceEquals(second, main.FeatureSteps.Children[1]), "切换轮播后复用原指示按钮，保留焦点");
        Check(main.FeatureName.Text == "远方的海", "轮播定位第二部有背景图的影片");
        Click((Button)main.FeatureSteps.Children[4]);
        await Until(() => main.FeatureTint.Background is System.Windows.Media.RadialGradientBrush &&
            main.PosterLight.IsVisible, "只有竖海报时缺少原比例封面");
        Capture(main, "catalog-portrait");
        var previousSize = main.RenderSize;
        main.Width = main.MinWidth;
        main.Height = main.MinHeight;
        await Task.Delay(160);
        Capture(main, "catalog-portrait-small");
        var poster = main.PosterLight.TranslatePoint(new Point(), main);
        var controls = main.FeaturePicker.TranslatePoint(new Point(), main);
        Check(main.PosterLight.IsVisible && main.FeatureCount.IsVisible && !main.FeatureSteps.IsVisible &&
            poster.Y + main.PosterLight.ActualHeight <= controls.Y && poster.X >
            main.FeatureActions.TranslatePoint(new Point(main.FeatureActions.ActualWidth, 0), main).X,
            "紧凑布局分开竖海报、操作按钮和选片序号");
        main.Width = previousSize.Width;
        main.Height = previousSize.Height;
        await Task.Delay(150);
        Check(main.Landscape.ImageSource == null && main.FeaturePoster.ImageSource is System.Windows.Media.Imaging.BitmapSource art &&
            Math.Abs(main.PosterLight.Width - main.PosterLight.Height * art.PixelWidth / art.PixelHeight) < 1,
            "缺少横幅时保留竖海报和封面配色，不强制放大裁切");
        Click(main.FeaturedDetails);
        await Until(() => main.SubPage.Content is DetailPane { HasDetails: true } pane &&
            pane.DetailTint.Background is System.Windows.Media.RadialGradientBrush &&
            pane.Backdrop.ImageSource == null && !pane.MissingPoster.IsVisible, "详情页未保留竖海报配色");
        Capture(main, "detail-portrait");
        Click(main.Back);
        foreach (int step in new[] { 2, 3, 1, 4, 5 })
            Click((Button)main.FeatureSteps.Children[step]);
        Click((Button)main.FeatureSteps.Children[0]);
        await Until(() => main.Landscape.ImageSource != null && !main.PosterLight.IsVisible, "未切回横幅");
        await Task.Delay(180);
        Check(main.FeatureName.Text == "日落之后" && main.FeatureTint.Background == null &&
            main.Landscape.ImageSource != null && main.FeaturePoster.ImageSource == null, "连续切换精选后只显示当前封面");
        Click(main.SeriesFavorite);
        await Until(() => main.ExtraRows.Children.Count == 2 && main.SeriesFavorite.IsEnabled, "首页收藏未显示");
        main.ListScroll.ScrollToEnd();
        await Task.Delay(350);
        Capture(main, "saved");
        var row = (WrapPanel)main.ExtraRows.Children[1];
        Check(row.Children.OfType<PosterCard>().Single().Item.Name == main.FeatureName.Text, "推荐收藏与首页收藏行同步");
        Check(main.Cards.Children.OfType<PosterCard>().First().Item.UserData?.IsFavorite == true,
            "推荐区收藏同步到最近入库海报");
        Click(main.SeriesFavorite);
        await Until(() => main.ExtraRows.Children.Count == 0 && main.SeriesFavorite.IsEnabled, "取消收藏后应隐藏空行");
        await CheckHomeShelvesAsync(main);
        main.ListScroll.ScrollToTop();
        main.SearchBox.Text = "远方";
        await Task.Delay(100);
        main.SearchBox.Text = "远山";
        await Until(() => main.Hints.Children.Count == 1, "快速搜索未返回结果");
        await Task.Delay(200);
        Capture(main, "search");
        Check(main.Hints.Children[0] is Button { Tag: MediaItem { Name: "远山来信" } }, "连续输入时只显示最新搜索结果");
        void KeyPress(Key key) => main.SearchBox.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,
            PresentationSource.FromVisual(main), Environment.TickCount, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
        KeyPress(Key.Down);
        KeyPress(Key.Enter);
        await Until(() => main.SubPage.Content is DetailPane, "键盘未能打开匹配影片");
        Check(main.SubPage.Content is DetailPane { Item.Name: "远山来信" } && !main.SearchPanel.IsVisible,
            "方向键和回车直达影片详情");
        Click(main.Back);
        main.SearchBox.Text = "远山";
        main.SearchBox.Clear();
        await Task.Delay(400);
        Check(!main.SearchPanel.IsVisible, "清空内容会取消待发搜索");
        Click(main.ShelfRight);
        await Until(() => main.ShelfScroll.HorizontalOffset > 0, "横向浏览未生效");
        var offset = main.ShelfScroll.HorizontalOffset;
        Click(main.RecentAll);
        await Until(() => main.CatalogTools.IsVisible && main.Cards.Children.Count == 10, "最近入库展开失败");
        Click(main.Back);
        await Until(() => main.Discovery.IsVisible && Math.Abs(main.ShelfScroll.HorizontalOffset - offset) < 1,
            "最近入库返回后未恢复横向位置");
        Click(main.ShelfLeft);
        await Until(() => main.ShelfScroll.HorizontalOffset == 0, "横排未回到开头");
        Check(main.Discovery.IsVisible, "横向海报浏览、展开全部和返回位置");
    }
}
