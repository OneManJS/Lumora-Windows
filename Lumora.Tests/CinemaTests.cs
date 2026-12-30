using System.IO;
using System.Windows;
using System.Windows.Controls;
using Lumora.Windows;
using Lumora.Windows.Playback;
using Lumora.Windows.Server;

internal static partial class Program
{
    private static async Task CinemaAsync(string address, string local)
    {
        var main = new MainWindow(Path.Combine(Path.GetDirectoryName(local)!, "cinema.json"));
        Show(main);
        main.ServerBox.Text = address;
        main.NameBox.Text = "admin";
        main.Password.Password = Environment.GetEnvironmentVariable("LUMORA_TEST_PASSWORD")!;
        EventManager.RegisterClassHandler(typeof(PlayerView), FrameworkElement.LoadedEvent,
            new RoutedEventHandler((sender, _) => ((PlayerView)sender).Silent = true));
        Click(main.LoginButton);
        await Until(() => main.Cards.Children.Count == 14, "额外测试目录未就绪");
        Button Link(Shelf shelf) => main.Links.Children.OfType<Button>().Single(b => b.Tag is View v && v.Shelf == shelf);
        PosterCard[] Cards() => main.Cards.Children.OfType<PosterCard>().ToArray();
        bool Has(string id) => Cards().Any(c => c.Item.Id == id);
        PosterCard Card(string id) => Cards().Single(c => c.Item.Id == id);
        using (var catalog = new InputMonitor())
        {
            catalog.Begin();
            Click(Link(Shelf.Movies));
            await Until(() => Cards().Length == 30 && main.Next.IsEnabled, "电影第一页不可用");
            await Observe(() => Cards().Take(7).All(c => c.ActualWidth > 0 && c.Image.IsVisible && c.IsArrangeValid), "第一行未排版");
            catalog.End("首页进入 30 项电影频道");
        }
        await ScrollChecksAsync(main);
        var ids = Cards().Select(c => c.Item.Id).ToHashSet();
        Click(main.Next);
        await Until(() => Cards().Length == 30 && main.Previous.IsEnabled, "电影第二页不可用");
        await Task.Delay(180);
        Check(main.ListScroll.VerticalOffset == 0, "翻页取消旧滚动，下一页从顶部开始");
        Check(Cards().All(c => !ids.Contains(c.Item.Id)), "两页电影无重复");
        Click(main.Previous);
        Check(Cards().Length == 30 && Cards().All(c => ids.Contains(c.Item.Id)), "电影翻页返回原数据");
        await CheckContinuationAsync(main);
        Click(Link(Shelf.Movies));
        await Until(() => Cards().Length == 30 && Has("film0"), "返回电影频道后目录不正确");
        Click(Card("film0").QuickPlay!);
        await Observe(() => main.ActivePlayer != null, "章节样片没有打开");
        var trailer = main.ActivePlayer!;
        await Ready(trailer);
        Click(trailer.PlayButton);
        await Observe(() => trailer.Engine?.Get("pause") == "yes", "章节测试未暂停");
        var before = trailer.Timeline.Value;
        Check(trailer.Target?.Chapters.Length == 3 && trailer.Chapters.IsVisible &&
            trailer.TimelineMarks.Children.Count == 3, "服务端三段章节及时间轴标记已加载");
        trailer.SetPreview(3, 3);
        trailer.SetPreview(36, 255);
        Check(trailer.PositionHint.Text.Contains("雪线") && trailer.ChapterStill.Source == null,
            "先显示目标时间和章节名，快速移动不等待图片");
        await Until(() => trailer.ChapterStill.Source != null, "未能获取拾光章节图", 8000);
        var image = trailer.ChapterStill.Source;
        Check(image is System.Windows.Media.Imaging.BitmapSource { IsFrozen: true } &&
            trailer.ChapterCaption.Text.Contains("00:24"), "章节图取自真实服务，标注与目标时间有别的章节起点");
        trailer.SetPreview(70, 400);
        trailer.SetPreview(45, 300);
        Check(ReferenceEquals(image, trailer.ChapterStill.Source) && Math.Abs(before - trailer.Timeline.Value) < .25,
            "返回同一章节复用图片，预览不会改变真实播放进度");
        await FrameWithChapters(trailer, image!);
        await Until(() => trailer.MarksReady, "临时会话书签未就绪");
        Click(trailer.Chapters);
        var chapters = trailer.ActiveMenu!;
        Check(chapters.Items.OfType<MenuItem>().Any(c => c.Header.ToString()!.Contains("雪线")) &&
            !trailer.MomentStore.Persistent, "章节与本次登录的临时书签同时可用");
        ClickEntry(chapters, "添加书签");
        chapters.IsOpen = false;
        await Until(() => trailer.Marks.Count == 1, "从章节菜单添加时间书签失败");
        Click(trailer.Chapters);
        chapters = trailer.ActiveMenu!;
        ClickEntry(chapters, "时间书签");
        chapters.IsOpen = false;
        Check(trailer.MarksPane?.Rows.Items.Count == 1 && trailer.TimelineMarks.Children.Count == 4 &&
            trailer.MarksPane.Privacy.Text.Contains("本次会话"), "电影书签与章节标记共存，未保持登录时不写入磁盘");
        Click(trailer.ReturnButton);
        await trailer.Finished.WaitAsync(TimeSpan.FromSeconds(12));
        Click(main.ShowFilters);
        Click(main.RangeOptions);
        Button Option(string key) => main.Filters.Children.OfType<Button>().Single(b => b.Tag as string == key);
        await Observe(() => main.Filters.Children.Count >= 4, "动态范围筛选未就绪");
        foreach (var (value, expected) in new[] { ("Hdr10", "film11"), ("HyperLogGamma", "film12") })
        {
            Click(Option(value));
            await Until(() => !string.IsNullOrWhiteSpace(main.Empty.Text) || Cards().Length > 0, "未返回筛选结果");
            Check(Cards().Length == 1 && Has(expected), $"{value} 仅命中对应片源，未混入杜比视界");
        }
        Click(Option("DolbyVision"));
        await Until(() => Cards().Length > 0 || main.Empty.Text != "", "杜比筛选未返回");
        Check(Cards().Length == 2 && Has("film4") && Has("film5"), "真实动态范围筛选返回 MP4 和 MKV 两种杜比视界片源");
        foreach (var (id, label, audio) in new[] { ("film4", "Dolby Digital Plus", "eac3"), ("film5", "Dolby TrueHD", "truehd") })
        {
            Click(Card(id));
            await Until(() => main.SubPage.Content is DetailPane { HasDetails: true }, "未返回杜比详情");
            var pane = (DetailPane)main.SubPage.Content;
            await Task.Delay(400);
            Capture(main, "cinema-detail-" + audio);
            Console.WriteLine("片源 · " + pane.Technical.Text);
            Check(pane.Technical.Text.Contains("杜比视界 P8.1 L6") && pane.Technical.Text.Contains(label) &&
                pane.Technical.Text.Contains("3840 × 2160"), "详情标明 4K 杜比视界和对应的音频格式");
            Check(pane.QualityBar.IsVisible && pane.QualityBar.Children.Count >= 2 && pane.Meta.Text.Contains("4 秒"),
                "4K 和杜比规格标签、秒级时长准确");
            Click(pane.Play);
            await Observe(() => main.ActivePlayer != null, "未进入杜比播放");
            var player = main.ActivePlayer!;
            await Ready(player);
            var mpv = player.Engine!;
            Click(player.PlayButton);
            await Observe(() => mpv.Get("pause") == "yes", "暂停杜比样片失败");
            Check(mpv.Get("video-params/colormatrix") == "dolbyvision" && mpv.Get("width") == "3840" &&
                  mpv.Get("audio-codec-name") == audio && mpv.Get("audio-params/channel-count") == "6",
                  $"HTTP 直放 {id} 识别真实 Dolby Vision 画面和 {audio} 六声道");
            player.SetPicture(PictureMode.Sdr);
            await Observe(() => mpv.Get("tone-mapping") == "bt.2390", "网络片源未应用 SDR 色调映射");
            Click(player.InfoButton);
            await Task.Delay(950);
            await CapturePlayer(player, "cinema-network-" + audio);
            Check(player.StatsPanel.IsVisible && SignalLabels.Video(mpv, player.Target).Contains("P8.1 L6"),
                "播放信息展示实际内核信号和对应的兼容层");
            await Close(player);
            Click(main.Back);
        }
        Click(Link(Shelf.Series));
        await Until(() => Has("film1"), "未加载测试剧集");
        Click(Card("film1"));
        await Until(() => Has("season02"), "第二季未显示");
        Click(Card("season02"));
        await Until(() => Has("s2e30") && main.Next.IsEnabled, "长剧集选集不可用");
        Check(main.PickSeason.IsVisible && !Has("s2e31"), "多季保留换季入口，第一页按边界截断");
        Click(main.EpisodeGrid);
        await Observe(() => main.EpisodeNumbers.Children.Count == 30, "数字选集数量不匹配");
        Capture(main, "season-long");
        Click(main.EpisodeNumbers.Children.OfType<Button>().Single(b => b.Tag as string == "s2e30"));
        await Observe(() => main.ActivePlayer != null, "跨页播放未启动");
        var episode = main.ActivePlayer!;
        await Ready(episode);
        var handle = episode.Video.Handle;
        episode.OpenSkipEditor();
        var custom = episode.SkipPanel!;
        await Until(() => custom.GroupRow.IsVisible, "剧集未提供本季时长设置");
        custom.Group.IsChecked = true;
        custom.Intro.Text = "8";
        custom.Credits.Text = "9";
        Click(custom.Apply);
        Check(episode.MarkedSegments.Count(s => s.Personal) == 2, "无标记剧集可以为本季设定片头与片尾");
        Click(episode.NextItemButton);
        await Observe(() => episode.CurrentId == "s2e31" && episode.Timeline.IsEnabled, "下一集没有进入第二页");
        await Ready(episode);
        Check(episode.Video.Handle == handle && episode.PlayingPage?.View.Offset == 30,
            "第 30 集到第 31 集跨页连播保留窗口");
        Check(episode.MarkedSegments.Any(s => s is { Personal: true, Intro: true, To: 8 }) &&
            episode.MarkedSegments.Any(s => s is { Personal: true, Intro: false } && Math.Abs(s.To - s.From - 9) < .001),
            "按季设置跨页沿用，片尾按新一集实际时长计算");
        Click(episode.PreviousItemButton);
        await Observe(() => episode.CurrentId == "s2e30" && episode.Timeline.IsEnabled, "跨页返回失败");
        await Ready(episode);
        await CheckSeasonDrawerAsync(episode);
        await Close(episode);
        Check(Has("s2e30") && main.EpisodeNumbers.IsVisible, "结束播放后保留原选集页和视图");
        Click(main.Next);
        await Until(() => Has("s2e31"), "第二页未加载");
        Click(main.Next);
        await Until(() => Has("s2e62") && Cards().Length == 2, "第三页未加载");
        Check(!main.Next.IsEnabled && main.Previous.IsEnabled, "最后一页仅显示剩余两集");
        main.Close();
    }

