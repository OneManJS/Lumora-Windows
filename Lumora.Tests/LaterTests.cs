using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Lumora.Windows;
using Lumora.Windows.Playback;
using Lumora.Windows.Server;

internal static partial class Program
{
    private static async Task LaterChecksAsync(string address, string file)
    {
        var settings = Path.Combine(Path.GetDirectoryName(file)!, "稍后看", "windows.json");
        var saved = Path.ChangeExtension(settings, ".later");
        var password = Environment.GetEnvironmentVariable("LUMORA_TEST_PASSWORD")!;
        var memory = new LaterList(settings, null);
        Check(memory.Load(false) && memory.Replace(["film8", "film3"]) && !File.Exists(saved) &&
            !memory.Replace(["film8", "film8"]) && !memory.Replace(["film8,film3"]) &&
            !memory.Replace(Enumerable.Range(0, 31).Select(n => $"film{n}")) &&
            memory.Ids.SequenceEqual(["film8", "film3"]), "临时清单不落盘，拒绝重复、分隔符和超量输入");
        EventManager.RegisterClassHandler(typeof(PlayerView), FrameworkElement.LoadedEvent,
            new RoutedEventHandler((sender, _) => ((PlayerView)sender).Silent = true));
        var main = new MainWindow(settings);
        Show(main);
        main.ServerBox.Text = address;
        main.NameBox.Text = "admin";
        main.Password.Password = password;
        main.Remember.IsChecked = true;
        Click(main.LoginButton);
        PosterCard[] Cards() => main.Cards.Children.OfType<PosterCard>().ToArray();
        PosterCard? Find(string id) => Cards().FirstOrDefault(c => c.Item.Id == id);
        string[] Order() => Cards().Select(c => c.Item.Id).ToArray();
        Button Link(Shelf shelf) => main.Links.Children.OfType<Button>().Single(b => b.Tag is View v && v.Shelf == shelf);
        void Action(string id, string label = "加入稍后看")
        {
            var card = Find(id)!;
            var menu = main.ShowActions(card, false, card)!;
            ClickEntry(menu, label);
            menu.IsOpen = false;
        }
        await Until(() => main.Client != null && Find("film7") != null && Find("film1") != null, "登录或加载首页失败");
        var client = main.Client!;
        var season = Find("film1")!;
        var actions = main.ShowActions(season, false, season)!;
        Check(!actions.Items.OfType<MenuItem>().Any(m => m.Header?.ToString()?.Contains("稍后看") == true),
            "不能误把整部剧当作可播放单集");
        actions.IsOpen = false;
        void Hover(PosterCard card, bool enter) =>
            card.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount)
            { RoutedEvent = enter ? Mouse.MouseEnterEvent : Mouse.MouseLeaveEvent });
        var movie = Find("film7")!;
        await Until(() => movie.Revealed && movie.Image.Source != null && movie.IsEnabled, "测试海报未加载");
        Check(movie.QuickLater == null, "鼠标经过前不建立海报浮层内的清单按钮");
        Hover(season, true);
        Check(season.OverlayActive && season.QuickLater == null, "整剧海报浮层不出现加入稍后看");
        Hover(season, false);
        Hover(movie, true);
        var save = movie.QuickLater!;
        Check(save.IsVisible && save.ToolTip as string == "加入稍后看", "电影悬停时提供稍后看");
        Click(save);
        Check(main.ActivePlayer == null && main.SubPage.Content == null && save.ToolTip as string == "从稍后看移除",
            "点击时钟更新清单，不误入详情或播放");
        Hover(movie, false);
        Click(save);
        Check(!movie.OverlayActive && save.ToolTip as string == "从稍后看移除", "已退出的浮层在淡出时不能继续改清单");
        Action("film7", "从稍后看移除");
        Hover(movie, true);
        Check(save.ToolTip as string == "加入稍后看", "右键移除后海报立即同步");
        Click(save);
        Hover(movie, false);
        Action("film8");
        Check(File.Exists(saved) && !Encoding.UTF8.GetString(File.ReadAllBytes(saved)).Contains("film7"),
            "保持登录仅保存加密清单");
        Click(season);
        await Until(() => Find("film3")?.EpisodeDetails != null, "找不到剧集");
        var episode = Find("film3")!;
        Click(save);
        Hover(episode, true);
        await Until(() => episode.Image.Source != null, "单集海报未就绪");
        await Task.Delay(300);
        Capture(main, "episode-actions");
        Check(episode.QuickLater is { IsVisible: true } && episode.EpisodeDetails!.IsVisible,
            "单集横图提供快捷清单并保留详情入口");
        Hover(episode, false);
        Click(episode.EpisodeDetails!);
        await Until(() => main.SubPage.Content is DetailPane { HasDetails: true }, "单集详情未加载");
        var pane = (DetailPane)main.SubPage.Content!;
        Click(pane.SaveLater);
        Check(pane.SaveLater.ToolTip as string == "从稍后看移除", "单集详情可以加入稍后看");
        await Task.Delay(280);
        Capture(main, "later-detail");
        Click(main.Back);
        await Until(() => main.SubPage.Content == null && Find("film6") != null, "无法返回季");
        Action("film6");
        Click(Link(Shelf.Later));
        await Until(() => main.LaterBar.IsVisible, "未进入清单 " + main.Empty.Text);
        Console.WriteLine("批量回读 · " + string.Join(", ", Order()));
        Check(Order().SequenceEqual(["film7", "film8", "film3", "film6"]) && main.PlayLater.IsEnabled &&
            !main.LaterClean.IsVisible, "批量读取电影和单集，以本机添加顺序展示");
        await Until(() => Cards().All(c => c.Revealed && c.Image.Source != null), "清单封面未加载");
        Click((Button)Find("film3")!.ListTools!.Children[0]);
        Check(Order().SequenceEqual(["film7", "film3", "film8", "film6"]) &&
            !Find("film7")!.ListTools!.Children[0].IsEnabled && !Find("film6")!.ListTools!.Children[1].IsEnabled,
            "上移清单项并禁用边界操作");
        var expired = (Button)Find("film8")!.ListTools!.Children[2];
        Click(expired);
        Click(expired);
        Check(main.LaterUndo.IsVisible && Order().SequenceEqual(["film7", "film3", "film6"]),
            "单次移除，旧按钮不能再次写入");
        var savedEpisode = await client.DetailsAsync("film3", None);
        var initialReport = new PlaybackReporter(client, new PlaybackTarget(savedEpisode, savedEpisode.DefaultSource));
        initialReport.Record(new Sample(12.5, 85, true, 1, 45, false, 1, -1), true);
        await initialReport.StopAsync(false);
        Click(main.LaterUndo);
        await Until(() => main.LaterBar.IsVisible && Find("film8")?.Image.Source != null, "撤销后封面未恢复");
        Check(Order().SequenceEqual(["film7", "film3", "film8", "film6"]), "撤销还原原位置");
        await CheckLaterLayoutAsync(main, Find("film7")!, Find("film3")!);
        main.Width = main.MinWidth;
        main.Height = main.MinHeight;
        await Task.Delay(320);
        Capture(main, "later-small");
        var first = Find("film7")!;
        Check(first.ListTools!.TranslatePoint(new Point(first.ListTools.ActualWidth, 0), first).X < first.ActualWidth &&
            main.LaterCount.ActualWidth > 100, "最小窗口仍能排序和播放");
        main.Width = 1250;
        main.Height = 815;
        await Task.Delay(310);
        Capture(main, "later");
        var settingsCopy = JsonSerializer.Deserialize<Preferences>(File.ReadAllText(settings))!;
        var stale = new LaterList(settings, settingsCopy.Login);
        Check(stale.Load(true) && stale.Ids.SequenceEqual(Order()) &&
            !new LaterList(settings, "另一次登录").Load(true), "清单绑定当前受保护登录");
        main.Close();
        main = new MainWindow(settings);
        Show(main);
        await Until(() => main.Client != null && Find("film7") != null, "未恢复登录");
        Click(Link(Shelf.Later));
        await Until(() => main.LaterBar.IsVisible && Find("film8")?.Revealed == true, "重开后未恢复清单");
        Check(Order().SequenceEqual(["film7", "film3", "film8", "film6"]), "重开客户端保留清单顺序");
        client = main.Client!;
        var next = await client.DetailsAsync("film3", None);
        var reporter = new PlaybackReporter(client, new PlaybackTarget(next, next.DefaultSource));
        reporter.Record(new Sample(24.5, 85, true, 1, 45, false, 1, -1), true);
        await reporter.StopAsync(false);
        Click(main.PlayLater);
        await Until(() => main.ActivePlayer != null, "顺序播放未开始");
        var player = main.ActivePlayer!;
        await Ready(player);
        var queue = player.PlayingPage!;
        var session = player.Target!.SessionId;
        var marksFile = Path.ChangeExtension(settings, ".moments");
        await Until(() => player.MarksReady, "媒体库书签未就绪");
        player.MomentKey(Key.B, ModifierKeys.Control);
        await Until(() => player.MarksReady && player.Marks.Count == 1, "媒体库时间书签未保存");
        var mark = player.Marks.Single();
        Check(File.Exists(marksFile), "保持登录时独立存放媒体库时间书签");
        var output = player.Engine!.Video;
        Check(queue.IsLater && player.CurrentId == "film7" && player.AutoPlay.IsChecked == true &&
            player.Queue.IsVisible && !player.PreviousItemButton.IsEnabled && player.NextItemButton.IsEnabled &&
            !queue.Accepts(next, next with { Type = "Movie" }) && !queue.Accepts(next, next with { Id = "film6" }),
            "首项电影可打开清单，不能用其他身份或类型替换下一项");
        Click(player.EpisodeButton);
        await Until(() => player.EpisodeRows.Children.Count == 4, "清单侧栏不全");
        Check(player.PanelTitle.Text == "稍后看" && !player.ShowSeasons.IsVisible && !player.CompactQueue.IsVisible,
            "播放时展示有序清单，不显示无关的换季和数字选集");
        await CapturePlayer(player, "later-queue", main);
        Click(player.EpisodeButton);
        player.Seek(74);
        await Until(() => player.NextNotice?.Showing == true, "清单没有下一项预告");
        Check(player.NextNotice!.Badge.Text.Contains("2 / 4") && player.NextNotice.Title.Text == next.Name,
            "片尾预告显示清单中的下一项和实际顺序");
        player.Seek(83.8);
        await Until(() => player.CurrentId == "film3" && player.LastSample is { Position: > 24 and < 30 },
            "未能从电影连播到带断点的单集");
        Check(player.Target!.SessionId != session && player.PlayingPage == queue && player.NextItemButton.IsEnabled &&
            player.Engine!.Video == output,
            "电影正常结束后进入独立单集会话，使用开播时的最新断点");
        await Until(() => player.MarksReady, "第二项书签未加载");
        Check(player.Marks.Count == 0, "复用视频窗口时书签按实际片源隔离");
        Click(player.NextItemButton);
        await Until(() => player.CurrentId == "film8" && player.LastSample is { Position: > 0 }, "下一项误入本季第二集");
        Check(player.Target!.Item.Type == "Movie" && player.PlayingPage == queue && player.Engine!.Video == output,
            "单集之后按清单播放电影，连续切换沿用同一视频输出");
        player.SetMini(true);
        await Until(() => player.IsDocked, "未进入边看边选");
        Action("film6", "从稍后看移除");
        Check(queue.Items.Length == 4 && Find("film6") == null && !stale.Replace(["film6"]),
            "小窗编辑不改变本次连播顺序，另一窗口旧清单不能覆盖新顺序");
        player.SetMini(false);
        Click(player.NextItemButton);
        await Until(() => player.CurrentId == "film6" && player.LastSample is { Position: > 0 }, "末项未播放");
        Check(!player.NextItemButton.IsEnabled && player.PreviousItemButton.IsEnabled &&
            !player.AutoPlay.IsEnabled, "最后一项不跨清单继续播放");
        player.SetRepeat(RepeatMode.List);
        player.Seek(74);
        await Until(() => player.NextNotice?.Showing == true, "末项循环缺少第一项预告");
        Check(player.NextNotice!.Badge.Text.Contains("1 / 4") && player.NextNotice.Title.Text == queue.Items[0].Name,
            "循环预告仍按打开时的清单，从末项回到第一项");
        var oldSession = player.Target!.SessionId;
        Click(player.NextNotice.Act);
        await Until(() => player.CurrentId == "film7" && player.LastSample != null, "清单未回到第一项");
        await Until(() => player.MarksReady, "首项书签未重新加载");
        Check(player.Marks.Single() == mark, "回到原片后时间书签保持不变");
        Check(player.PlayingPage == queue && player.Repeat == RepeatMode.List &&
              player.Target!.SessionId != oldSession && player.Target.SessionId != session,
            "回到首项时使用独立会话，保持原清单");
        await Close(player);
        Click(Find("film8")!.QuickPlay!);
        await Until(() => main.ActivePlayer != null, "单项播放未启动");
        player = main.ActivePlayer!;
        await Ready(player);
        Check(player.CurrentId == "film8" && player.AutoPlay.IsChecked == false &&
            player.PlayingPage?.Items.Length == 3, "单击播放默认只播选中的一项，新会话采用编辑后的清单");
        await Close(player);
        var old = new LaterList(settings, settingsCopy.Login);
        Check(old.Load(true) && old.Replace(["film8", "film3", "missing"]), "构造已下架条目");
        main.Close();
        main = new MainWindow(settings);
        Show(main);
        await Until(() => main.Client != null && Find("film7") != null, "未恢复失效清单");
        Click(Link(Shelf.Later));
        await Until(() => main.LaterBar.IsVisible, "未加载失效项");
        Check(Order().SequenceEqual(["film8", "film3"]) && main.LaterClean.IsVisible, "不展示无权或已下架的片名");
        Check(main.LaterCount.Text.StartsWith("共 2 项") &&
            main.LaterCount.Text == MainWindow.LaterDuration(Cards().Select(c => c.Item)), "清单合计排除无权访问的项目");
        Click(main.LaterClean);
        Check(!main.LaterClean.IsVisible && main.LaterUndo.IsVisible, "可手动移除不可用项且支持撤销");
        Click(main.SignOut);
        await Until(() => main.Client == null, "退出失败");
        Check(!File.Exists(saved) && !old.Replace(["film7"]) && !File.Exists(saved), "退出删除记录并拒绝旧登录回写");
        Check(!File.Exists(marksFile), "重新启动后退出当前账号会清理时间书签");
        main.Close();
        using var denied = new LibraryClient(new Uri(address), "windows-later-denied");
        await denied.LoginAsync("无权限", password, None);
        var hidden = await denied.LaterItemsAsync(["film3", "film7"], None);
        Check(hidden.Items.Length == 0, "没有媒体库权限的账号无法通过批量 ID 看到影片");
        await CheckWindowIsolationAsync(settings, address, password);
    }

    private static async Task CheckWindowIsolationAsync(string settings, string address, string password)
    {
        var first = new MainWindow(settings);
        var second = new MainWindow(settings);
        Show(first);
        Show(second);
        async Task SignIn(MainWindow window, string account)
        {
            window.ServerBox.Text = address;
            window.NameBox.Text = account;
            window.Password.Password = password;
            window.Remember.IsChecked = true;
            Click(window.LoginButton);
            await Until(() => window.Client != null && window.Cards.Children.Count > 0, "两个窗口未能分别登录");
        }
        try
        {
            await SignIn(first, "admin");
            var old = File.ReadAllBytes(settings);
            await SignIn(second, "同行者");
            var current = File.ReadAllBytes(settings);
            var login = JsonSerializer.Deserialize<Preferences>(current)!.Login!;
            var list = new LaterList(settings, login);
            var book = MomentBook.Library(settings, login);
            string key = MomentBook.MediaKey("film7", "版本甲");
            var point = new Moment(Guid.NewGuid(), 16, null, "灯光");
            Check(!old.SequenceEqual(current) && list.Load(true) && list.Replace(["film7"]) &&
                book.Replace(key, [], [point]) == MomentBook.Change.Saved, "两个窗口先后登录，第二个账号保存清单与书签");
            Click(first.SignOut);
            await Until(() => first.Client == null, "旧窗口退出失败");
            Check(File.ReadAllBytes(settings).SequenceEqual(current) && list.Load(true) && list.Ids.SequenceEqual(["film7"]) &&
                book.Load(key).Single() == point, "先登录的窗口退出不改写另一账号的配置、清单和书签");
            Click(second.SignOut);
            await Until(() => second.Client == null, "当前窗口退出失败");
            Check(!File.Exists(Path.ChangeExtension(settings, ".moments")) &&
                !File.Exists(Path.ChangeExtension(settings, ".later")) &&
                JsonSerializer.Deserialize<Preferences>(File.ReadAllBytes(settings))?.Login == null,
                "当前账号退出清空本机登录与两个加密文件");
        }
        finally { first.Close(); second.Close(); }
    }
}
