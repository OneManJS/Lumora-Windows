using System.Windows;
using System.Windows.Controls;
using Lumora.Windows;
using Lumora.Windows.Playback;
using Lumora.Windows.Server;

internal static partial class Program
{
    private static async Task MiniPlayerAsync(MainWindow main)
    {
        var item = await main.Client!.DetailsAsync("film3", None);
        var player = main.CreatePlayer(main.Client, item, null);
        player.Silent = true;
        var task = main.PresentAsync(player);
        await Ready(player);
        await Until(() => player.Queue.IsVisible && player.NextItemButton.IsEnabled, "单集队列未就绪");
        var handle = player.Video.Handle;
        var engine = player.Engine!;
        await CheckDrawerAsync(player);
        var track = engine.Tracks("audio").Last();
        player.SelectAudio(track);
        player.Volume.Value = 42;
        await Until(() => engine.Get("aid") == track.Id && engine.Number("volume") == 42, "音轨选择未生效");
        await Task.Delay(900);
        await CapturePlayer(player, "theater");
        var begin = engine.Number("time-pos");
        Click(player.MiniButton);
        await Observe(() => player.MiniDock.IsVisible && !player.PlayerBar.IsVisible, "没有切换至小窗");
        Check(player.ActualWidth < main.ActualWidth * .5 && player.MiniPlay.Content != null,
            "缩小为播放小窗，保留播放控件");
        await CapturePlayer(player, "mini", main);
        var x = player.TranslatePoint(new Point(), main).X;
        Click(player.MiniSwap);
        await Observe(() => player.TranslatePoint(new Point(), main).X < x - 100, "小窗停靠位置没改变");
        Click(main.Links.Children.OfType<Button>().Single(b => b.Tag is View { Shelf: Shelf.Movies }));
        await Observe(() => main.CatalogTools.IsVisible && main.Cards.Children.Count >= 4, "未能边看边选");
        Check(main.ActivePlayer == player && player.Video.Handle == handle && engine.Number("time-pos") > begin,
            "浏览其他频道时视频宿主不变、进度持续推进");
        Click(player.MiniPlay);
        await Observe(() => engine.Get("pause") == "yes", "小窗暂停失败");
        Click(player.MiniRestore);
        main.Width = main.MinWidth;
        main.Height = main.MinHeight;
        await Observe(() => player.ActualWidth >= 800 && player.PlayerBar.IsVisible, "小窗还原失败");
        Check(player.Video.Handle == handle && player.Engine == engine && engine.Get("aid") == track.Id &&
            engine.Number("volume") == 42 && engine.Get("pause") == "yes", "还原完整保留引擎、音轨、音量、暂停");
        await CapturePlayer(player, "theater-small");
        Check(player.TimeLabel.ActualWidth >= player.TimeLabel.DesiredSize.Width - player.TimeLabel.Margin.Left -
            player.TimeLabel.Margin.Right - 1 && player.NextItemButton.ActualWidth >= 20, "最小窗口仍可识别时长和切集按钮");
        Click(player.Screen);
        await Observe(() => player.IsFullScreen && !player.Stage.Children.Contains(player.Controls), "全屏未启用浮层");
        var size = player.Video.RenderSize;
        Check(size.Width == player.ActualWidth && size.Height == player.ActualHeight, "全屏视频填满宿主，不为控制栏留边");
        Click(player.Screen);
        await Observe(() => !player.IsFullScreen && player.Stage.Children.Contains(player.PlayerBar), "全屏未还原控制栏");
        Click(player.PlayButton);
        await Observe(() => engine.Get("pause") == "no", "还原播放失败");
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Click(player.NextItemButton);
        await Observe(() => player.CurrentId == "film6" && player.Timeline.IsEnabled && player.Timeline.Value > 0,
            "新集首帧超时");
        Console.WriteLine($"计时 · 下一集到有效进度  {watch.ElapsedMilliseconds} ms");
        Check(player.Engine!.Video == engine.Video && engine.Get("mpv-version") == null &&
            player.Engine.Get("path")?.StartsWith("http://127.0.0.1:") == true, "原窗口切集沿用画面输出并关闭旧客户端");
        Check(watch.ElapsedMilliseconds < 1450 && !player.PendingReports.IsCompleted, "切集首帧不等待 1050 毫秒的上集进度写入");
        Click(player.MiniButton);
        var card = main.Cards.Children.OfType<PosterCard>().First();
        Click(card);
        var detail = (DetailPane)main.SubPage.Content;
        Click(detail.Play);
        await Observe(() => main.ActivePlayer is { IsMini: false } current && current != player, "小窗换片失败");
        var next = main.ActivePlayer!;
        await Ready(next);
        await task.WaitAsync(TimeSpan.FromSeconds(12));
        Check(next.CurrentId == card.Item.Id && main.ActivePlayer == next && player.Finished.IsCompleted &&
            next.Engine!.Video != engine.Video,
            "小窗换片期间旧会话释放，不覆盖新片");
        await Close(next);
        Check(main.SubPage.Content == detail, "换片返回浏览中的详情");
    }
}
