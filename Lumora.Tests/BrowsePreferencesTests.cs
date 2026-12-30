using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Lumora.Windows;
using Lumora.Windows.Server;

internal static partial class Program
{
    private static async Task CheckBrowseSettingsAsync(string address, string local)
    {
        var folder = Path.Combine(Path.GetDirectoryName(local)!, "浏览设置");
        var settings = Path.Combine(folder, "windows.json");
        var browsing = Path.ChangeExtension(settings, ".browse.json");
        var viewer = Path.Combine(folder, "viewer.json");
        var initial = new ViewerSettings(Speed: 1.5, PreviewFrames: true);
        initial.Write(viewer);
        var main = new MainWindow(settings);
        Show(main);
        main.NameBox.Text = "admin";
        main.Password.Password = Environment.GetEnvironmentVariable("LUMORA_TEST_PASSWORD")!;
        main.ServerBox.Text = address;
        main.Remember.IsChecked = true;
        Click(main.LoginButton);
        IEnumerable<PosterCard> Cards() => main.Cards.Children.OfType<PosterCard>();
        Button Link(Shelf section) => main.Links.Children.OfType<Button>().Single(b => b.Tag is View v && v.Shelf == section);
        void Pick(SearchKind kind) => main.ScopeMenu().Items.OfType<MenuItem>().Single(m => Equals(m.Tag, kind))
            .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await Until(() => main.Discovery.IsVisible && Cards().Any() && File.Exists(settings), "首页未加载");
        void CheckText()
        {
            main.UpdateLayout();
            var box = main.SearchBox;
            var field = (ScrollViewer)box.Template.FindName("PART_ContentHost", box);
            var first = box.GetRectFromCharacterIndex(0);
            var last = box.GetRectFromCharacterIndex(box.Text.Length - 1, true);
            var origin = field.TranslatePoint(new Point(), box);
            Console.WriteLine($"字符 · {box.Text.Length} 字，范围 {first.Left}—{last.Right} / 实际视口 {field.ViewportWidth} / 可滚动 {field.ScrollableWidth}");
            Check(!first.IsEmpty && !last.IsEmpty && first.Left >= origin.X - 1 &&
                last.Right <= origin.X + field.ActualWidth + 1 && field.ViewportWidth >= 62 &&
                field.ScrollableWidth < 1 && last.Right - first.Left > 20, "搜索词首尾字符都在实际可见范围内");
        }
        var login = File.ReadAllText(settings);
        var playerPrefs = File.ReadAllText(viewer);
        Check(main.CurrentScope == SearchKind.General && !File.Exists(browsing) && main.ScopeLabel.Text == "综合",
            "首次进入仍默认综合搜索，不额外写入浏览记录");
        main.SearchBox.Text = "远山";
        await Until(() => main.Hints.Children.Count == 1, "搜索建议没有返回电影");
        var old = (Button)main.Hints.Children[0];
        var filter = main.HintKinds.Children.OfType<Button>().Single(b => Equals(b.Tag, SearchKind.Series));
        var oldScope = main.HintKinds.Children.OfType<Button>().Single(b => Equals(b.Tag, SearchKind.Movie));
        await Task.Delay(180);
        Capture(main, "search-movie");
        Click(filter);
        Click(old);
        Click(oldScope);
        await Until(() => main.SearchPanel.IsVisible && main.HintLabel.Text.Contains("没有匹配"), "切换剧集未重新查询建议");
        Capture(main, "search-empty");
        Check(main.SubPage.Content == null && main.Hints.Children.Count == 0 && main.CurrentScope == SearchKind.Series,
            "类型切换后旧建议无法打开其他类型的详情");
        main.SearchBox.Text = "山海";
        await Until(() => main.Hints.Children.Count == 1, "没有剧集建议");
        Check(main.Hints.Children[0] is Button { Tag: MediaItem { Type: "Series", Id: "film1" } },
            "剧集建议返回剧名");
        await Task.Delay(300);
        CheckText();
        Capture(main, "search-scope");
        Click(main.SearchMore);
        await Until(() => Cards().Count() == 1 && Cards().First().Item.Id == "film1" && !main.SearchPanel.IsVisible, "结果未返回");
        Check(main.RangeOptions.Visibility == Visibility.Collapsed && main.Heading.Text.Contains("剧集"),
            "完整结果与建议范围一致，整剧不显示按视频格式筛选");
        main.SearchBox.Text = "星空";
        Pick(SearchKind.Episode);
        await Until(() => main.Hints.Children.Count == 1 && main.Hints.Children[0] is Button
            { Tag: MediaItem { Type: "Episode", Id: "film3" } }, "单集名称查询失败");
        await InspectSuggestionsAsync(main);
        SendKey(main.SearchBox, Key.Enter);
        await Until(() => Cards().Count() == 1 && Cards().First().Item.Id == "film3", "未切换到单集结果");
        Check(main.Heading.Text.Contains("单集") && main.ScopeLabel.Text == "单集", "回车展示单集详情入口");
        var stale = main.ScopeMenu().Items.OfType<MenuItem>().Single(m => Equals(m.Tag, SearchKind.Series));
        Pick(SearchKind.Movie);
        await Until(() => main.Empty.Text.Contains("没有匹配的电影") && !Cards().Any(), "当前搜索页切换类型未刷新");
        stale.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Check(main.CurrentScope == SearchKind.Movie && main.SearchBox.Text == "星空", "旧页面范围菜单失效，切换保留搜索词");
        await main.SetSearchKindAsync(SearchKind.Episode);
        await Until(() => Cards().Count() == 1 && Cards().First().Item.Id == "film3", "相同词跨类型缓存串用");
        Check(main.Empty.Text == "" && main.RangeOptions.Visibility == Visibility.Visible, "切回单集复用正确的结果与筛选器");
        await CheckEpisodeResultsAsync(main, Cards().Single());
        main.Width = main.MinWidth;
        main.Height = main.MinHeight;
        await Task.Delay(360);
        var field = (ScrollViewer)main.SearchBox.Template.FindName("PART_ContentHost", main.SearchBox);
        var start = field.TranslatePoint(new Point(), main.SearchArea);
        var scopeEnd = main.ScopeButton.TranslatePoint(new Point(main.ScopeButton.ActualWidth, 0), main.SearchArea);
        var action = main.SearchAction.TranslatePoint(new Point(), main.SearchArea);
        Console.WriteLine($"搜索框 · 宽 {main.SearchArea.ActualWidth} / 范围 {scopeEnd.X} / 输入 {start.X}—{start.X+field.ActualWidth} / 操作 {action.X}");
        Check(field.ActualWidth >= 70 && scopeEnd.X < start.X && action.X >= start.X + field.ActualWidth,
            "最小窗口范围按钮、输入区和清空三者不重叠");
        CheckText();
        Capture(main, "search-small");
        Click(main.SearchAction);
        await Until(() => main.Discovery.IsVisible && Cards().Any(), "清空搜索没有返回首页");
        Click(Link(Shelf.Movies));
        await Until(() => Cards().Count() > 5 && Cards().All(c => c.Item.Type == "Movie"), "电影列表未加载");
        await main.SetOrderAsync(CatalogOrder.SortName);
        Click(main.Direction);
        await Until(() => Cards().Count() > 5 && Equals(main.Direction.Content, "\uE74B"), "未切换为降序");
        var ids = Cards().Select(c => c.Item.Id).ToArray();
        Click(main.LayoutButton);
        Check(Equals(main.LayoutButton.Content, "\uE80A"), "切换列表视图");
        Click(Link(Shelf.Series));
        await Until(() => Cards().FirstOrDefault()?.Item.Type == "Series", "切换到剧集失败");
        Check(main.SortLabel.Text == "入库时间", "电影排序不会应用到剧集");
        Check(Equals(main.LayoutButton.Content, "\uE8FD"), "电影改用列表后剧集仍为海报");
        await main.SetOrderAsync(CatalogOrder.ProductionYear);
        Click(Link(Shelf.Movies));
        await Until(() => Cards().Count() == ids.Length, "恢复电影失败");
        Check(main.SortLabel.Text == "名称" && Equals(main.Direction.Content, "\uE74B") &&
            Cards().Select(c => c.Item.Id).SequenceEqual(ids), "返回电影列表恢复名称降序和原顺序");
        Check(login == File.ReadAllText(settings) && playerPrefs == File.ReadAllText(viewer),
            "搜索和布局操作不重写登录凭据与播放偏好");
        var stored = File.ReadAllText(browsing);
        using (var doc = JsonDocument.Parse(stored))
        {
            static bool Safe(JsonElement token) => token.ValueKind switch
            {
                JsonValueKind.Number or JsonValueKind.False or JsonValueKind.True or JsonValueKind.Null => true,
                JsonValueKind.Object => token.EnumerateObject().All(p => Safe(p.Value)),
                _ => false
            };
            Check(Safe(doc.RootElement) && stored.Length < 512, "落盘只有枚举和布尔开关，不包含搜索词、设备或媒体记录");
        }
        Click(main.OpenSettings);
        var pane = (SettingsPane)main.SubPage.Content!;
        Click(pane.Operations);
        await Until(() => pane.Account.IsVisible && pane.StepChoice.IsVisible && pane.Account.ActualWidth > 0,
            "登录后窄窗口未显示完整的设置导航");
        main.UpdateLayout();
        Check(pane.Account.TranslatePoint(new Point(pane.Account.ActualWidth, 0), pane).X <= pane.ActualWidth &&
              pane.StepChoice.TranslatePoint(new Point(pane.StepChoice.ActualWidth, 0), pane).X <= pane.ActualWidth,
            "最小窗口下登录后的六个设置标签和步长按钮不被裁掉");
        Capture(main, "input-signed-small");
        main.Close();
        var again = new MainWindow(settings);
        Show(again);
        await Until(() => again.Discovery.IsVisible && again.Cards.Children.Count > 1, "重新登录后首页未就绪");
        Check(again.CurrentScope == SearchKind.Episode && again.SearchBox.Text == "" && again.ScopeLabel.Text == "单集",
            "新窗口重读类型，搜索框不恢复内容");
        Click(again.Links.Children.OfType<Button>().Single(b => b.Tag is View { Shelf: Shelf.Movies }));
        await Until(() => again.Cards.Children.Count == ids.Length, "重新打开后电影页未完成");
        Check(again.SortLabel.Text == "名称" && Equals(again.LayoutButton.Content, "\uE80A") &&
            again.Cards.Children.OfType<PosterCard>().Select(c => c.Item.Id).SequenceEqual(ids),
            "重新打开后按名称降序展示电影列表");
        Click(again.Links.Children.OfType<Button>().Single(b => b.Tag is View { Shelf: Shelf.Series }));
        await Until(() => again.Cards.Children.OfType<PosterCard>().Any(c => c.Item.Type == "Series"), "重开后未恢复剧集");
        Check(again.SortLabel.Text == "出品年份" && Equals(again.LayoutButton.Content, "\uE8FD"),
            "重新打开后剧集保留独立排序和海报布局");
        Click(again.Links.Children.OfType<Button>().Single(b => b.Tag is View { Shelf: Shelf.Recent }));
        await Until(() => again.Discovery.IsVisible && again.Best.IsVisible, "未显示发现页签");
        Click(again.Best);
        await Until(() => again.Heading.Text == "高分榜" && again.Cards.Children.Count > 1, "高分榜无法打开");
        Check(again.SortLabel.Text == "评分" && Equals(again.Direction.Content, "\uE74B"), "预设榜单维持评分降序");
        again.Close();
        File.WriteAllText(browsing, """{"Search":111,"Movies":{"Key":-1,"Ascending":true}}""");
        var bad = BrowsePreferences.Read(browsing);
        var defaultView = new View(Shelf.Movies, "电影");
        Check(bad.Search == SearchKind.General && bad.Apply(defaultView) == defaultView, "未知搜索和排序值降级为默认");
        File.WriteAllText(browsing, """{"List":true,"Movies":{"Key":1,"Ascending":true}}""");
        var legacy = BrowsePreferences.Read(browsing);
        var next = legacy.Remember(defaultView, false);
        Check(legacy.IsList(defaultView) && !next.IsList(defaultView) && next.IsList(new View(Shelf.Series, "剧集")) &&
            next.Apply(defaultView) is { Order: CatalogOrder.SortName, Ascending: true },
            "旧共享布局可按频道单独覆盖，不改变其他频道和原排序");
        var top = new View(Shelf.AllRecent, "高分榜", Order: CatalogOrder.CommunityRating);
        var fresh = new View(Shelf.AllRecent, "新入库");
        next = next.Remember(top, true).Remember(top);
        Check(next.IsList(top) && next.Apply(fresh) == fresh && next.Apply(top) == top,
            "仅记忆发现页榜单布局，评分和入库时间不串用");
        var views = new[] { Shelf.Movies, Shelf.Series, Shelf.Library, Shelf.Search, Shelf.Favorites }
            .Select((s, i) => new View(s, "测试", Order: (CatalogOrder)(i % 4), Ascending: i % 2 == 0)).ToList();
        foreach (var view in views) next = next.Remember(view, !view.Ascending).Remember(view);
        next.Write(browsing);
        var saved = BrowsePreferences.Read(browsing);
        Check(views.All(v => saved.IsList(v) != v.Ascending &&
                 saved.Apply(new View(v.Shelf, v.Title)) == v) && new FileInfo(browsing).Length < 512,
            "五组频道各自恢复布局、排序和方向，无需保存媒体库标识");
        File.WriteAllText(browsing, "{");
        Check(BrowsePreferences.Read(browsing) == new BrowsePreferences(), "偏好损坏时仍能正常搜索");
    }
}
