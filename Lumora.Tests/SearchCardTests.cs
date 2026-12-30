using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Lumora.Windows;
using Lumora.Windows.Server;

internal static partial class Program
{
    private static async Task CheckEpisodeResultsAsync(MainWindow main, PosterCard card)
    {
        await Until(() => card.Image.Source is System.Windows.Media.Imaging.BitmapSource { PixelWidth: 640 },
            "单集搜索没有将建议图替换成 640 像素剧照");
        var art = card.Image.Source;
        var state = card.Item.UserData;
        var original = (main.Width, main.Height);
        bool Wide(PosterCard entry)
        {
            var frame = (Grid)entry.Image.Parent;
            return frame.ActualHeight >= 100 && Math.Abs(frame.ActualHeight - frame.ActualWidth * 9 / 16) < 1.2;
        }
        bool Fits()
        {
            main.UpdateLayout();
            var play = card.QuickPlay!;
            var menu = card.QuickMenu!;
            var a = play.TranslatePoint(new Point(), card);
            var b = menu.TranslatePoint(new Point(), card);
            var metadata = VisualElements<TextBlock>(card).Any(t => t.IsVisible &&
                t.Text.Contains("山海之间") && t.Text.Contains("第 1 季") && t.Text.Contains("第 1 集"));
            return Wide(card) && play.IsVisible && menu.IsVisible && a.X + play.ActualWidth <= b.X + 1 &&
                b.X + menu.ActualWidth <= card.ActualWidth && a.Y + play.ActualHeight <= card.ActualHeight &&
                metadata && ReferenceEquals(card.Image.Source, art);
        }
        try
        {
            card.UpdateProgress(new WatchState(TimeSpan.FromSeconds(38).Ticks, false, false));
            foreach (int width in new[] { 820, 888, 1000, 1120, 1320, 1680 })
            {
                main.Width = width;
                main.Height = width > 1120 ? 824 : 565;
                await Task.Delay(125);
                Check(Fits() && VisualElements<TextBlock>(card).Any(t => t.Text == "剩余 00:47"),
                    $"单条搜索结果宽 {width}，保留横向剧照、季集号、剩余时长与快捷播放");
                if (width == 1320) Capture(main, "search-feature");
                Click(main.LayoutButton);
                Check(Fits() && ((Grid)card.Image.Parent).ActualWidth == 208, "切到列表后剧照比例和操作仍完整");
                if (width == 820) Capture(main, "search-line");
                Click(main.LayoutButton);
                Check(Fits() && ((Grid)card.Image.Parent).ActualWidth > 208, "同宽单条结果重新排版并复用剧照");
            }
        }
        finally
        {
            card.UpdateProgress(state ?? new WatchState(0, false, false));
            (main.Width, main.Height) = original;
        }

        var sample = card.Item with { Name = new string('海', 150), SeriesName = new string('山', 180),
            Overview = new string('云', 400), ImageTags = null };
        var deferred = new PosterCard(sample, (_, _) => { }, PosterKind.EpisodeResult,
            quick: _ => Task.CompletedTask, defer: true);
        deferred.Resize(278);
        Check(!deferred.Revealed && deferred.Height is > 210 and < 220, "多条单集按横向尺寸预留位置，不提前生成图文");
        foreach (bool list in new[] { false, true, false })
        {
            deferred.ChangeLayout(list);
            deferred.Resize(list ? 640 : 278);
            deferred.Reveal();
            deferred.Measure(new Size(deferred.Width, double.PositiveInfinity));
            deferred.Arrange(new Rect(0, 0, deferred.Width, deferred.Height));
            Check(Wide(deferred) && deferred.QuickPlay!.Parent != null && deferred.QuickMenu!.Parent != null &&
                deferred.ActualHeight <= deferred.Height, "超长标题缺图结果在横向和列表之间切换，保留画幅与操作");
        }
    }

    private static async Task InspectSuggestionsAsync(MainWindow main)
    {
        double width = main.Width, height = main.Height;
        var original = (Button)main.Hints.Children[0];
        var episode = (MediaItem)original.Tag;
        var frame = ((DockPanel)original.Content).Children.OfType<Grid>().Single();
        Check(frame.Width > frame.Height && main.HintKinds.Children.Count == 5 &&
            AutomationProperties.GetName(original).Contains("S01"), "搜索单集显示横向剧照、季集号与五个快速范围");
        main.Width = main.MinWidth;
        main.Height = main.MinHeight;
        await Task.Delay(160);
        Capture(main, "search-episode");
        try
        {
            // 单条服务结果之外，另造四条长标题、缺图和续播数据，校验上限布局，不发起额外搜索。
            var names = new[] { "星空与海岸线 · 归航", "漫长夜幕里的远方 · 午夜特别加长导演剪辑版 · 第三幕", "星空 2", "星空外传" };
            for (int i = 0; i < names.Length; i++)
            {
                var item = episode with
                {
                    Name = names[i], IndexNumber = i + 2, CommunityRating = i == 2 ? 9.3 : null,
                    RunTimeTicks = TimeSpan.FromHours(2).Ticks, ImageTags = null,
                    UserData = new WatchState(i == 1 ? TimeSpan.FromMinutes(74).Ticks : 0, false, i == 3)
                };
                var (entry, cover) = main.MakeHint(item, -1);
                Check(cover.Source == null && ReferenceEquals(entry.Tag, item), $"缺少剧照的第 {i + 2} 项保留可操作信息");
                main.Hints.Children.Add(entry);
            }
            main.UpdateLayout();
            var last = (Button)main.Hints.Children[4];
            var current = (Button)main.Hints.Children[2];
            Check(main.HintScroll.ScrollableHeight < 1 && main.SearchMore.IsVisible &&
                last.TranslatePoint(new Point(0, last.ActualHeight), main.SearchMore).Y <= 0 &&
                main.SearchPanel.TranslatePoint(new Point(0, main.SearchPanel.ActualHeight), main).Y <= main.ActualHeight,
                "最窄窗口五条建议、类型和查看全部同时可见");
            Check(AutomationProperties.GetName(current).Contains("续播 1:14:00") &&
                AutomationProperties.GetName(last).Contains("已看"), "搜索条目使用续播进度和已看状态");
            SendKey(main.SearchBox, Key.Up);
            Check(last.Background == main.FindResource("Selected"), "向上可直接选择最后一条建议");
            SendKey(main.SearchBox, Key.Down);
            Check(original.Background == main.FindResource("Selected"), "向下循环回到首条建议");
            Capture(main, "search-five-small");
        }
        finally
        {
            main.Width = width;
            main.Height = height;
        }
        // 重新发起同一范围的查找，清掉模拟记录和方向键选择，验证迟到响应不能覆盖当前词。
        main.SearchBox.Text = "远山";
        main.SearchBox.Text = "星空";
        await Until(() => main.Hints.Children.Count == 1 && main.Hints.Children[0] is Button
            { Tag: MediaItem { Type: "Episode", Id: "film3" } }, "更新关键词后单集结果未恢复");
    }
}
