using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Lumora.Windows;
using Lumora.Windows.Playback;

internal static partial class Program
{
    private static async Task LocalChecksAsync(string folder)
    {
        QueueNameChecks();
        var temp = Directory.CreateTempSubdirectory("lumora-files-");
        var child = temp.CreateSubdirectory("其他季");
        var many = temp.CreateSubdirectory("多集");
        var created = new List<string>();
        string Copy(string name, bool video = true, DirectoryInfo? parent = null)
        {
            var path = Path.Combine((parent ?? temp).FullName, name);
            if (video) File.Copy(Path.Combine(folder, "回看练习.mp4"), path);
            else File.WriteAllText(path, "测试文件");
            created.Add(path);
            return path;
        }
        try
        {
            var last = Copy("山海之间 · 第10集.mp4");
            var first = Copy("山海之间 · 第1集.mp4");
            var second = Copy("山海之间 · 第2集.MP4");
            var third = Copy("山海之间 · 第3集.mp4");
            var broken = Copy("山海之间 · 第4集.mp4", false);
            var ignored = Copy("说明.txt", false);
            var nested = Copy("第5集.mp4", true, child);
            Copy("山海之间 · 第2集.srt", false);
            var files = await LocalFiles.ResolveAsync([temp.FullName, first, last, ignored], None);
            Check(files.Paths.SequenceEqual([first, second, third, broken, last], StringComparer.OrdinalIgnoreCase),
                "文件夹只读本层，去重、过滤非视频并按数字自然排序");
            var several = await LocalFiles.ResolveAsync([last, second, first, second, ignored], None);
            Check(several.Paths.SequenceEqual([first, second, last]), "多选视频与文件夹排序一致");
            var bad = await LocalFiles.ResolveAsync([Path.Combine(folder, "没有这个目录"), "bad\0name"], None);
            Check(bad.Paths.Length == 0 && bad.Notice != null, "损坏路径和空选择有中文提示");
            using var stop = new CancellationTokenSource();
            stop.Cancel();
            bool stopped = false;
            try { await LocalFiles.ResolveAsync([temp.FullName], stop.Token); }
            catch (OperationCanceledException) { stopped = true; }
            Check(stopped, "取消目录读取不会继续开播");
            var player = new PlayerView(files) { Silent = true };
            player.ApplySettings(new ViewerSettings(Volume: 42, Speed: 1.5));
            Show(player);
            try
            {
                await Ready(player);
                Click(player.PlayButton);
                await Until(() => player.LastSample?.Paused == true, "本地队列未暂停");
                player.Seek(17.25);
                await Until(() => player.LastSample?.Position is > 17.2 and < 17.32, "文件未定位");
                var engine = player.Engine;
                var handle = player.Video.Handle;
                Check(SendKey(player, Key.E) && player.EpisodePanel.IsVisible && player.EpisodeRows.Children.Count == 5 &&
                    player.AutoPlay.IsChecked == true && player.AddFiles.IsVisible && player.AddFolder.IsVisible,
                    "E 打开本地队列，多选默认连播，可以追加文件或目录");
                QueueFileCard Card(int i) => (QueueFileCard)Row(i).Content;
                Check(Card(0).Status == "已暂停" && Card(0).Time.StartsWith("00:17 / 01:05") &&
                    Card(0).Fraction is > .26 and < .27 && Card(1).Status == "下一个播放" &&
                    Card(2).Status == "待播放" && Card(2).Time == "", "本地队列显示实播位置与已知片长，未播放项没有猜测值");
                player.AutoPlay.IsChecked = false;
                Check(Card(1).Status == "待播放", "关闭连播后移除下一个提示");
                player.AutoPlay.IsChecked = true;
                player.SetRepeat(RepeatMode.Item);
                Check(Card(1).Status == "待播放", "单集循环不标记下一项");
                player.SetRepeat(RepeatMode.None);
                await Task.Delay(1150);
                await CapturePlayer(player, "local-queue");
                var saved = Row(1);
                await player.AppendLocalAsync([nested, second, last]);
                Check(player.Engine == engine && player.FileIndex == 0 && player.FileCount == 6 &&
                    player.EpisodeRows.Children.Count == 6, "播放中追加不重复，也不打断原视频");
                Click(saved);
                Check(player.FileIndex == 0 && player.Engine == engine && player.EpisodePanel.IsVisible,
                    "列表更新后旧行点击失效");
                Button Row(int i, bool menu = false) => (Button)((DockPanel)player.EpisodeRows.Children[i]).Children[menu ? 0 : 1];
                void Pick(int i, string command)
                {
                    Click(Row(i, true));
                    var menu = player.ActiveMenu!;
                    var item = menu.Items.OfType<MenuItem>().Single(c => Equals(c.Header, command));
                    if (!item.IsEnabled) throw new InvalidOperationException($"队列菜单不可用 {command}");
                    item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                    menu.IsOpen = false;
                }
                Pick(2, "下一个播放");
                Check(Card(1).Status == "下一个播放" && Card(2).Status == "待播放", "调整顺序后更新下一条提示");
                Check((string)Row(1).Tag == third && (string)Row(2).Tag == second, "指定下一个播放后当前文件不变");
                Pick(0, "下移");
                Check(player.FileIndex == 1 && (string)Row(1).Tag == first, "重排当前文件时按对象保持选中");
                Pick(0, "下一个播放");
                Pick(5, "从队列移除");
                Check(File.Exists(nested) && player.FileCount == 5 && player.FileIndex == 0, "移除不触碰磁盘文件");
                Click(Row(0));
                Click(player.Screen);
                SendKey(player, Key.N);
                await Until(() => player.Engine != engine && player.FileIndex == 1 && player.LastSample?.Paused == true,
                    "暂停切换到下一个文件失败");
                Check(player.Movie.Text == Path.GetFileName(third) && player.Video.Handle == handle && player.IsFullScreen &&
                    player.Engine!.Video == engine!.Video &&
                    player.LastSample is { Rate: 1.5, Volume: 42, Position: < .3 }, "全屏切文件保留参数与暂停，同一宿主从新片头打开");
                SendKey(player, Key.P);
                await Until(() => player.FileIndex == 0 && player.LastSample is { Paused: true, Position: > 17.2 and < 17.32 },
                    "上一条文件进度未恢复");
                Check(player.IsFullScreen && player.Error == null, "切回上一条恢复到 17.25 秒");
                Click(player.Screen);
                Click(player.EpisodeButton);
                Click(Row(1));
                await Until(() => player.FileIndex == 1 && player.LastSample?.Paused == true && Card(1).Status == "已暂停",
                    "本地队列内暂停换片后当前项没有更新");
                Check(Card(0).Status == "上次看到" && Card(0).Time.StartsWith("00:17 / 01:05") &&
                    Card(0).Fraction is > .26 and < .27, "上一项保留本次观看位置、时长和进度条");
                player.Seek(33.5);
                await Until(() => Card(1).Fraction is > .51 and < .52 && Card(1).Time.StartsWith("00:33"),
                    "当前卡片没有跟进新的定位");
                await Task.Delay(1150);
                await CapturePlayer(player, "queue-progress");
                Click(Row(3));
                await Until(() => player.Recovery.IsVisible, "坏文件未出现恢复页");
                SendKey(player, Key.E);
                Check(player.EpisodePanel.IsVisible && Card(3).Status == "打开失败" && Card(3).Time == "",
                    "坏文件可以按 E 查看独立失败状态，无虚构进度");
                SendKey(player, Key.E);
                Check(player.FileIndex == 3 && player.RetryFile.IsVisible, "损坏文件保留队列并提供下一个入口");
                Capture(player, "local-error");
                Click(player.RetryFile);
                await Until(() => player.FileIndex == 4 && player.LastSample != null, "失败后跳到下一个文件失败");
                Check(player.Error == null && !player.NextItemButton.IsEnabled && player.PreviousItemButton.IsEnabled &&
                    player.Engine!.Video != engine!.Video,
                    "损坏后可继续，最后一项不越界");
                if (player.LastSample!.Paused) Click(player.PlayButton);
                await Until(() => !player.LastSample!.Paused, "恢复播放失败");
                SendKey(player, Key.L);
                await Until(() => player.LastSample?.Rate == 2, "切片前加速失败");
                Click(player.EpisodeButton);
                Click(Row(0));
                await Until(() => player.FileIndex == 0 && player.LastSample != null, "换片未完成");
                SendKey(player, Key.L, true);
                Check(player.LastSample?.Rate == 1.5, "按住加速时切换文件不会把临时倍速带给下一项");
                var output = player.Engine!.Video;
                player.Seek(65);
                await Until(() => player.FileIndex == 1 && player.LastSample is { Paused: false, Rate: 1.5 },
                    "正常结束后未接播原队列的下一条");
                Check(player.Error == null && player.Video.Handle == handle && player.Target == null &&
                    player.Engine!.Video == output, "本地自然结束自动连播，沿用视频输出，无服务端播放目标");
                if (!player.EpisodePanel.IsVisible) Click(player.EpisodeButton);
                Check(Card(0).Status == "已看完" && Card(0).Fraction == 1 &&
                    Card(1).Status == "正在播放", "自然接播后已看完一项，当前状态跟随新文件");
                Click(player.EpisodeButton);
                player.AutoPlay.IsChecked = false;
                player.Seek(65);
                await player.Finished.WaitAsync(TimeSpan.FromSeconds(6));
                Check(player.Completed && player.FileIndex == 1, "关闭连播后自然结束，不进入下一个文件");
            }
            finally { await Close(player); }

            for (int i = 0; i < 508; i++) Copy($"演示{i:000}.mp4", false, many);
            var page = await LocalFiles.ResolveAsync([many.FullName], None);
            Check(page.Paths.Length == 500 && page.Notice != null && page.Paths[^1].EndsWith("499.mp4"),
                "超长目录按自然顺序保留前 500 项且明确提示");
            var large = new PlayerView(new LocalSelection([first, .. page.Paths.Take(498), last])) { Silent = true };
            Show(large);
            try
            {
                await Ready(large);
                Click(large.EpisodeButton);
                Check(large.EpisodeRows.Children.Count == 30 && large.Later.IsEnabled && !large.Earlier.IsEnabled,
                    "500 项队列只创建一页控件");
                for (int i = 0; i < 16; i++) Click(large.Later);
                Check(large.EpisodeRows.Children.Count == 20 && !large.Later.IsEnabled && large.Earlier.IsEnabled,
                    "末页项目数量和翻页边界正确");
                Click(large.PlayingNow);
                Check(!large.Earlier.IsEnabled && large.PageLabel.Text.StartsWith("1 / 17"), "定位当前播放回到正确页");
                await CheckLocalFinder(large, first, last);
            }
            finally { await Close(large); }
            await CheckLongFileNamesAsync(first);
        }
        finally
        {
            foreach (var path in created) File.Delete(path);
            child.Delete();
            many.Delete();
            temp.Delete();
        }
    }
}
