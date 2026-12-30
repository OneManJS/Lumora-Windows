using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Lumora.Windows.Playback;

internal static partial class Program
{
    private static void QueueNameChecks()
    {
        static string Fit(string name, params string[] words) =>
            QueueTitle.Shorten(name, words, candidate => candidate.Length <= 16);
        string doc = "纪录片·春天的雪线之上·旅行特别篇";
        string language = doc + " 第十七集 多声道 无旁白 双语字幕 高清修复版";
        Check(Fit("旅行日志") == "旅行日志" && Fit(language).Contains("第十七集") &&
            Fit(doc + ".S02E17.2160p.HEVC").Contains("S02E17") &&
            Fit(doc + ".第三版.00172").EndsWith("00172"), "同名前缀时保留中文集数、季集号或末尾编号");
        Check(Fit(language, "无旁白").Contains("无旁白"), "截短片名时优先保留靠后的搜索命中词");
        string emoji = string.Concat(Enumerable.Repeat("🌅e\u0301", 10));
        string label = Fit(emoji);
        var utf8 = new System.Text.UTF8Encoding(false, true);
        Check(utf8.GetString(utf8.GetBytes(label)) == label && !label.Contains("e…") &&
            !label.Contains("…\u0301"), "截短时没有拆开表情和组合字符");
    }

    private static async Task CheckLongFileNamesAsync(string file)
    {
        const string head = "山海之间 · 远山与海的旅行纪录 · 未删减长篇特别版";
        string[] names = [$"{head}.S02E17.2160p.HEVC.HDR.mkv", $"{head}.S02E18.2160p.HEVC.HDR.mkv",
            $"{head} 第十九集 海上清晨 双语字幕.mp4", $"{head} 实地拍摄结束后的采访 00215.mp4"];
        var player = new PlayerView(new LocalSelection([file, .. names.Select(n => Path.Combine(Path.GetDirectoryName(file)!, n))]))
            { Silent = true };
        var host = player.Standalone();
        Show(host);
        try
        {
            await Ready(player);
            Click(player.PlayButton);
            await Until(() => player.LastSample?.Paused == true, "长文件名排版检查未暂停");
            var engine = player.Engine;
            Click(player.EpisodeButton);
            QueueTitle Title(int i) => ((QueueFileCard)((Button)((DockPanel)player.EpisodeRows.Children[i]).Children[1]).Content).Title;
            await Until(() => Title(2).Text.Contains('…'), "长片名没有完成截短");
            Check(Title(1).Text.Contains("S02E17") && Title(2).Text.Contains("S02E18") &&
                Title(3).Text.Contains("第十九集") && Title(4).Text.EndsWith("00215"),
                "队列实测不同的中英文集数和尾部编号仍可辨认");
            await CapturePlayer(player, "queue-titles");
            QueueFileCard Next() => (QueueFileCard)((Button)((DockPanel)player.EpisodeRows.Children[1]).Children[1]).Content;
            player.Seek(7);
            await Until(() => player.LastSample?.Position is > 6.9 and < 7.1, "片段起点没有就绪");
            SendKey(player, Key.A);
            player.Seek(11);
            await Until(() => player.LastSample?.Position is > 10.9 and < 11.1, "片段终点没有就绪");
            SendKey(player, Key.B);
            await Until(() => player.LastSample?.Position is > 6.9 and < 7.1 && Next().Status == "待播放",
                "设置 A–B 片段后仍标记下一项");
            SendKey(player, Key.C);
            await Until(() => Next().Status == "下一个播放", "解除片段循环后没有恢复连播提示");
            Check(player.AutoPlay.IsChecked == true, "片段循环只隐藏下一个提示，未改动连播开关");
            await OpenTimer(player, "播完当前文件就停");
            Click(player.EpisodeButton);
            Check(Next().Status == "待播放", "定时播完就停时不再显示下一条将自动播放");
            host.Width = host.MinWidth;
            host.Height = host.MinHeight;
            Click(player.CompactQueue);
            player.LocalFinder!.Filter.Text = "海上清晨";
            await Until(() => player.EpisodeRows.Children.Count == 1 && Title(0).Text.Contains('…'), "窄窗长片名未更新");
            Check(Title(0).Text.Contains("海上清晨") && player.Engine == engine && player.FileIndex == 0 &&
                player.LocalReads == 0, "窄窗截短保留搜索命中词，浏览未打开的文件名不取帧也不切片");
            await CapturePlayer(player, "queue-titles-small");
        }
        finally { await Close(player); }
    }