    private static async Task CheckSeasonDrawerAsync(PlayerView player)
    {
        var original = player.Engine!;
        var handle = player.Video.Handle;
        Button Row(string id) => player.EpisodeRows.Children.OfType<Button>().Single(b => b.Tag as string == id);
        bool Has(string id) => player.EpisodeRows.Children.OfType<Button>().Any(b => b.Tag as string == id);
        Click(player.EpisodeButton);
        await Observe(() => player.EpisodeRows.Children.Count == 30 && player.EpisodeScroller.VerticalOffset > 0,
            "未自动滚动到正在播放的剧集");
        var still = ((Grid)((DockPanel)Row("s2e30").Content).Children[0]).Children.OfType<Image>().FirstOrDefault();
        Console.WriteLine($"剧照 · 分页包含 {player.PlayingPage!.Items.Count(i => i.ImageTag != null)} 张剧照标识，当前集控件 {still != null}");
        Check(still != null, "当前集应当有剧照");
        await Until(() => still!.Source != null, "当前集剧照未显示", 4500);
        await CapturePlayer(player, "queue-long");
        Click(player.ShowSeasons);
        await Observe(() => Has("film2") && Has("season02"), "播放侧栏未列出两季");
        Click(Row("film2"));
        await Observe(() => Has("film3") && Has("film6"), "未能浏览第一季");
        Check(player.Engine == original && player.CurrentId == "s2e30" && player.PlayingPage!.View.Season == "season02",
            "查看其他季未打断播放和本季队列");
        Click(player.PlayingNow);
        await Observe(() => Has("s2e30"), "无法定位到当前集");
        Click(player.CompactQueue);
        await Observe(() => player.QueueNumbers.Children.Count == 30, "播放中数字选集未呈现");
        Click(player.Later);
        await Observe(() => player.QueueNumbers.Children.OfType<Button>().Any(b => b.Tag as string == "s2e31"),
            "数字选集不能翻页");
        await CapturePlayer(player, "queue-numbers");
        Click(player.ShowSeasons);
        await Observe(() => Has("film2"), "数字选集无法切换季");
        Click(Row("film2"));
        await Observe(() => player.QueueNumbers.Children.Count == 2, "第一季数字选集数量有误");
        Click(player.QueueNumbers.Children.OfType<Button>().Single(b => b.Tag as string == "film6"));
        await Observe(() => player.CurrentId == "film6" && player.Engine != null && player.Timeline.IsEnabled, "换季播放失败");
        await Ready(player);
        Check(player.Video.Handle == handle && player.PlayingPage?.View.Season == "film2" &&
            player.PreviousItemButton.IsEnabled && !player.NextItemButton.IsEnabled,
            "数字选集跨季切换保留视频宿主，上一集和下一集按新季计算");
        Check(player.MarkedSegments.All(s => !s.Personal), "跨季后不会应用上一季的自定片段");
        Click(player.CompactQueue);
        await Observe(() => Has("film6"), "未回到剧照模式");
        Click(player.ShowSeasons);
        Click(player.EpisodeButton);
        await Task.Delay(180);
        Check(!player.SidePanel.IsVisible && player.CurrentId == "film6", "换季请求过程中收起侧栏不会迟到切片");
    }
}
