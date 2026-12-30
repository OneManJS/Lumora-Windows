using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Lumora.Windows;
using Lumora.Windows.Server;

internal static partial class Program
{
    private static async Task CheckWatchedAsync(string address, string local)
    {
        var password = Environment.GetEnvironmentVariable("LUMORA_TEST_PASSWORD")!;
        using var other = new LibraryClient(new Uri(address), "watch-second");
        await other.LoginAsync("同行者", password, None);
        async Task Position(string id, double value)
        {
            var item = await other.DetailsAsync(id, None);
            var reporter = new PlaybackReporter(other, new PlaybackTarget(item, item.DefaultSource));
            reporter.Record(new Sample(value, 85, true, 1, 45, false, 1, -1), true);
            await reporter.StopAsync(false);
            if (!reporter.Healthy) throw new InvalidOperationException("准备续播点失败");
        }
        await Position("film12", 21);
        await other.FavoriteAsync("film12", true, None);
        var main = new MainWindow(Path.Combine(Path.GetDirectoryName(local)!, "已看变更", "windows.json"));
        Show(main);
        main.NameBox.Text = "同行者";
        main.Password.Password = password;
        main.ServerBox.Text = address;
        Click(main.LoginButton);
        IEnumerable<PosterCard> Cards() => main.Cards.Children.OfType<PosterCard>();
        Button Link(Shelf section) => main.Links.Children.OfType<Button>().Single(b => b.Tag is View v && v.Shelf == section);
        WatchPrompt Dialog() => (WatchPrompt)main.WatchLayer.Content;
        bool Shown() => main.WatchLayer.IsVisible;
        async Task Finish()
        {
            var prompt = Dialog();
            Click(prompt.Confirm);
            Click(prompt.Confirm);
            await Until(() => !Shown() || !prompt.Busy && prompt.Hint.IsVisible, "未收到标记响应");
            if (Shown()) throw new InvalidOperationException("标记失败 " + prompt.Hint.Text);
        }
        await Until(() => main.ResumeRow.Children.OfType<Button>().Any(b => Equals(b.Tag, "film12")),
            "未加载测试电影进度");
        var client = main.Client!;
        var button = main.ResumeRow.Children.OfType<Button>().Single(b => Equals(b.Tag, "film12"));
        ClickEntry(button.ContextMenu, "标为已看");
        await Until(Shown, "续播菜单没有出现确认");
        Check(Dialog().Impact.Text.Contains("次数加一") && Dialog().Progress.Text.Contains("00:21"),
            "标为已看前明确提示影响和原进度");
        var canceled = Dialog();
        SendKey(main, Key.Escape);
        Click(canceled.Confirm);
        Check(!Shown() && (await other.ReadWatchAsync("film12", None)) is
            { Played: false, PlaybackPositionTicks: 210_000_000, PlayCount: 0, IsFavorite: true },
            "Esc 取消后迟到的确认按钮不能写入");
        ClickEntry(button.ContextMenu, "标为已看");
        await Position("film12", 43);
        Click(Dialog().Confirm);
        await Until(() => Shown() && !Dialog().Busy && Dialog().Hint.IsVisible, "跨设备状态变化未提示");
        Check(Dialog().Hint.Text.Contains("再次确认") && Dialog().Progress.Text.Contains("00:43") &&
            !(await other.ReadWatchAsync("film12", None)).Played, "另一设备进度从 21 秒变为 43 秒时先更新提示，未清空");
        await Task.Delay(200);
        Capture(main, "watch-refresh");
        await Finish();
        await Until(() => main.ResumeRow.Children.Count == 0, "标记后续播没有移除");
        var played = await other.ReadWatchAsync("film12", None);
        Check(played is { Played: true, PlaybackPositionTicks: 0, PlayCount: 1, IsFavorite: true },
            "重新确认并连点只记一次，保留收藏，其他登录读回已看");
        Click(Link(Shelf.Favorites));
        await Until(() => Cards().Count() == 1 && Cards().First().Item.Id == "film12", "收藏没有同步");
        var card = Cards().Single();
        Check(card.Item.UserData == played.Watch, "卡片已看标记同步");
        Click(card);
        await Until(() => main.SubPage.Content is DetailPane { HasDetails: true }, "等待详情失败");
        var pane = (DetailPane)main.SubPage.Content;
        Check(pane.WatchText.Text == "已看" && (string)pane.Watched.ToolTip == "标为未看" && pane.StartPosition == 0,
            "已看详情支持标回未看");
        Click(pane.Watched);
        Check(Dialog().Impact.Text.Contains("同组") && Dialog().Impact.Text.Contains("播放次数") &&
            Dialog().Impact.Text.Contains("收藏"), "清空前告知多版本影响与保留数据");
        await Task.Delay(200);
        Capture(main, "watch-clear");
        var repeated = await other.ChangeWatchAsync(pane.Item, true, None);
        Check(repeated is { Played: true, PlayCount: 2, PlaybackPositionTicks: 0 },
            "另一登录再次标记后仅播放次数从 1 变为 2");
        Click(Dialog().Confirm);
        await Until(() => !Shown() || !Dialog().Busy && Dialog().Hint.IsVisible, "未完成播放次数核对");
        var fresh = await other.ReadWatchAsync("film12", None);
        Console.WriteLine($"次数核对 · 确认后已看 {fresh.Played}，次数 {fresh.PlayCount}，确认框可见 {Shown()}");
        Check(Shown() && Dialog().Hint.Text.Contains("再次确认") && Dialog().Progress.Text.Contains("2 次") &&
            fresh is { Played: true, PlayCount: 2 }, "仅播放次数变化也需再次确认才允许清空");
        await Task.Delay(150);
        Capture(main, "watch-repeat");
        await Finish();
        var cleared = await other.ReadWatchAsync("film12", None);
        Check(cleared is { Played: false, PlayCount: 0, PlaybackPositionTicks: 0, IsFavorite: true } &&
            pane.Item.UserData == cleared.Watch && card.Item.UserData == cleared.Watch,
            "服务器、详情及底层卡片均为未看，播放次数归零且收藏保留");
        await Task.Delay(180);
        Capture(main, "watch-detail");
        Click(pane.Watched);
        await other.ChangeWatchAsync(pane.Item, true, None);
        await Finish();
        Check((await other.ReadWatchAsync("film12", None)).PlayCount == 1 && pane.Item.UserData!.Played,
            "其他设备已经标为已看时不重复增加次数");
        Click(main.Back);
        await Until(() => main.Cards.IsVisible && Cards().Count() == 1 && Cards().First().Item.UserData?.Played == true,
            "返回收藏后状态没有保留");
        var menu = main.ShowActions(Cards().First(), false)!;
        ClickEntry(menu, "标为未看");
        await Finish();
        Check(!(await client.DetailsAsync("film12", None)).UserData!.Played, "独立卡片直接标回未看");
        await Position("film12", 38);
        Click(Link(Shelf.Resume));
        await Until(() => Cards().Count() == 1 && Cards().First().Item.ResumeTicks > 0, "未加载独立续播列表");
        menu = main.ShowActions(Cards().First(), false)!;
        ClickEntry(menu, "清空观看进度");
        Check(Dialog().Title.Text.Contains("清空") && Dialog().Impact.Text.Contains("继续观看"),
            "部分观看可明确清空进度，与隐藏分离");
        await Position("film12", 38.25);
        Click(Dialog().Confirm);
        await Until(() => !Shown() || !Dialog().Busy && Dialog().Hint.IsVisible, "未完成小幅进度核对");
        var partial = await other.ReadWatchAsync("film12", None);
        Console.WriteLine($"进度核对 · 确认后位置 {partial.PlaybackPositionTicks}，确认框可见 {Shown()}");
        Check(Shown() && Dialog().Progress.Text.Contains("00:38.250") && partial.PlaybackPositionTicks == 382_500_000,
            "另一设备逐帧调整不到一秒时也显示新进度，保留原记录等待核对");
        await Finish();
        await Until(() => !Cards().Any(), "清空位置后续播列表仍有影片");
        Check((await client.ReadWatchAsync("film12", None)) is { Played: false, PlaybackPositionTicks: 0, IsFavorite: true },
            "清空部分观看不制造已看标记");
        await other.FavoriteAsync("film0", true, None);
        var original = await other.DetailsAsync("film0", None);
        var alternate = original.MediaSources!.First(v => v.ItemId == "film4");
        await other.ChangeWatchAsync(await other.DetailsAsync("film4", None), true, None);
        await Position("film4", 32);
        Click(Link(Shelf.Favorites));
        await Until(() => Cards().Any(c => c.Item.Id == "film0" && c.Item.UserData?.Played == true), "原条目未反映同组已看");
        var groupedCard = Cards().Single(c => c.Item.Id == "film0");
        Click(groupedCard);
        await Until(() => main.SubPage.Content is DetailPane { HasDetails: true }, "未打开多版本详情");
        var grouped = (DetailPane)main.SubPage.Content;
        client.Positions.Remember(new PlaybackTarget(original, alternate), new Sample(32, 85, true, 1, 50, false, 1, -1), false);
        Click(grouped.Watched);
        await Finish();
        var again = await client.PlaybackDetailsAsync("film0", None);
        var otherFile = await other.ReadWatchAsync("film4", None);
        Check(again.UserData is { Played: false, PlaybackPositionTicks: 0, IsFavorite: true } &&
            otherFile is { Played: false, PlaybackPositionTicks: 0, PlayCount: 0, IsFavorite: false } &&
            grouped.StartPosition == 0, "多版本标为未看清空可见版本和等待保存的旧位置，不串收藏");
        main.Width = 820;
        main.Height = 565;
        await Task.Delay(200);
        Capture(main, "watch-small");
        Check(grouped.Watched.IsVisible && grouped.Watched.ActualWidth > 35 && grouped.WatchText.Visibility == Visibility.Collapsed,
            "窄窗口保留已看入口并使用图标");
        Click(main.Back);
        await Until(() => main.Cards.IsVisible && Cards().Count() >= 1, "未返回选片");
        main.Width = 1320;
        main.Height = 854;
        Click(Link(Shelf.Recent));
        await Until(() => main.WatchLater.IsVisible && Cards().Any(), "未能返回首页的未看选项卡");
        Click(main.WatchLater);
        await Until(() => Cards().Any(c => c.Item.Id == "film7") && Cards().All(c => c.Item.UserData?.Played != true),
            "未看列表未加载");
        var id = "film7";
        await Until(() => main.WatchLater.IsVisible && Cards().Any(c => c.Item.Id == id), "未看列表电影未加载");
        var unplayed = Cards().First(c => c.Item.Id == id);
        var old = main.ShowActions(unplayed, false)!;
        ClickEntry(old, "标为已看");
        await Finish();
        await Until(() => Cards().Any() && Cards().All(c => c.Item.Id != id), "未看列表未移除已看项");
        ClickEntry(old, "标为已看");
        Check(!Shown() && (await other.ReadWatchAsync(id, None)).PlayCount == 1, "筛选结果按服务器补位，过期卡片不能再次写入");
        Click(Link(Shelf.Series));
        await Until(() => Cards().Any(c => c.Item.Id == "film1"), "剧集列表未加载");
        var series = Cards().Single(c => c.Item.Id == "film1");
        var seriesMenu = main.ShowActions(series, false)!;
        Check(!seriesMenu.Items.OfType<MenuItem>().Any(i => i.Header?.ToString()?.StartsWith("标为") == true),
            "不对整部剧提供可能批量改变单集的入口");
        seriesMenu.IsOpen = false;
        await other.FavoriteAsync("film3", true, None);
        Click(Link(Shelf.Favorites));
        await Until(() => Cards().Any(c => c.Item.Id == "film3"), "单集收藏未加载");
        ClickEntry(main.ShowActions(Cards().First(c => c.Item.Id == "film3"), false)!, "标为已看");
        await Finish();
        Check((await other.ReadWatchAsync("film3", None)).Played && !(await other.ReadWatchAsync("film6", None)).Played,
            "标记第一集不改变下一集状态");
        ClickEntry(main.ShowActions(Cards().First(c => c.Item.Id == "film3"), false)!, "标为未看");
        var stale = Dialog();
        Click(main.SignOut);
        await Until(() => main.Client == null, "退出账号失败");
        Click(stale.Confirm);
        Check(!Shown() && (await other.ReadWatchAsync("film3", None)).Played, "退出登录后失效的确认框不能写回旧账号");
        main.Close();
        await CheckWatchErrorsAsync(original);
    }

