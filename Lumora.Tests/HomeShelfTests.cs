using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Lumora.Windows;

internal static partial class Program
{
    private static async Task CheckHomeShelvesAsync(MainWindow main)
    {
        PosterShelf? Movies() => main.ChannelRows.Children.OfType<PosterShelf>().FirstOrDefault();
        PosterShelf? Series() => main.ChannelRows.Children.OfType<PosterShelf>().Skip(1).FirstOrDefault();
        static PosterCard[] Visible(PosterShelf row) => row.Children.OfType<PosterCard>().Where(c => c.IsVisible).ToArray();
        static bool InBounds(PosterCard card)
        {
            var cover = (FrameworkElement)card.Image.Parent;
            if (card.QuickPlay == null || card.QuickMenu == null || card.SeriesEpisodes == null) return false;
            var play = card.QuickPlay;
            var pick = card.SeriesEpisodes;
            var more = card.QuickMenu;
            var edge = more.TranslatePoint(new Point(more.ActualWidth, more.ActualHeight), card);
            var first = play.TranslatePoint(new Point(), card);
            return cover.ActualWidth / cover.ActualHeight is > .66 and < .69 &&
                first.X > cover.TranslatePoint(new Point(cover.ActualWidth, 0), card).X &&
                first.X + play.ActualWidth < pick.TranslatePoint(new Point(), card).X &&
                pick.TranslatePoint(new Point(pick.ActualWidth, 0), card).X < edge.X - more.ActualWidth &&
                edge.X < card.ActualWidth && edge.Y < card.ActualHeight;
        }

        static void ShelfKey(PosterCard card, Key key)
        {
            var evt = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(card),
                Environment.TickCount, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            card.RaiseEvent(evt);
            Check(evt.Handled, $"首页横排响应 {key} 键");
        }

        await Until(() => Movies() is { Children.Count: 9 } && Series() is { Children.Count: 1 } series &&
            Visible(series).SingleOrDefault()?.Image.Source != null, "首页高分榜或追剧精选未装入");
        var movies = Movies()!;
        var series = Series()!;
        var art = movies.Children.OfType<PosterCard>().Select(c => c.Image.Source).ToArray();
        var startingWidth = main.Width;
        var startingHeight = main.Height;
        foreach (var width in new[] { 820, 910, 1040, 1120, 1224, 1366, 1770, 2048 })
        {
            main.Width = width;
            main.Height = width == 820 ? 620 : 854;
            await Task.Delay(115);
            main.ListScroll.ScrollToEnd();
            await Task.Delay(100);
            var row = Visible(movies);
            var feature = Visible(series).Single();
            Check(row.Length == Math.Min(movies.Children.Count, movies.Columns) &&
                row.All(c => Math.Abs(c.TranslatePoint(new Point(), movies).Y) < .5) &&
                (movies.Next.IsVisible == (movies.Columns < movies.Children.Count)) &&
                !series.Next.IsVisible && feature.ActualWidth >= series.ActualWidth - 1 &&
                InBounds(feature), $"窗口 {width} 像素，榜单保持一行，完整展示剧集海报、播放、选集和更多操作");
            if (width == 820) Capture(main, "shelves-small");
            if (width == 1366) Capture(main, "shelves");
        }
        main.Width = startingWidth;
        main.Height = startingHeight;
        await Task.Delay(180);
        main.ListScroll.ScrollToEnd();
        await Task.Delay(140);
        var initial = Visible(movies);
        Click(movies.Next);
        await Task.Delay(180);
        Check(!movies.Next.IsEnabled && movies.Previous.IsEnabled && movies.First > 0 &&
            Visible(movies)[^1] == movies.Children[^1] && Visible(movies).Length == initial.Length,
            "高分榜末屏补齐整行，最后一张海报可见");
        Capture(main, "shelves-next");
        Click(movies.Previous);
        Check(initial.SequenceEqual(Visible(movies)) && !movies.Previous.IsEnabled, "返回上一组使用原来的海报和按钮");
        ShelfKey(initial[^1], Key.Right);
        Check(Visible(movies)[^1] == movies.Children[initial.Length], "键盘跨越屏幕边缘后仅前移一个位置");
        ShelfKey(Visible(movies)[0], Key.Home);
        ShelfKey(Visible(movies)[0], Key.End);
        await Task.Delay(150);
        Check(Visible(movies)[^1] == movies.Children[^1] &&
            movies.Children.OfType<PosterCard>().Select(c => c.Image.Source).SequenceEqual(art),
            "翻看高分榜不重新加载图片，Home 和 End 可直达首尾");
        int before = movies.First;
        main.ListScroll.ScrollToEnd();
        await Task.Delay(150);
        double offset = main.ListScroll.VerticalOffset;
        Click(movies.More);
        await Until(() => main.CatalogTools.IsVisible && main.Cards.Children.Count == 9, "高分榜未展开全部电影");
        Click(main.Back);
        await Until(() => Movies()?.First == before && Series() != null && Math.Abs(main.ListScroll.VerticalOffset - offset) < 2,
            "返回首页没有恢复高分榜位置或纵向滚动位置");
        Check(Movies() != movies && !Movies()!.Next.IsEnabled, "展开全部再返回，保留原推荐行和所在分组");
        Click(Visible(Series()!).Single().SeriesEpisodes!);
        await Until(() => main.EpisodeTools.IsVisible && main.Cards.Children.Count == 2, "追剧精选未打开选集");
        Check(main.Cards.Children.OfType<PosterCard>().All(card => card.Item.Type == "Episode"),
            "追剧精选可直接进入有两集的第一季");
        Click(main.Back);
        await Until(() => Movies()?.First == before && Series() != null, "从选集未回到原来的发现页");
        Click(Movies()!.Previous);
        main.ListScroll.ScrollToTop();
        await Task.Delay(150);
        await CheckSeveralSeriesAsync(Visible(Series()!).Single(), Movies()!.Children.OfType<PosterCard>().ToArray(), InBounds);
    }

