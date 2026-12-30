using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Media;
using Lumora.Windows;
using Lumora.Windows.Playback;
using Lumora.Windows.Server;

internal static partial class Program
{
    private static async Task CheckHomeResumeAsync(string address, string local)
    {
        var password = Environment.GetEnvironmentVariable("LUMORA_TEST_PASSWORD")!;
        using var seed = new LibraryClient(new Uri(address), "home-layout");
        await seed.LoginAsync("同行者", password, None);
        async Task Save(string id, int seconds)
        {
            var item = await seed.DetailsAsync(id, None);
            var report = new PlaybackReporter(seed, new PlaybackTarget(item, item.DefaultSource));
            report.Record(new Sample(seconds, 85, true, 1, 45, false, 1, -1), true);
            await report.StopAsync(false);
            if (!report.Healthy) throw new InvalidOperationException($"未能准备续播记录 {id}");
        }

        await Save("film5", 17);
        var main = new MainWindow(Path.Combine(Path.GetDirectoryName(local)!, "home-layout", "windows.json"))
            { Width = 1920, Height = 1040 };
        Show(main);
        main.NameBox.Text = "同行者";
        main.Password.Password = password;
        main.ServerBox.Text = address;
        Click(main.LoginButton);
        HomeResumeCard[] Visible() => main.ResumeRow.Children.OfType<HomeResumeCard>().Where(b => b.IsVisible).ToArray();
        async Task Loaded(int count)
        {
            await Until(() => main.ResumeRow.Children.Count == count && Visible().Length == count &&
                Visible().All(c => c.Tag as string == "film9" || c.Scene.Background is ImageBrush || c.Poster.IsVisible),
                $"等待 {count} 张首页卡片及封面超时");
            await Task.Delay(200);
        }
        void AssertRow(int count)
        {
            main.UpdateLayout();
            var cards = Visible();
            Check(cards.Length == count && cards.All(c => c.ActualWidth is > 248 and <= 410 &&
                Math.Abs(c.ActualWidth / c.ActualHeight - 16d / 9) < .025 &&
                c.TranslatePoint(new Point(c.ActualWidth, 0), main.ListScroll).X <= main.ListScroll.ViewportWidth &&
                c.Heading.ActualHeight > 0 && c.Position.ActualWidth >= 80 &&
                c.Position.TranslatePoint(new Point(c.Position.ActualWidth, 0), c).X <= c.Play.TranslatePoint(new Point(), c).X),
                $"首页 {main.ActualWidth:0} 像素，{count} 张续播卡片保持 16∶9，片名、时间及播放键不越界");
        }

        await Loaded(1);
        AssertRow(1);
        double width = Visible()[0].ActualWidth;
        Capture(main, "home-resume-one");
        await Save("film3", 42);
        Click(main.RefreshButton);
        await Loaded(2);
        AssertRow(2);
        var episode = Visible()[0];
        Check(episode.ActualWidth == width && episode.Category.Text.Contains("第 1 集") &&
            AutomationProperties.GetName(episode).Contains("00:42") &&
            Math.Abs(episode.Progress.ActualWidth - episode.Track.ActualWidth * 42 / 85) <= 1,
            "单条与两条记录同宽，剧集的集号、断点时间和进度准确");
        Capture(main, "home-resume-two");
        await Save("film11", 28);
        Click(main.RefreshButton);
        await Loaded(3);
        AssertRow(3);
        var portrait = Visible()[0].Poster;
        Check(Visible()[0].ActualWidth == width && portrait.IsVisible &&
            Math.Abs(portrait.ActualWidth / portrait.ActualHeight - 2d / 3) < .02,
            "竖版海报按原比例完整显示");
        Capture(main, "home-resume-three");
        await Save("film9", 45);
        Click(main.RefreshButton);
        await Loaded(4);
        Check(Visible()[0].Scene.Background is DrawingBrush && Visible()[0].Heading.Text == "旧日回声",
            "没有封面时保留插画和片名");
        foreach (int size in new[] { 1920, 1366, 1150, 990, 970, 820, 1940 })
        {
            main.Width = size;
            main.Height = size switch { 820 => 565, >= 1920 => 1040, _ => 820 };
            await Task.Delay(170);
            AssertRow(size switch { >= 1920 => 4, >= 990 => 3, _ => 2 });
            if (size is 820 or 1366 or 1920) Capture(main, $"home-resume-{size}");
        }
        main.Width = 820;
        await Task.Delay(140);
        Click(main.CollapseNav);
        await Task.Delay(140);
        AssertRow(2);
        Capture(main, "home-resume-narrow");
        var longItem = (await seed.DetailsAsync("film11", None)) with
        {
            Type = "Episode", SeriesName = "非常非常长的剧集名称也不会挤压播放时间和进度条",
            ParentIndexNumber = 2, IndexNumber = 12, RunTimeTicks = null,
            UserData = new WatchState(TimeSpan.FromSeconds(4872).Ticks, false, false)
        };
        var longCard = new HomeResumeCard(longItem);
        main.ResumeRow.Children.RemoveAt(1);
        main.ResumeRow.Children.Insert(1, longCard);
        await longCard.LoadArtAsync(main.Client!, None);
        await Task.Delay(90);
        AssertRow(2);
        Check(longCard.Poster.IsVisible && longCard.Heading.Text == longItem.SeriesName &&
            longCard.Position.Text == "已看至 1:21:12" && longCard.Position.ActualWidth >= 90 &&
            !longCard.Track.IsVisible && longCard.Category.Text.Contains("第 12 集"),
            "长片名、超过一小时的断点及未知片长不会产生虚假进度");
        Capture(main, "home-resume-long");
        main.Width = 1366;
        main.Height = 820;
        await Until(() => Visible().Length >= 3, "放宽窗口后没有恢复第三张续播卡片");
        var play = Visible().Single(c => c.Tag as string == "film3");
        EventManager.RegisterClassHandler(typeof(PlayerView), FrameworkElement.LoadedEvent,
            new RoutedEventHandler((sender, _) => ((PlayerView)sender).Silent = true));
        Click(play);
        await Until(() => main.ActivePlayer != null, "点击续播卡片未开播");
        var player = main.ActivePlayer!;
        await Ready(player);
        Check(player.CurrentId == "film3" && player.Timeline.Value is > 41 and < 48, "点击首页续播卡片从该集的 42 秒断点开播");
        await Close(player);
        main.Close();
    }
}
