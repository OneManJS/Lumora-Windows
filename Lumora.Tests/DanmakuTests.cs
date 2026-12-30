using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml;
using Lumora.Windows;
using Lumora.Windows.Playback;
using Lumora.Windows.Server;

internal static partial class Program
{
    private static async Task CheckDanmakuAsync(string address, string local)
    {
        string root = Path.GetDirectoryName(local)!;
        var xml = Path.Combine(root, "山海之间 · 第 1 集.xml");
        var invalid = Path.Combine(root, "无效.xml");
        var many = Path.Combine(root, "上限.xml");
        await File.WriteAllTextAsync(xml, """
            <?xml version="1.0" encoding="UTF-8"?>
            <i>
              <d p="2.2,1,25,16777215,0,0,0">这片星空真美</d><d p="2.3,1,25,16777215">这片星空真美</d>
              <d p="3.5,4,25,16767366">月亮升起来了</d>
              <d p="3.0,5,25,6225919">今晚的风很轻</d>
              <d p="2.7,6,25,16768457">看，流星！</d>
              <d p="26,5,25,65280">到达第二段</d>
              <d p="NaN,1,25,110">缺少时间</d>
              <d p="4,7,25,16777215">特殊指令</d>
              <d p="-1,1,25,12">早于片头</d>
              <d p="4,1,25,16777216">色值溢出</d>
              <d p="31,1,25,255">{\pos(10,20)}\N测试&#xA;换行&#x202e; &amp; 文本</d>
            </i>
            """);
        await File.WriteAllTextAsync(invalid, """
            <!DOCTYPE i [<!ENTITY t "禁止实体">]><i><d p="5,5,25,255">&t;</d></i>
            """);
        var file = await Task.Run(() => DanmakuFile.Read(xml, None));
        Check(file.Comments.Length == 6 && file.Skipped == 5 && file.Comments[2].Mode == 5,
            "解析相邻、乱序及重复弹幕，忽略负时间、非有限时间、异常颜色和特殊模式");
        var literal = file.Comments[^1];
        Check(literal.Bgr == 0xff0000 && !literal.Text.Any(c => c is '\\' or '{' or '}' or '\n' or '\u202e') &&
            literal.Text.Contains("换行 & 文本"), "转换 RGB 到 ASS 色值，样式标签、换行和方向符不能改变叠层");
        bool Invalid(string path)
        {
            try { DanmakuFile.Read(path, None); }
            catch (Exception e) when (e is InvalidDataException or XmlException) { return true; }
            return false;
        }
        Check(Invalid(invalid) && Invalid(@"\\invalid\unreachable\弹幕.xml"), "拒绝 DTD 声明和网络路径");
        using (var stream = File.Create(many)) stream.SetLength(DanmakuFile.MaxBytes + 1);
        Check(Invalid(many), "超过 8 MiB 的文件在解析前拒绝");
        var plan = new DanmakuTimeline(file, new(), None);
        var a = plan.Render(5, 1280, out bool moving);
        var b = plan.Render(5.5, 1280, out _);
        Check(moving && a != b && a.Contains("今晚") && a.Contains("月亮") && a.Contains("流星") &&
            a.Contains("星空") && plan.Render(5, 1280, out _) == a && plan.Render(20, 1280, out _) == "",
            "滚动、逆向、顶部和底部按播放位置重算，拖回同一帧结果一致");
        var filtered = new DanmakuTimeline(file, new(Lines: 3, Filter: "今晚，星空"), None);
        var small = filtered.Render(5, 1280, out _);
        Check(!small.Contains("今晚") && !small.Contains("星空") && small.Contains("流星") && small.Contains("月亮"),
            "中文分隔符屏蔽多个关键词，不误删其他内容");
        var large = await Task.Run(() =>
        {
            using (var output = File.CreateText(many))
            {
                output.Write("<i>");
                for (int i = 0; i < 50000; i++) output.Write($"<d p=\"{i / 10},1,25,16777215\">样本 {i}</d>");
                output.Write("</i>");
            }
            var watch = Stopwatch.StartNew();
            var source = DanmakuFile.Read(many, None);
            double parse = watch.Elapsed.TotalMilliseconds;
            watch.Restart();
            var schedule = new DanmakuTimeline(source, new(8, Filter: "关键词，天空，筛选"), None);
            double layout = watch.Elapsed.TotalMilliseconds;
            watch.Restart();
            int longest = 0;
            for (int i = 0; i < 10000; i++)
                longest = Math.Max(longest, schedule.Render((i * 777) % 5000, 1280, out _).Split('\n').Length);
            Console.WriteLine($"弹幕 · 5 万条解析 {parse:F1} ms，排布 {layout:F1} ms，"
                + $"一万次跳转渲染 {watch.Elapsed.TotalMilliseconds:F1} ms，单帧最多 {longest} 行");
            Check(source.Comments.Length == 50000 && longest == 8 && schedule.Count < 5000, "密集数据按行限流，单帧只检查活跃时间段");
            using var cancel = new CancellationTokenSource();
            cancel.Cancel();
            bool cancelled = false;
            try { DanmakuFile.Read(many, cancel.Token); }
            catch (OperationCanceledException) { cancelled = true; }
            Check(cancelled, "可取消大文件解析");
            using (var extra = new FileStream(many, FileMode.Open, FileAccess.Write))
            {
                extra.Seek(-4, SeekOrigin.End);
                extra.Write("<d p=\"5000,1,25,16777215\">x</d></i>"u8);
            }
            Check(Invalid(many), "5 万零一条拒绝加载");
            using (var restore = new FileStream(many, FileMode.Open, FileAccess.Write))
            {
                restore.SetLength(restore.Length - "<d p=\"5000,1,25,16777215\">x</d></i>"u8.Length);
                restore.Seek(0, SeekOrigin.End);
                restore.Write("</i>"u8);
            }
            return source;
        });

        using var client = new LibraryClient(new Uri(address), "windows-danmaku");
        await client.LoginAsync("admin", Environment.GetEnvironmentVariable("LUMORA_TEST_PASSWORD")!, None);
        var item = await client.DetailsAsync("film3", None);
        var player = new PlayerView(client, new PlaybackTarget(item, item.DefaultSource), 5) { Silent = true };
        player.ApplySettings(new ViewerSettings(SubtitleLanguage: "chs", SecondaryLanguage: "en"));
        Show(player);
        try
        {
            await Ready(player);
            var mpv = player.Engine!;
            bool Dual() => mpv.Get("sub-text")?.Contains("第一颗") == true &&
                mpv.Get("secondary-sub-text")?.Contains("first star") == true;
            await Until(Dual, "双字幕未开启");
            Click(player.PlayButton);
            await Until(() => player.LastSample is { Paused: true, Subtitle: 4 }, "暂停失败");
            // 上一帧同样可能落在目标附近，不能把尚未处理定位命令的旧采样当作暂停起点。
            player.Seek(5.29);
            await Until(() => player.LastSample is { Paused: true, Position: > 5.27 and < 5.35 }, "未停到相邻帧");
            var beforeSeek = player.LastSample!;
            player.Seek(5.25);
            await Until(() => player.LastSample is { Paused: true, Subtitle: 4 } sample &&
                !ReferenceEquals(beforeSeek, sample) && Math.Abs(sample.Position - 5.25) < .001 &&
                mpv.Get("seeking") == "no" && Dual(), "精确定位后未收到新的暂停采样和双字幕");
            var at = player.LastSample!.Position;
            Check(!player.CommentsVisible && player.AddCompanionFile(xml), "默认不载入弹幕，接收拖入的 XML");
            await Until(() => player.CommentsVisible && player.CommentOverlay.Contains("星空"), "弹幕未显示");
            var text = player.CommentOverlay;
            await Task.Delay(1200);
            Console.WriteLine($"相邻帧定位 · 定位前 {beforeSeek.Position:F6} 秒，首样本 {at:F6} 秒，" +
                $"暂停 1.2 秒后 {player.LastSample.Position:F6} 秒，叠层相同 {player.CommentOverlay == text}，双字幕 {Dual()}");
            Check(player.CommentError == null && player.CommentOverlay == text && player.LastSample.Position == at &&
                player.LastSample is { Paused: true, Subtitle: 4 } && Dual() &&
                mpv.Get("sid") != mpv.Get("secondary-sid"), "弹幕随暂停静止，实际双字幕和主字幕上报不受影响");
            await CapturePlayer(player, "danmaku");
            player.BeginPicture(new Point(130, 280), 1);
            player.MovePicture(new Point(460, 280));
            await CapturePlayer(player, "picture-captions");
            Check(player.CommentOverlay == text && Dual() && player.LastSample.Position == at,
                "预览定位不重排弹幕，不改变双字幕和实际位置");
            CompareCommentImages("picture-captions", "danmaku", "拖动提示");
            SendKey(player, Key.Escape);
            SendKey(player, Key.D);
            await Task.Delay(1150);
            await CapturePlayer(player, "danmaku-hidden");
            Check(!player.CommentsVisible && player.CommentOverlay == "" && Dual(), "按 D 隐藏叠层，双字幕均保留");
            CompareCommentImages("danmaku", "danmaku-hidden");
            Click(player.CommentButton);
            await Until(() => player.CommentOverlay == text, "恢复后位置改变");
            Check(player.CommentState.Text == "弹幕开" && player.CommentButton.ToolTip!.ToString()!.Contains("隐藏弹幕"),
                "播放栏可以重新开启弹幕并显示当前状态");
            await player.ImportCommentsAsync(invalid);
            Check(player.CommentError != null && player.CommentsVisible && player.CommentOverlay == text,
                "导入错误文件保留原弹幕，不中断视频");
            var stale = player.ImportCommentsAsync(many);
            await player.ImportCommentsAsync(xml);
            await stale;
            Check(player.CommentError == null && player.CommentCount == 6 && player.CommentCount < large.Comments.Length,
                "快速连续导入以最后一次为准，过期的大文件不能覆盖");
            Click(player.More);
            Click(player.DanmakuTab);
            await Task.Delay(1100);
            await CapturePlayer(player, "danmaku-settings");
            Button Setting(string label) => player.OptionRows.Children.OfType<Panel>()
                .SelectMany(p => p.Children.OfType<Button>()).Single(b => Equals(b.Tag, label));
            Click(Setting("50%"));
            await Until(() => player.CommentOverlay.Contains(@"\alpha&H7F") || player.CommentOverlay.Contains(@"\alpha&H80"),
                "弹幕不透明度未应用");
            Click(Setting("1.5×"));
            await Until(() => Setting("标准").IsEnabled, "速度调整未完成");
            Click(Setting("稀疏"));
            await Until(() => player.CommentOverlay.Split('\n').Length == 3, "密度调整未应用");
            var keywords = player.OptionRows.Children.OfType<DockPanel>().SelectMany(p => p.Children.OfType<TextBox>()).Single();
            keywords.Text = "星空，流星";
            Check(!SendKey(keywords, Key.D), "编辑关键词时 D 不切换叠层");
            SendKey(keywords, Key.Enter);
            await Until(() => !player.CommentOverlay.Contains("星空") && !player.CommentOverlay.Contains("流星") &&
                player.CommentOverlay.Contains("今晚"), "屏蔽词未生效");
            Check(Dual() && player.LastSample.Subtitle == 4, "弹幕筛选保持字幕轨道");
            player.Seek(25.75);
            await Until(() => player.LastSample.Position is > 25.7 and < 25.9 && player.CommentOverlay == "", "跳转后旧弹幕残留");
            Click(Setting("提前"));
            await Until(() => player.CommentOverlay.Contains("第二段"), "提前 0.5 秒无效");
            Click(Setting("重置"));
            await Until(() => player.CommentOverlay == "", "偏移复位失败");
            Click(Setting("移除"));
            Check(player.CommentCount == 0 && !player.CommentsVisible && player.CommentOverlay == "",
                "移除只清理弹幕，不会停止视频");
            keywords.Text = "";
            SendKey(keywords, Key.Enter);
            SendKey(player, Key.Escape);
            await player.ImportCommentsAsync(xml);
            player.Seek(4.5);
            await Until(() => player.CommentOverlay.Contains("星空"), "重载后不能回看");
            var start = player.CommentOverlay;
            SendKey(player, Key.OemCloseBrackets);
            Click(player.PlayButton);
            await Until(() => player.LastSample is { Rate: 1.25, Paused: false, Position: > 5.1 }, "倍速播放未启动");
            Check(player.CommentOverlay != start && player.CommentOverlay.Contains("星空"), "倍速播放滚动位置随内核时间推进");
            await Until(() => player.NextItemButton.IsEnabled, "下一集不可用");
            var old = player.ImportCommentsAsync(many);
            Click(player.NextItemButton);
            await old;
            await Until(() => player.CurrentId == "film6" && player.LastSample != null, "未能切换到下一集");
            Check(player.CommentCount == 0 && !player.CommentsVisible && player.CommentOverlay.Length == 0 &&
                player.CommentError == null && File.Exists(xml), "切集取消之前的载入，不串集、不删除 XML 文件");
        }
        finally { await Close(player); }
    }

