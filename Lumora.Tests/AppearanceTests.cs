using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Lumora.Windows;
using Lumora.Windows.Server;

internal static partial class Program
{
    private static IEnumerable<Button> SourceButtons(DetailPane pane) =>
        pane.SourceChoices.Children.OfType<DockPanel>()
            .SelectMany(line => line.Children.OfType<WrapPanel>())
            .SelectMany(row => row.Children.OfType<Button>());

    private static async Task CheckAppearanceAsync()
    {
        using var client = new LibraryClient(new Uri("http://127.0.0.1:1/"), "windows-appearance");
        var footage = new MediaTrack(0, "Video", false, "画面", "hevc", 3840, 2160, 10, "HDR10");
        var dialogue = new MediaTrack(1, "Audio", false, "国语 5.1", "eac3", Channels: 6, Language: "zh");
        var sub = new MediaTrack(2, "Subtitle", true, "简体中文", "srt", Language: "chs");
        var streams = new List<MediaTrack> { footage, dialogue, sub };
        streams.AddRange(Enumerable.Range(3, 200).Select(i => sub with
        {
            Index = i, IsExternal = false, Language = i == 202 ? "eng" : "zh",
            DisplayTitle = "内嵌字幕 " + i
        }));
        var feature = new Source("a", "film0", "导演剪辑版", "mkv", streams.ToArray(),
            RunTimeTicks: TimeSpan.FromMinutes(121).Ticks, Type: "Default");
        var cut = new Source("b", "film1", "短片版", "mp4", [
            footage with { Width = 1920, Height = 800, Codec = "h264", VideoRange = "SDR", BitDepth = 8 },
            dialogue with { Codec = "aac", Language = "eng", Channels = 2 }
        ], RunTimeTicks: TimeSpan.FromMinutes(12).Ticks);
        var state = new WatchState(TimeSpan.FromMinutes(46).Ticks, true, false);
        var movie = new MediaItem("film0", "星空彼岸", "Movie", null, null, null, 2026,
            "飞行员在一封来信里找到了一条失落的航线。", feature.RunTimeTicks, state,
            [feature, cut], null, null, null, null, 8.8, ["科幻", "冒险"], null, OriginalTitle: "Across the Stars");
        using var pane = new DetailPane(client, movie, null, 177, _ => { }, (_, _) => { }, ex => throw ex, () => { });
        var host = new Window { Content = pane, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
            Style = (Style)Application.Current.FindResource("Shell"), Width = 1150, Height = 850 };
        Show(host);
        try
        {
            await Until(() => pane.SourceInfo.IsVisible && pane.SourceInfo.ActualWidth > 0, "详情片源区未加载");
            Click(pane.SourceInfo);
            await Task.Delay(120);
            Check(pane.SourceChoices.Children.Count == 3 && SourceButtons(pane).Count() <= 15 &&
                pane.Technical.Text.Contains("201 条字幕") && pane.Definition.Text == "4K",
                "片源按版本、音轨和字幕分组，201 条字幕也只建立少量快捷按钮");
            Check(pane.WatchedProgress.Label.Contains("46:00") && pane.WatchedProgress.Label.Contains("1:15:00"),
                "按所选版本计算进度和剩余片长");
            var last = (MenuItem)pane.TrackMenu(pane.Subtitles).Items[^1];
            last.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Check(SourceButtons(pane).Single(b => b.Tag is MediaTrack { Index: 202 }) is { } selected &&
                AutomationProperties.GetItemStatus(selected) == "已选中", "完整菜单中的后排轨道会回显在快捷按钮中");
            Capture(host, "source-many");
            foreach (int width in new[] { 630, 732, 849, 855, 1000, 1220, 1660 })
            {
                host.Width = width;
                host.Height = width < 855 ? 565 : 850;
                await Task.Delay(60);
                host.UpdateLayout();
                Rect Bounds(FrameworkElement e) => e.TransformToAncestor(pane).TransformBounds(new Rect(e.RenderSize));
                var summary = Bounds(pane.SourceInfo);
                var options = Bounds(pane.SourceOptions);
                var actions = pane.Actions.Children.OfType<Button>().Where(b => b.IsVisible).Select(Bounds).ToList();
                Check(summary.Width >= 120 && (summary.Right <= options.Left || summary.Bottom <= options.Top) &&
                    options.Right <= pane.ActualWidth &&
                    actions.All(rect => rect.Right <= pane.ActualWidth && rect.Left >= 0) &&
                    SourceButtons(pane).All(b => Bounds(b).Right <= pane.ActualWidth),
                    $"详情宽 {width}，片源、播放和选轨控件没有越出页面");
                if (width == 630)
                {
                    pane.StreamBar.BringIntoView();
                    await Task.Delay(100);
                    Capture(host, "source-many-small");
                }
            }
            Button Version(Source s) => SourceButtons(pane).Single(b => ReferenceEquals(b.Tag, s));
            var stale = SourceButtons(pane).Single(b => Equals(b.Tag, "subtitle-off"));
            var oldVersion = Version(cut);
            Click(oldVersion);
            Check(pane.SelectedSource == cut && pane.StartPosition == 0 && !pane.WatchedProgress.IsVisible &&
                !pane.Restart.IsVisible && pane.Definition.Text == "800P" && pane.SourceSummary.Text.Contains("H.264") &&
                pane.ExpandedInfo.IsVisible && pane.SelectedSubtitle == null,
                "切换短版立即重算画质和片长，清除越界续播与上一版本的选轨");
            Click(stale);
            Click(Version(feature));
            Click(oldVersion);
            Check(!pane.SubtitlesOff && pane.SelectedSource == feature && pane.StartPosition == 46 * 60,
                "旧版按钮不能误切音轨和版本，返回长版可恢复续播");
            pane.UpdateProgress(new WatchState(0, true, true));
            Check(!pane.WatchedProgress.IsVisible && !pane.Restart.IsVisible, "标为已看后同步收起续播提示");
        }
        finally { host.Close(); }
        await CheckOpeningSceneAsync(movie);
    }
}