    private static async Task CheckSeveralSeriesAsync(PosterCard first, PosterCard[] art,
        Func<PosterCard, bool> inBounds)
    {
        int seen = 0;
        var panel = new StackPanel();
        var host = new Window
        {
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
            Style = (Style)Application.Current.FindResource("Shell"), Width = 1224, Height = 328, Content = panel
        };
        // 横排按钮样式来自实际浏览窗口。另开的离屏窗口只用于精确约束内容宽度。
        var row = new PosterShelf(Window.GetWindow(first)!, "追剧精选", 0, saved => seen = saved);
        panel.Children.Add(row.Heading);
        panel.Children.Add(row);
        string? opened = null, played = null;
        for (int i = 0; i < 9; i++)
        {
            var movie = art[i].Item;
            var item = first.Item with
            {
                Id = i.ToString(),
                Name = i == 0 ? "沿着群山一路远行，路上遇到的二十段故事与往事" : movie.Name,
                Overview = i == 2 ? null : first.Item.Overview + first.Item.Overview,
                CommunityRating = i == 3 ? null : movie.CommunityRating
            };
            var card = new PosterCard(item, (sender, _) => opened = ((PosterCard)sender).Item.Id,
                PosterKind.SeriesPick, quick: source => { played = source.Item.Id; return Task.CompletedTask; });
            card.SetPoster(i == 2 ? null : art[i].Image.Source);
            row.Children.Add(card);
        }
        Show(host);
        try
        {
            PosterCard[] Cards() => row.Children.OfType<PosterCard>().Where(c => c.IsVisible).ToArray();
            async Task Fit(int width)
            {
                // Windows 会按显示器限制窗口宽度，离屏内容仍需按指定宽度完整排版。
                panel.Width = width;
                host.Width = width;
                row.FitSeries(width);
                await Task.Delay(80);
                host.UpdateLayout();
                var cards = Cards();
                Check(Math.Abs(row.ActualWidth - width) < 1 && cards.Length == Math.Max(1, width / 415) && cards.All(card =>
                    inBounds(card) && card.TranslatePoint(new Point(), row).Y < 1 &&
                    card.TranslatePoint(new Point(card.ActualWidth, 0), row).X <= row.ActualWidth + 1),
                    $"剧集横排 {width} 像素 · {cards.Length} 张，长标题与缺失图片不挤压操作");
            }
            foreach (int width in new[] { 632, 659, 660, 829, 830, 1244, 1245, 1660, 2040, 1245 })
                await Fit(width);
            Capture(host, "series-grid");
            const ModifierKeys shift = ModifierKeys.Shift;
            Check(!row.Scroll(-120, ModifierKeys.None, 1) && !row.Scroll(-120, shift | ModifierKeys.Control, 2) &&
                row.Scroll(-40, shift, 10) && row.Scroll(-40, shift, 15) && row.First == 0 &&
                row.Scroll(-40, shift, 20) && seen == 3 && row.First == 3 && Cards()[0].Item.Id == "3",
                "保留普通纵向滚动，Shift 配合高精度滚轮累积到一格才翻到下一组");
            row.Scroll(-80, shift, 40);
            row.Scroll(60, shift, 60);
            row.Scroll(60, shift, 710);
            Check(row.First == 3 && row.Scroll(60, shift, 720) && row.First == 0 && seen == 0,
                "滚轮反向或长时间停顿后重新累计，不会误翻页");
            Click(row.Next);
            Click(row.Next);
            Check(row.First == 6 && seen == 6 && !row.Next.IsEnabled, "多剧横排可翻至最后一组");
            await Fit(1660);
            Check(row.First == 5 && seen == 5 && Cards()[^1].Item.Id == "8", "拉宽后向前补齐卡片并更新记忆位置");
            Click(Cards()[^1].QuickPlay!);
            Click(Cards()[1].SeriesEpisodes!);
            Check(played == "8" && opened == "6", "翻页后播放与选集按钮分别指向当前剧集");
        }
        finally { host.Close(); }
    }
}