    private static void CompareCommentImages(string showing, string hidden, string layer = "弹幕")
    {
        (byte[] Pixels, int Width, int Height) Data(string name)
        {
            using var source = File.OpenRead(Path.Combine(_output, name + "-video.png"));
            var bmp = new PngBitmapDecoder(source, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            var gray = new FormatConvertedBitmap(bmp.Frames[0], PixelFormats.Gray8, null, 0);
            var pixels = new byte[gray.PixelWidth * gray.PixelHeight];
            gray.CopyPixels(pixels, gray.PixelWidth, 0);
            return (pixels, gray.PixelWidth, gray.PixelHeight);
        }
        var (a, width, height) = Data(showing);
        var (b, width2, height2) = Data(hidden);
        if (width != width2 || height != height2) throw new InvalidOperationException($"开关{layer}时窗口尺寸改变");
        int middle = 0, edges = 0;
        for (int i = 0; i < a.Length; i++)
        {
            if (Math.Abs(a[i] - b[i]) < 30) continue;
            if (i / width < height * .15 || i / width > height * .81) edges++;
            else middle++;
        }
        Console.WriteLine($"开关{layer} · {width} × {height} 中间差异 {middle} 像素，上下字幕范围 {edges} 像素");
        Check(middle > 250 && edges < 50, $"原生播放画面实际显示{layer}，切换不影响上下字幕区域");
    }
}
