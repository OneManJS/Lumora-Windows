using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Lumora.Windows;
using Lumora.Windows.Playback;
using Lumora.Windows.Server;

internal static partial class Program
{
    private static async Task CheckContinuationAsync(MainWindow main)
    {
        PosterCard[] Cards() => main.Cards.Children.OfType<PosterCard>().ToArray();
        bool VisibleReady() => Cards().Where(card =>
        {
            double y = card.TranslatePoint(new Point(), main.ListScroll).Y;
            return y < main.ListScroll.ViewportHeight && y + card.ActualHeight > 0;
        }).All(card => card.Revealed && card.IsArrangeValid && card.Image.IsVisible);
        var first = Cards()[0];
        await Observe(() => main.ListScroll.ScrollableHeight > 400, "第一页不可滚动");
        using var probe = new InputMonitor();
        for (var page = 2; page <= 3; page++)
        {
            double offset = main.ListScroll.ScrollableHeight - 90;
            probe.Begin();
            var firstRow = System.Diagnostics.Stopwatch.StartNew();
            main.ListScroll.ScrollToVerticalOffset(offset);
            int last = (page - 1) * 30;
            int columns = Math.Max(1, (int)Math.Floor(main.Cards.ActualWidth / first.ActualWidth));
            await Observe(() => main.Cards.Children.Count >= last + columns &&
                ((PosterCard)main.Cards.Children[last + columns - 1]).ActualHeight > 0 &&
                Cards().Skip(last).Take(columns).All(c => c.Revealed && c.IsArrangeValid), "第一行未排版");
            Console.WriteLine($"计时 · 第 {page} 页新增一行（{columns} 张）完成排版 {firstRow.ElapsedMilliseconds} ms");
            await Observe(() => main.Cards.Children.Count == page * 30 &&
                main.ListScroll.ScrollableHeight > offset + 120, "未自动接续浏览下一页");
            probe.End($"接上第 {page} 页");
            Check(ReferenceEquals(Cards()[0], first) && Math.Abs(main.ListScroll.VerticalOffset - offset) < 1 &&
                Cards().Select(c => c.Item.Id).Distinct().Count() == page * 30, "续接页面无重复、不跳动、不重建旧卡片");
        }
        main.ListScroll.ScrollToEnd();
        await Observe(() => VisibleReady() && Cards().TakeLast(7).All(c => c.Image.Source != null), "末屏海报没有补齐");
        Check(Cards().Length == 90 && main.Next.IsEnabled && main.TopOfList.IsVisible, "最多保留 90 张卡片，之后可继续翻页");
        Capture(main, "continuous");
        var item = Cards()[^1];
        var scroll = main.ListScroll.VerticalOffset;
        Click(item);
        await Observe(() => main.SubPage.Content is DetailPane, "末尾卡片无法进入详情");
        Click(main.Back);
        Check(main.Cards.Children.Contains(item) && Math.Abs(main.ListScroll.VerticalOffset - scroll) < 1,
            "从详情返回末尾影片，保持扩展后的列表和位置");
        probe.Begin();
        Click(main.LayoutButton);
        await Observe(() => Cards().Length == 90 && Cards()[0].ActualWidth > 500 &&
            main.ListScroll.VerticalOffset > scroll && VisibleReady(), "长目录没有切到列表视图");
        probe.End("90 张海报切换为列表");
        Check(ReferenceEquals(Cards()[^1], item), "切换列表顺序不变，复用已有卡片和图片请求");
        Click(main.LayoutButton);
        await Observe(() => Cards().Length == 90 && Cards()[0].ActualWidth is > 80 and < 400 &&
            Math.Abs(main.ListScroll.VerticalOffset - scroll) < 3 && VisibleReady(), "长目录切回海报未回到原行");
        probe.End("90 项列表切回海报");
        for (int i = 0; i < 4; i++) Click(main.LayoutButton);
        await Observe(() => VisibleReady() && Math.Abs(main.ListScroll.VerticalOffset - scroll) < 3,
            "连续切换布局后位置错乱");
        Check(ReferenceEquals(Cards()[^1], item), "连续切换布局后保持原项");
        foreach (double fraction in new[] { .31, .7, .03, .5 })
        {
            main.ListScroll.ScrollToVerticalOffset(main.ListScroll.ScrollableHeight * fraction);
            await Task.Delay(18);
        }
        await Observe(() => Math.Abs(main.ListScroll.VerticalOffset - main.ListScroll.ScrollableHeight / 2) < 1 &&
            VisibleReady() && Cards().All(c =>
            {
                double top = c.TranslatePoint(new Point(), main.ListScroll).Y;
                return top >= main.ListScroll.ViewportHeight || top + c.ActualHeight <= 0 ||
                    c.Item.ImageTag == null || c.Image.Source != null;
            }), "快速跳转后未优先展开当前视口并补齐海报");
        Check(Cards()[45].Image.Source != null && Cards()[45].Revealed, "连续拖动滚动条后补齐整屏可见海报");
        Click(main.TopOfList);
        await Observe(() => main.ListScroll.VerticalOffset < 1, "未能回到顶部");
        await Observe(() => Cards().Take(7).All(c => c.Item.ImageTag == null || c.Image.Source != null),
            "回到顶部未补齐可见海报");
        var seen = Cards().Select(c => c.Item.Id).ToHashSet();
        Click(main.Next);
        await Observe(() => Cards().Length == 9 && main.Previous.IsEnabled, "未读到第 4 页剩余条目");
        Check(!main.Next.IsEnabled && Cards().All(c => !seen.Contains(c.Item.Id)) &&
            main.PageInfo.Text.Contains("第 4 页"), "手动翻页从未加载的部分开始");
    }

