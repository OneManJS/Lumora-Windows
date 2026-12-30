using System.IO;
using System.Windows;
using System.Windows.Controls;
using Lumora.Windows;
using Lumora.Windows.Playback;
using Lumora.Windows.Server;

internal static partial class Program
{
    private static async Task CheckResumeActionsAsync(string address, string local)
    {
        var password = Environment.GetEnvironmentVariable("LUMORA_TEST_PASSWORD")!;
        using var seed = new LibraryClient(new Uri(address), "resume-seed");
        await seed.LoginAsync("同行者", password, None);
        foreach (var (id, position) in new[] { ("film7", 19), ("film8", 44), ("film3", 55), ("film11", 30), ("film12", 38) })
        {
            var item = await seed.DetailsAsync(id, None);
            var report = new PlaybackReporter(seed, new PlaybackTarget(item, item.DefaultSource));
            report.Record(new Sample(position, 85, true, 1, 55, false, 1, -1), true);
            await report.StopAsync(false);
            Check(report.Healthy, $"建立隔离的续播记录 {id}");
        }
        await seed.FavoriteAsync("film12", true, None);
        var saved = await seed.DetailsAsync("film12", None);
        var resume = new View(Shelf.Resume, "继续观看");
        async Task<string[]> Latest() => (await seed.BrowseAsync(resume, None)).Items.Select(i => i.Id).ToArray();
        var original = await Latest();
        Check(original.Length == 5 && original.First() == "film12" && saved.UserData is
            { IsFavorite: true, Played: false, PlaybackPositionTicks: 380_000_000 }, "准备五部不同时间的续播影片及收藏");

        var main = new MainWindow(Path.Combine(Path.GetDirectoryName(local)!, "resume", "windows.json"));
        Show(main);
        main.NameBox.Text = "同行者";
        main.Password.Password = password;
        main.ServerBox.Text = address;
        Click(main.LoginButton);
        string[] Row() => main.ResumeRow.Children.OfType<Button>().Select(b => b.Tag!.ToString()!).ToArray();
        string[] List() => main.Cards.Children.OfType<PosterCard>().Select(b => b.Item.Id).ToArray();
        await Until(() => Row().Length == 4, "首页没有显示续播行");
        Check(Row().SequenceEqual(original.Take(4)), "首页续播顺序与服务端一致");
        var first = main.ResumeRow.Children.OfType<Button>().First();
        var menu = first.ContextMenu;
        Check(menu.Items.OfType<MenuItem>().Any(i => Equals(i.Header, "从头播放")) &&
            menu.Items.OfType<MenuItem>().Any(i => Equals(i.Header, "查看详情")), "首页续播卡片支持从头播放和查看详情");
        ClickEntry(menu, "从继续观看中隐藏");
        ClickEntry(menu, "从继续观看中隐藏");
        await Until(() => main.UndoResume.IsVisible && main.UndoResume.IsEnabled && Row().SequenceEqual(original.Skip(1)),
            "隐藏后首页未补齐第四部影片");
        Check((await Latest()).SequenceEqual(original.Skip(1)) &&
            (await seed.DetailsAsync(saved.Id, None)).UserData == saved.UserData,
            "连点隐藏后同步其他客户端，进度、收藏和已看状态完全保留");
        await Task.Delay(350);
        Capture(main, "resume-undo");
        Click(main.UndoResume);
        Click(main.UndoResume);
        await Until(() => !main.ResumeNotice.IsVisible && Row().SequenceEqual(original.Take(4)), "未能恢复首页续播项");
        Check((await Latest()).SequenceEqual(original), "撤销后恢复原有顺序，不将较早的观看记录置顶");

        Click(main.Links.Children.OfType<Button>().Single(b => b.Tag is View { Shelf: Shelf.Resume }));
        await Until(() => List().SequenceEqual(original) && main.Cards.IsVisible, "独立续播列表未加载");
        await Until(() => main.Cards.Children.OfType<PosterCard>().All(c =>
            c.ResumeMeter?.IsVisible == true && (c.Image.Source != null || c.Item.ImageTag == null)), "续播卡片加载失败");
        var featured = main.Cards.Children.OfType<PosterCard>().First();
        var episode = main.Cards.Children.OfType<PosterCard>().Single(c => c.Item.Id == "film3");
        Check(featured.ResumeMeter!.Label.Contains("00:38") && featured.ResumeMeter.Label.Contains("00:47") &&
            Math.Abs(featured.ResumeMeter.Fraction - 38d / 85) < .01, "续播卡片位置、剩余时间与条形进度一致");
        Check(episode.ResumeSubtitle!.Text.Contains("第 1 季") && episode.ResumeSubtitle.Text.Contains("第 1 集") &&
            episode.ResumeSubtitle.Text.Contains(episode.Item.Name), "续播剧集卡片同时展示季、集号和单集名称");
        await Task.Delay(250);
        Capture(main, "resume-shelf");
        var size = new Size(main.Width, main.Height);
        foreach (var width in new[] { main.MinWidth, 970, 1150, 1172, 1332, 1580, 1840, 2020 })
        {
            main.Width = width;
            main.Height = width == main.MinWidth ? main.MinHeight : size.Height;
            await Task.Delay(160);
            var restart = featured.ResumeRestart!;
            var later = featured.QuickLater!;
            Check(restart.ActualWidth >= 75 && restart.TranslatePoint(new Point(restart.ActualWidth, 0), featured).X <
                later.TranslatePoint(new Point(), featured).X && later.TranslatePoint(new Point(later.ActualWidth, 0), featured).X <= featured.ActualWidth &&
                featured.ResumeMeter.TranslatePoint(new Point(0, featured.ResumeMeter.ActualHeight), featured).Y <
                restart.TranslatePoint(new Point(), featured).Y, $"续播时间与三个操作无重叠，窗口 {width} 像素");
            if (width == main.MinWidth) Capture(main, "resume-shelf-small");
        }
        main.Width = size.Width;
        main.Height = size.Height;
        await Task.Delay(170);
        Click(featured.QuickLater!);
        Check(featured.QuickLater!.ToolTip as string == "从稍后看移除" && main.ActivePlayer == null,
            "续播卡片可直接加入稍后看，不误触播放");
        Click(featured.QuickLater!);
        var card = main.Cards.Children.OfType<PosterCard>().ElementAt(2);
        var actions = main.ShowActions(card, false)!;
        ClickEntry(actions, "从继续观看中隐藏");
        actions.IsOpen = false;
        await Until(() => main.UndoResume.IsVisible && main.UndoResume.IsEnabled &&
            List().SequenceEqual(original.Where(id => id != card.Item.Id)), "独立续播列表隐藏或排序失败");
        await Until(() => main.Cards.Children.OfType<PosterCard>().All(c => c.ResumeMeter?.IsVisible == true),
            "隐藏后续播卡片未恢复");
        Capture(main, "resume-list-hidden");
        Click(main.UndoResume);
        await Until(() => List().SequenceEqual(original) && !main.ResumeNotice.IsVisible, "独立列表无法撤销隐藏");
        ClickEntry(actions, "从继续观看中隐藏");
        Click(card.ResumeRestart!);
        await Task.Delay(280);
        Check(main.ActivePlayer == null && !main.UndoResume.IsVisible && (await Latest()).SequenceEqual(original),
            "撤销后保留原时间顺序，已失效的卡片菜单不能再次隐藏");
        var last = main.ShowActions(main.Cards.Children.OfType<PosterCard>().Last(), false)!;
        ClickEntry(last, "从继续观看中隐藏");
        last.IsOpen = false;
        await Until(() => main.UndoResume.IsVisible && main.UndoResume.IsEnabled && List().Length == 4, "退出前隐藏未完成");
        await Until(() => main.Cards.Children.OfType<PosterCard>().First().ResumeRestart?.IsVisible == true,
            "从头播放按钮未显示");
        EventManager.RegisterClassHandler(typeof(PlayerView), FrameworkElement.LoadedEvent,
            new RoutedEventHandler((sender, _) => ((PlayerView)sender).Silent = true));
        var active = main.Cards.Children.OfType<PosterCard>().First();
        Click(active.QuickPlay!);
        await Until(() => main.ActivePlayer != null, "卡片未直接播放");
        var resumed = main.ActivePlayer!;
        await Ready(resumed);
        Check(resumed.CurrentId == active.Item.Id && resumed.Timeline.Value is > 37 and < 43,
            "直接继续播放从最新断点开始");
        await Close(resumed);
        await Until(() => active.ResumeRestart!.IsVisible && active.IsEnabled && main.ActivePlayer == null,
            "续播返回后按钮未恢复");
        Click(active.ResumeRestart!);
        await Until(() => main.ActivePlayer != null, "卡片未从头播放");
        var restarted = main.ActivePlayer!;
        await Ready(restarted);
        Check(restarted.CurrentId == active.Item.Id && restarted.Timeline.Value < 3, "从头播放忽略最新断点");
        restarted.Seek(38);
        await Until(() => restarted.LastSample?.Position is > 37 and < 44, "未恢复测试进度");
        await Close(restarted);
        Click(main.SignOut);
        await Until(() => main.Client == null && main.Welcome.IsVisible, "账号未退出");
        Click(main.UndoResume);
        Check(main.ResumeMessage.Text == "" && !main.ResumeNotice.IsVisible && (await Latest()).Length == 4,
            "退出登录清空隐藏提示，旧撤销操作失效");
        main.Close();
    }
}