    private static async Task CheckLocalFinder(PlayerView player, string first, string last)
    {
        var engine = player.Engine;
        var output = player.Video.Handle;
        player.UpdateLayout();
        Check(player.LocalFinder?.IsVisible == true && player.PageJump.IsHitTestVisible,
            "长队列自动提供搜索和页码入口");
        var finder = player.LocalFinder!;
        var input = finder.Filter;
        Button Row(int i, bool menu = false) => (Button)((DockPanel)player.EpisodeRows.Children[i]).Children[menu ? 0 : 1];
        Click(player.PageJump);
        var pages = player.ActiveMenu!;
        var buttons = pages.Items.OfType<MenuItem>().ToArray();
        Check(buttons.Length == 17 && buttons[0].IsChecked && buttons[16].Header.ToString()!.Contains("481 – 500"),
            "页码菜单为五百项展示十七个准确范围");
        ClickEntry(pages, "第 17 页");
        pages.IsOpen = false;
        Check(player.EpisodeRows.Children.Count == 20 && Equals(Row(19).Tag, last), "点一次页码可到最后一页");
        var old = Row(19);
        var watch = Stopwatch.StartNew();
        input.Text = "没有";
        input.Text = "演示";
        input.Text = "示4 MP4";
        Click(old);
        await Until(() => player.SeasonTitle.Text.Contains("找到 98 项") && player.EpisodeRows.Children.Count == 30,
            "快速修改关键词没有更新最后一批结果");
        Console.WriteLine($"搜索 500 项 · 含输入等待 {watch.Elapsed.TotalMilliseconds:F1} 毫秒");
        Check(player.Engine == engine && ((string)Row(0).Tag).EndsWith("400.mp4") &&
            player.PageLabel.Text.StartsWith("1 / 4"), "多关键词忽略大小写，旧行失效，不改变正在播放的文件");
        SendKey(input, Key.PageDown);
        Check(player.PageLabel.Text.StartsWith("2 / 4") && ((string)Row(0).Tag).EndsWith("430.mp4"),
            "搜索框翻页保留条件和原始序号");
        SendKey(input, Key.PageUp);
        Check(!player.Earlier.IsEnabled && player.FileCount == 500 && player.FileIndex == 0,
            "筛选只改变显示，不修改队列顺序");
        input.Text = "#501";
        await Until(() => player.EpisodeHint.IsVisible && player.EpisodeRows.Children.Count == 0,
            "超出数量的序号未显示空结果");
        Check(!player.EpisodePager.IsVisible && player.EpisodeHint.Text.Contains("Esc") && SendKey(input, Key.Enter) &&
            player.FileIndex == 0, "空结果不播放也不跳回原列表");
        SendKey(input, Key.Escape);
        Check(input.Text == "" && player.EpisodeRows.Children.Count == 30 && player.EpisodePanel.IsVisible &&
            Equals(Row(0).Tag, first), "首次 Esc 清空搜索并定位到当前文件");
        input.Text = "山海";
        await Until(() => player.EpisodeRows.Children.Count == 2, "未筛选到两条山海之间");
        Check(Equals(Row(0).Tag, first) && Equals(Row(1).Tag, last) && !player.EpisodePager.IsVisible,
            "跨首页和末页的两条结果保留原文件顺序");
        var caption = ((QueueFileCard)Row(1).Content).Title;
        Check(caption.Inlines.OfType<System.Windows.Documents.Run>().Any(run => run.Text == "山海" &&
            run.Foreground == player.FindResource("Accent")), "队列搜索命中词以主题色标记");
        await CapturePlayer(player, "queue-find");
        var host = Window.GetWindow(player);
        host.Width = host.MinWidth;
        host.Height = host.MinHeight;
        input.Text = "演示";
        await Until(() => player.EpisodeRows.Children.Count == 30 && player.EpisodePager.IsVisible, "长列表未恢复");
        await CapturePlayer(player, "queue-find-small");
        Check(player.EpisodeScroller.ViewportHeight >= 2 * ((DockPanel)player.EpisodeRows.Children[0]).ActualHeight &&
            input.ActualWidth > 140 &&
            player.AddFolder.TranslatePoint(new Point(player.AddFolder.ActualWidth, 0), player.PlayingNow).X <= 0,
            "最小窗口同时显示搜索、分页、添加、当前项入口和至少两条完整结果");
        input.Text = "＃500";
        await Until(() => player.EpisodeRows.Children.Count == 1 && Equals(Row(0).Tag, last), "全角序号未定位末项");
        Click(Row(0, true));
        var options = player.ActiveMenu!;
        ClickEntry(options, "下一个播放");
        options.IsOpen = false;
        Check(player.FileCount == 500 && player.FileIndex == 0 && ((string)Row(0).Tag).EndsWith("497.mp4"),
            "筛选中调整顺序后重新按队列位置计算序号");
        input.Text = "#2";
        SendKey(input, Key.Enter);
        await Until(() => player.FileIndex == 1 && player.LastSample is { Paused: false } && player.Engine != engine,
            "快速回车没有按当前输入播放");
        Check(player.Movie.Text == Path.GetFileName(last) && player.Video.Handle == output &&
            player.EpisodeRows.Children.Count == 1 && player.PreviousItemButton.IsEnabled && player.NextItemButton.IsEnabled,
            "回车立即处理最新输入，仍按实际队列提供前后项并复用视频宿主");
        Click(player.PlayingNow);
        Check(input.Text == "" && Equals(Row(1).Tag, last) && player.EpisodeRows.Children.Count == 30,
            "定位当前按钮清空筛选并还原真实位置");
        input.Text = "演示";
        Click(player.EpisodeButton);
        await Task.Delay(200);
        Check(!player.SidePanel.IsVisible && input.Text == "" && player.FileIndex == 1,
            "关闭搜索后延迟任务不能恢复旧列表或切换文件");
        Click(player.EpisodeButton);
        Click(player.CompactQueue);
        Check(!finder.IsVisible && player.EpisodePanel.IsVisible, "队列内可以单独收起搜索栏");
        Click(player.CompactQueue);
        await Until(() => finder.IsVisible && input.IsKeyboardFocused, "搜索栏未自动获得焦点");
        Check(FileFinder.Find("山海", 1, _ => @"C:\山海\其他片名.mkv").Length == 0 &&
            FileFinder.Find("#0", 1, _ => first).Length == 0, "仅检索文件名，不使用目录文字，不接受零号项");
    }
}