    private static async Task ScrollChecksAsync(MainWindow main)
    {
        await Observe(() => main.ListScroll.ScrollableHeight > 420, "大目录没有足够滚动范围");
        await Observe(() => main.Cards.Children.OfType<PosterCard>().Take(7)
            .All(c => c.Item.ImageTag == null || c.Image.Source != null), "首行图片未加载");
        var tail = main.Cards.Children.OfType<PosterCard>().Last();
        Check(tail.Item.ImageTag != null && tail.Image.Source == null && !tail.Revealed,
            "首屏不提前为远处行展开模板或下载海报");
        void Move(int delta) => main.ListScroll.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice,
            Environment.TickCount, delta) { RoutedEvent = Mouse.PreviewMouseWheelEvent });
        if (SystemParameters.WheelScrollLines > 0)
        {
            for (int i = 0; i < 12; i++) Move(-10);
            await Observe(() => main.ListScroll.VerticalOffset > 0, "触摸板没有移动");
            double step = Math.Min(main.ListScroll.ViewportHeight * .9, SystemParameters.WheelScrollLines * 34d);
            Check(Math.Abs(main.ListScroll.VerticalOffset - step) < 2, "同帧触摸板微小输入合并，不丢步");
            using var input = new InputMonitor();
            input.Begin();
            for (int i = 0; i < 5; i++) { Move(-120); await Task.Delay(28); }
            await Task.Delay(190);
            input.End("连续五次滚轮与停止");
            var before = main.ListScroll.VerticalOffset;
            Move(120);
            await Observe(() => main.ListScroll.VerticalOffset < before, "滚轮未响应反向输入");
            await Task.Delay(200);
            Check(Math.Abs(main.ListScroll.VerticalOffset - Math.Max(0, before - step)) < 2, "反向滚轮不会继续向下滑动");
        }
        main.ListScroll.ScrollToVerticalOffset(430);
        await Observe(() => Math.Abs(main.ListScroll.VerticalOffset - 430) < 1, "移动到中间行失败");
        double Top(PosterCard card) => card.TranslatePoint(new Point(), main.ListScroll).Y;
        var old = main.Cards.Children.OfType<PosterCard>().First(c => Top(c) + c.ActualHeight > 60);
        var id = old.Item.Id;
        Click(main.LayoutButton);
        PosterCard Find() => main.Cards.Children.OfType<PosterCard>().Single(c => c.Item.Id == id);
        await Observe(() => Find().ActualWidth > 500 && Top(Find()) < 4 && Top(Find()) + Find().ActualHeight > 0 &&
            Find().QuickPlay!.IsVisible,
            "切换列表后目标影片不在原来的位置");
        var listed = Find();
        Check(listed.QuickPlay!.IsVisible && listed.QuickMenu!.IsVisible &&
            (old.Image.Source == null || ReferenceEquals(old.Image.Source, listed.Image.Source)), "列表保留当前影片、海报和常驻操作");
        Click(main.LayoutButton);
        await Observe(() => Find().ActualWidth is > 80 and < 400 && Math.Abs(430 - main.ListScroll.VerticalOffset) < 4,
            "恢复海报后偏离原滚动位置");
        Check(main.ListScroll.VerticalOffset > 420, "海报和列表双向切换保留可见影片及行内位置");
        main.SearchBox.Text = "远方";
        await Observe(() => main.Hints.Children.Count == 1, "未显示搜索建议");
        var entry = (Button)main.Hints.Children[0];
        var result = (MediaItem)entry.Tag;
        var play = ((DockPanel)entry.Content).Children.OfType<Button>().Single();
        Click(play);
        await Observe(() => main.ActivePlayer != null, "搜索一键播放未启动");
        var selected = main.ActivePlayer!;
        await Ready(selected);
        Check(main.SubPage.Content == null && !main.SearchPanel.IsVisible && selected.CurrentId == result.Id,
            "搜索建议直接播放所选影片，无须先开详情");
        await Close(selected);
        Check(main.ListScroll.VerticalOffset > 420, "搜索直播放完返回原位置");
        Move(-120);
    }
}