    private sealed class WatchResponseHandler(string response) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            string text = request.RequestUri!.AbsolutePath.EndsWith("/AuthenticateByName")
                ? """{"User":{"Id":"test","Name":"验收"},"AccessToken":"local"}""" : response;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(text, Encoding.UTF8, "application/json")
            });
        }
    }

    private static async Task CheckWatchErrorsAsync(MediaItem item)
    {
        foreach (var (payload, reason) in new[]
        {
            ("{}", "字段不全"),
            ("""{"ItemId":"other","Played":true,"PlayCount":1,"IsFavorite":false,"PlaybackPositionTicks":0}""", "条目错位"),
            ("""{"ItemId":"film0","Played":true,"PlayCount":0,"IsFavorite":true,"PlaybackPositionTicks":0}""", "已看但未增加播放次数"),
            ("""{"ItemId":"film0","Played":false,"PlayCount":0,"IsFavorite":true,"PlaybackPositionTicks":0}""", "服务器拒绝本次标记")
        })
        {
            using var client = new LibraryClient(new Uri("https://example.invalid/"), "test-device", new WatchResponseHandler(payload));
            await client.LoginAsync("test", "test", None);
            bool rejected = false;
            try { await client.ChangeWatchAsync(item, true, None); }
            catch (Exception ex) when (ex is LibraryException or JsonException) { rejected = true; }
            Check(rejected, $"{reason}时不误报标记成功");
        }
    }
}
