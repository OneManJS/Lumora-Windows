using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Lumora.Windows;
using Lumora.Windows.Playback;
using Lumora.Windows.Server;

internal static partial class Program
{
    private static IEnumerable<T> VisualElements<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T found) yield return found;
            foreach (var nested in VisualElements<T>(child)) yield return nested;
        }
    }

    private static async Task DialogueChecksAsync(string folder)
    {
        var tests = new[]
        {
            ("WEBVTT\n\nNOTE 提示\n00:01.100 --> 00:02.500\n隐藏\n\n编号\n00:04.001 --> 00:07.005 line:90%\n<v 小船>星 &amp; 海</v>\n下一行\n\n", "星 & 海 下一行"),
            ("[Events]\nFormat: Layer, Start, End, Style, Text\nDialogue: 0,0:00:04.001,0:00:07.005,Default,{\\b1}云,海\\N月亮\n", "云,海 月亮"),
            ("1\r\n00:00:04,001 --> 00:00:07,005\r\n<i>晚霞</i> 和 月亮\r\n\r\n", "晚霞 和 月亮")
        };
        foreach (var (raw, text) in tests)
            Check(DialogueScript.Parse(Encoding.UTF8.GetBytes(raw), None) is [{ Start: 4.001, End: 7.005 } line] &&
                line.Text == text, $"时间、样式和换行正确解析为「{text}」");
        var invalid = "10\n00:00:03,000 --> 00:00:02,200\n反向时间\n\n00:60:50,111 --> 02:01:00,000\n越界\n";
        Check(DialogueScript.Parse(Encoding.UTF8.GetBytes(invalid), None).Length == 0 &&
            DialogueScript.Parse(new byte[SubtitleBuffer.MaxBytes + 1], None).Length == 0,
            "忽略倒置、溢出时间和超出容量的字幕");
        var source = new StringBuilder();
        for (int i = 0; i < 20015; i++)
        {
            var start = TimeSpan.FromSeconds(i * 2);
            source.AppendLine((i + 1).ToString());
            source.AppendLine($@"{start:hh\:mm\:ss},000 --> {start.Add(TimeSpan.FromSeconds(1)):hh\:mm\:ss},600");
            source.AppendLine($"星海 {i:D5}").AppendLine();
        }
        var bytes = Encoding.UTF8.GetBytes(source.ToString());
        var watch = Stopwatch.StartNew();
        var large = await Task.Run(() => DialogueScript.Parse(bytes, None));
        Console.WriteLine($"台词解析 · {bytes.Length} 字节，{large.Length} 条，{watch.Elapsed.TotalMilliseconds:F1} 毫秒");
        Check(large.Length == 20000 && DialogueScript.At(large, 20002.45) == 10001 &&
            DialogueScript.At(large, -.01) == -1 && large[^1].Text == "星海 19999", "两万句按时间查找，首尾及容量限制正确");
        await SubtitleForwardingAsync();

        var temp = Directory.CreateTempSubdirectory("lumora-dialogue-");
        try
        {
            var file = Path.Combine(temp.FullName, "海边的夜航.mp4");
            var next = Path.Combine(temp.FullName, "下一站.mp4");
            File.Copy(Path.Combine(folder, "回看练习.mp4"), file);
            File.Copy(file, next);
            string[] text = ["傍晚的风从北边吹来。", "你看对岸，已经亮灯了。", "等月亮升高一些，我们就出发。",
                "还记得上次出海吗？", "那天雾很大，连灯塔都看不清。", "今晚倒是个晴天。",
                "把船头朝向月亮。", "慢一点，让我再看一眼海岸。", "小镇的灯火越来越远。", "前面就是那座小岛。"];
            var words = new StringBuilder();
            for (int i = 0; i < text.Length; i++)
                words.Append($"{i + 1}\n00:00:{i * 5 + 1:00},000 --> 00:00:{i * 5 + 4:00},500\n{text[i]}\n\n");
            File.WriteAllText(Path.ChangeExtension(file, "zh-Hans.srt"), words.ToString());
            var player = new PlayerView(new LocalSelection([file, next])) { Silent = true };
            player.ApplySettings(new ViewerSettings(SubtitleLanguage: "chs"));
            var host = player.Standalone();
            Show(host);
            try
            {
                await Ready(player);
                var mpv = player.Engine!;
                Click(player.PlayButton);
                await Until(() => player.LastSample?.Paused == true, "查看台词前未暂停");
                player.Seek(12.2);
                await Until(() => mpv.Get("sub-text")?.Contains("升高") == true, "主字幕未到达第 3 句");
                ClickEntry(player.CaptionMenu(false), "台词本");
                await Until(() => player.Dialogue is { Total: 10, Current.Start: 11 }, "台词本未显示对应台词");
                var pane = player.Dialogue!;
                Check(pane.Following && !pane.Live && pane.Next.IsEnabled && pane.Repeat.IsEnabled && pane.Lines.Items.Count == 10,
                    "按时间高亮主字幕，打开列表不改变当前暂停帧");
                await CapturePlayer(player, "dialogue");
                pane.Filter.Text = "月亮";
                await Until(() => pane.Lines.Items.Count == 2 && !pane.Following, "搜索月亮应有两处匹配");
                Click(pane.Next);
                await Until(() => player.LastSample is { Position: >= 31 and < 31.2, Paused: true } &&
                    pane.Current?.Start == 31, "下一条应在搜索结果中跳转并保持暂停");
                Check(mpv.Get("sub-text")?.Contains("船头") == true && !pane.Next.IsEnabled, "按筛选结果向后定位，到最后一句禁用下一句");
                mpv.SetNumber("sub-delay", 1.5);
                await Until(() => pane.Lines.Items[0] is DialoguePane.Row { Time: "00:12" }, "正延迟未更新时间");
                SendKey(pane.Filter, Key.Enter);
                await Until(() => player.LastSample is { Position: >= 12.5 and < 12.7 } && pane.Current?.Start == 11,
                    "回车定位首条时未加上正偏移");
                await CapturePlayer(player, "dialogue-find");
                Check(mpv.Get("sub-text")?.Contains("升高") == true, "回车直达第一条匹配，正延迟已计入时间");
                var selected = (ListBoxItem)pane.Lines.ItemContainerGenerator.ContainerFromIndex(1);
                Check(VisualElements<DialogueWords>(selected).Single().Inlines.Count == 3, "只高亮这一行的匹配词");
                Click(VisualElements<Button>(selected).Single());
                await Until(() => player.LastSample is { Position: >= 32.5 and < 32.7, Paused: true }, "点击台词没有按正延迟定位");
                Click(VisualElements<Button>((ListBoxItem)pane.Lines.ItemContainerGenerator.ContainerFromIndex(0)).Single());
                await Until(() => player.LastSample is { Position: >= 12.5 and < 12.7 }, "点击第一句没有回到原处");
                SendKey(player, Key.Escape);
                await Until(() => pane.Following && pane.Lines.Items.Count == 10, "首次 Esc 应只清除筛选");
                mpv.SetNumber("sub-delay", -1.25);
                await Until(() => pane.Lines.Items[1] is DialoguePane.Row { Time: "00:04" }, "负延迟未更新时间");
                Click(pane.Previous);
                await Until(() => player.LastSample is { Position: >= 4.75 and < 4.9 } && pane.Current?.Start == 6,
                    "未按负延迟回到上一句");
                Check(mpv.Get("sub-text")?.Contains("对岸") == true, "负延迟下的画面、台词、进度一致");
                await Task.Delay(180);
                Click(pane.Repeat);
                await Until(() => player.LastSample?.Paused == false && mpv.Number("ab-loop-a") == 4.75 &&
                    mpv.Number("ab-loop-b") == 8.25 && Equals(pane.Repeat.Content, "停止复读"), "一键复读没有按校时后的边界开始");
                await Until(() => player.LastSample!.Position > 7.8, "复读未正常播放");
                await Until(() => player.LastSample!.Position < 5.5, "没有回到本句起点");
                Check(player.FileIndex == 0 && mpv.Get("sub-text")?.Contains("对岸") == true, "按内核起止时间复读，越过终点回到同一句");
                Click(pane.Repeat);
                await Until(() => mpv.Get("ab-loop-b") == "no", "停止复读后仍在循环");
                Click(player.PlayButton);
                await Until(() => player.LastSample?.Paused == true, "复读后暂停失败");
                host.Width = host.MinWidth;
                host.Height = host.MinHeight;
                pane.Filter.Text = "从来没有的词";
                await Until(() => pane.Lines.Items.Count == 0 && pane.Empty.IsVisible, "未展示搜索空态");
                Check(pane.Previous.IsVisible && !pane.Next.IsEnabled && pane.Filter.ActualWidth > 120, "最窄窗口可搜索和清空，空结果不可跳转");
                Click(pane.Clear);
                await CapturePlayer(player, "dialogue-small");
                SendKey(player, Key.Escape);
                Check(player.Dialogue == null && !player.SidePanel.IsVisible && pane.Total == 0,
                    "关闭后释放文字与结果，不在已关闭面板采集");
                player.StepDialogue(1);
                await Until(() => mpv.Get("sub-text")?.Contains("升高") == true, "不打开面板时内核跳下一句失败");
                player.StepDialogue(-1);
                await Until(() => mpv.Get("sub-text")?.Contains("对岸") == true, "内核跳上一句失败");
                Check(player.LastSample!.Paused, "不打开台词本也能跳相邻句，仍保持暂停");
                ClickEntry(player.CaptionMenu(false), "台词本");
                await Until(() => player.Dialogue?.Total == 10, "再次查看台词失败");
                var old = player.Dialogue!;
                Click(player.NextItemButton);
                await Until(() => player.FileIndex == 1 && player.LastSample != null && player.Dialogue == null,
                    "换片未清理台词本");
                ClickEntry(player.CaptionMenu(false), "台词本");
                await Until(() => player.Dialogue?.Message.Text.Contains("主字幕") == true, "无字幕片源未给出提示");
                Check(old.Total == 0 && player.Dialogue!.Total == 0 && !player.Dialogue.Next.IsEnabled,
                    "换片时清空旧文字和搜索结果，新片无字幕有操作引导");
                var huge = Path.Combine(temp.FullName, "长字幕.srt");
                File.WriteAllBytes(huge, bytes);
                Check(player.AddLocalSubtitle(huge), "接收两万句本地字幕");
                await Until(() => player.Engine!.Tracks("sub").Any(t => t.Selected && t.ExternalFile == huge),
                    "内核未选中两万句字幕");
                await Until(() => player.Dialogue?.Total == 20000, "载入新主字幕未刷新已打开的台词本");
                var big = player.Dialogue!;
                await Task.Delay(280);
                Check(big.Lines.ItemContainerGenerator.ContainerFromIndex(10000) == null &&
                    big.Lines.ItemContainerGenerator.ContainerFromIndex(0) != null, "两万句按可见区域生成控件");
                watch.Restart();
                big.Filter.Text = "星海 19999";
                await Until(() => big.Lines.Items.Count == 1, "两万句末条搜索未命中");
                Console.WriteLine($"搜索到末句 · 含输入等待 {watch.Elapsed.TotalMilliseconds:F1} 毫秒");
                Click(player.More);
                Check(player.OptionsPanel.IsVisible && big.Total == 0, "切换至播放设置时释放台词列表");
            }
            finally { await Close(player); }
        }
        finally { temp.Delete(true); }
    }

    private static async Task SubtitleForwardingAsync()
    {
        var cache = new SubtitleBuffer();
        async Task Forward(int id, byte[] data, bool partial = false)
        {
            using var response = new HttpResponseMessage(partial ? HttpStatusCode.PartialContent : HttpStatusCode.OK);
            response.Content = new ByteArrayContent(data);
            if (partial) response.Content.Headers.ContentRange = new ContentRangeHeaderValue(1, data.Length, data.Length + 1);
            using var dest = new MemoryStream();
            await cache.ForwardAsync(id, response, dest, None);
            if (!dest.ToArray().SequenceEqual(data)) throw new InvalidOperationException("字幕转发内容有变化");
        }
        await Forward(1, [1, 2, 3]);
        await Forward(2, [3, 4]);
        await Forward(3, [5, 6]);
        await Forward(4, [7, 8], true);
        await Forward(5, new byte[SubtitleBuffer.MaxBytes + 1]);
        Check(cache.Get(1) == null && cache.Get(2) is [3, 4] && cache.Get(3) is [5, 6] &&
            cache.Get(4) == null && cache.Get(5) == null, "仅保留最近两条完整响应，分片与超大字幕照常转发");
        cache.Clear();
        Check(cache.Get(2) == null && cache.Get(3) == null, "会话关闭清除所有字幕字节");
    }
}
