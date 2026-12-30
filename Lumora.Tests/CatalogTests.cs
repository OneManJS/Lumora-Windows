using System.Diagnostics;
using System.IO;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Lumora.Windows;
using Lumora.Windows.Server;

internal static partial class Program
{
    private static async Task CheckArtworkAsync(LibraryClient client, Mock mock, MediaItem item)
    {
        using var stream = new MemoryStream();
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(BitmapSource.Create(4, 6, 96, 96, PixelFormats.Bgr32, null, new byte[96], 16)));
        png.Save(stream);
        mock.Picture = stream.ToArray();
        var film = item with { ImageTags = new() { ["Primary"] = "海报甲" } };
        using var cancel = new CancellationTokenSource();
        var first = PosterCard.LoadImageAsync(client, film, cancel.Token);
        await mock.PictureSent.Task.WaitAsync(TimeSpan.FromSeconds(3));
        var readers = Enumerable.Range(0, 10).Select(_ => PosterCard.LoadImageAsync(client, film, None)).ToArray();
        cancel.Cancel();
        mock.PictureAllowed.SetResult();
        var result = await Task.WhenAll(readers);
        Check(await first == null && result[0] is { IsFrozen: true } && result.All(b => ReferenceEquals(b, result[0]))
            && mock.PictureRequests == 1, "并发海报读取只下载解码一次，取消一位读取者不影响其他页面");
        var next = await PosterCard.LoadImageAsync(client, film with { ImageTags = new() { ["Primary"] = "海报乙" } }, None);
        Check(next != null && next != result[0] && mock.PictureRequests == 2, "海报版本变更不复用旧图");
    }

    private static async Task CheckPageMemoryAsync(MainWindow main)
    {
        Button Link(Shelf shelf) => main.Links.Children.OfType<Button>().Single(b => b.Tag is View v && v.Shelf == shelf);
        Click(Link(Shelf.Movies));
        await Observe(() => main.PageSkeleton.IsVisible, "慢目录没有显示加载占位");
        await Observe(() => main.Cards.Children.OfType<PosterCard>().Count(c => c.Image.Source != null) >= 6,
            "电影海报加载失败");
        Click(Link(Shelf.Series));
        await Observe(() => main.Cards.Children.OfType<PosterCard>().Any(c => c.Item.Type == "Series"), "剧集列表未出现");
        var watch = Stopwatch.StartNew();
        Click(Link(Shelf.Movies));
        Check(!main.PageSkeleton.IsVisible && main.Cards.Children.OfType<PosterCard>().Count(c => c.Image.Source != null) >= 6,
            "来回浏览时，已访问的电影页和图片在本次操作内恢复");
        await Observe(() => main.Cards.IsVisible && main.Cards.ActualHeight > 0, "恢复电影页失败");
        Console.WriteLine($"计时 · 已访问电影页恢复 {watch.ElapsedMilliseconds} ms");
        Click(main.RefreshButton);
        await Observe(() => main.PageSkeleton.IsVisible, "手动刷新未重新读取电影页");
        Click(Link(Shelf.Series));
        await Observe(() => main.Cards.Children.Count == 1 && !main.PageSkeleton.IsVisible, "快速换频道没有完成");
        await Task.Delay(320);
        Check(main.Cards.Children.OfType<PosterCard>().Single().Item.Type == "Series", "刷新后快速换频道没有旧结果覆盖");
        Click(Link(Shelf.Recent));
        await Observe(() => main.Cards.Children.Count > 6, "返回发现失败");
    }

    private static async Task CheckSeriesChoicesAsync(MainWindow main)
    {
        var series = main.Cards.Children.OfType<PosterCard>().Single(c => c.Item.Id == "film1");
        Click(series.QuickPlay!);
        await Observe(() => main.ActivePlayer != null, "整剧播放未启动");
        var first = main.ActivePlayer!;
        await Ready(first);
        Check(first.CurrentId == "film3" && main.SubPage.Content == null, "点击整剧播放直接从第一集开始");
        Click(first.PlayButton);
        await Observe(() => first.Engine?.Get("pause") == "yes", "第一集暂停失败");
        first.Seek(38);
        await Observe(() => first.LastSample is { Position: > 37 and < 39 }, "整剧续播点未更新");
        await Close(first);
        Click(series.QuickPlay!);
        await Observe(() => main.ActivePlayer != null, "整剧续播未启动");
        var resume = main.ActivePlayer!;
        await Ready(resume);
        Check(resume.CurrentId == "film3" && resume.Timeline.Value > 37, "从整剧入口恢复上次播放进度");
        await Close(resume);
        Click(series);
        await Observe(() => main.EpisodeTools.IsVisible && main.Cards.Children.Count == 2, "未找到选集工具");
        var cards = main.Cards.Children.OfType<PosterCard>().ToArray();
        Click(cards[1].EpisodeDetails!);
        await Observe(() => main.SubPage.Content is DetailPane, "单集详情未出现");
        Check((main.SubPage.Content as DetailPane)?.Item.Id == "film6", "单集详情对应所选剧集");
        Click(main.Back);
        Click(cards[1]);
        await Observe(() => main.ActivePlayer != null, "点剧照未直接播放");
        var playing = main.ActivePlayer!;
        await Ready(playing);
        Check(playing.CurrentId == "film6" && playing.PreviousItemButton.IsEnabled,
            "单击单集无需再进详情，保留本季队列");
        await Close(playing);
        Click(main.EpisodeGrid);
        await Observe(() => main.EpisodeNumbers.IsVisible && main.EpisodeNumbers.Children.Count == 2, "紧凑选集未显示");
        Capture(main, "episode-numbers");
        Click((Button)main.EpisodeNumbers.Children[0]);
        await Observe(() => main.ActivePlayer != null, "紧凑选集未直接播放");
        await Ready(main.ActivePlayer!);
        Check(main.ActivePlayer!.CurrentId == "film3", "数字直接播放准确的单集");
        await Close(main.ActivePlayer);
        Click(main.EpisodeCovers);
        Check(main.Cards.Children.Contains(cards[0]), "切换选集视图保留已有海报和列表");
        Click(main.Back);
        await Observe(() => main.Cards.Children.OfType<PosterCard>().Any(c => c.Item.Id == "film1"), "未回到首页");
    }
}
