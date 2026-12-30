using System.IO;
using System.Windows;
using System.Windows.Input;
using Lumora.Windows;
using Lumora.Windows.Playback;

internal static partial class Program
{
    private static async Task CheckSkipLengthsAsync(string folder)
    {
        var plan = new SkipLengths(10, 12, true);
        Check(plan.Combine([], 60) is [{ From: 0, To: 10, Personal: true }, { From: 48, To: 60, Personal: true }] &&
            plan.Combine([], 40).Length == 0 && plan.Combine([], double.NaN).Length == 0,
            "新片按实际时长计算片尾，短片与未知时长不套用");
        var nativeIntro = new Segment(2, 9, true);
        Check(plan.Combine([nativeIntro], 60) is [{ Personal: false, From: 2, To: 9 },
            { Personal: true, Intro: false, From: 48 }], "已有片头时只补充缺少的片尾");
        Check(plan.Combine([new Segment(5, 15, false)], 60) is [{ Personal: false }],
            "自定片头不会覆盖服务器其他类型的标记");
        Check(!new SkipLengths(double.NaN, 0, true).Fits(65) && !new SkipLengths(.5, 3, true).Fits(65) &&
            !new SkipLengths(1, 1, true).Fits(65) && SkipEditor.Display(60) == "01:00" &&
            SkipEditor.Display(60.125) == "01:00.125", "拒绝过短范围，整分钟与小数秒可往返");
        var temp = Directory.CreateTempSubdirectory("lumora-skips-");
        try
        {
            var clips = new[] { "星海 · 第一集", "星海 · 第二集", "星海 · 第三集" }
                .Select(title => Path.Combine(temp.FullName, title + ".mp4")).ToArray();
            foreach (var clip in clips) File.Copy(Path.Combine(folder, "回看练习.mp4"), clip);
            var player = new PlayerView(new LocalSelection(clips)) { Silent = true };
            player.ApplySettings(new ViewerSettings(LocalPreview: false));
            var host = player.Standalone();
            Show(host);
            try
            {
                await Ready(player);
                Click(player.PlayButton);
                await Until(() => player.LastSample?.Paused == true, "设置前未暂停");
                async Task Seek(double value)
                {
                    player.Seek(value);
                    await Until(() => Math.Abs(player.LastSample!.Position - value) < .13 &&
                        player.Engine!.Get("seeking") != "yes", "定位失败 " + value);
                }
                async Task<SkipEditor> Open()
                {
                    player.OpenSkipEditor();
                    await Until(() => player.SkipPanel?.IsVisible == true && player.OptionScroll.VerticalOffset > 0,
                        "未定位到片头片尾设置");
                    return player.SkipPanel!;
                }
                Check(player.MarkedSegments.Count == 0 && !player.Skip.IsVisible, "未设定时不猜测本地片头片尾");
                await Seek(12);
                var form = await Open();
                Check(form.GroupRow.IsVisible && form.Group.IsChecked == false && form.Automatic.IsChecked == false,
                    "默认只在当前片生效且不自动跳过");
                form.Intro.Text = "1:83";
                Click(form.Apply);
                Check(form.Note.Text.Contains("请输入") && player.MarkedSegments.Count == 0, "无效时间不改变当前设置");
                form.Intro.Text = "0:30";
                form.Credits.Text = "20";
                Click(form.Apply);
                Check(form.Note.Text.Contains("一半"), "片头和片尾过长会提示缩短");
                Click(form.FromStart);
                await Seek(56);
                Click(form.ToEnd);
                Check(form.Intro.Text == "00:12" && form.Credits.Text == "00:09", "当前位置可以直接换算成片头或片尾时长");
                Click(form.Apply);
                await Until(() => player.Skip.IsVisible, "设置后未提供手动跳过片尾");
                Check(Equals(player.Skip.Content, "跳过片尾") && player.TimelineMarks.Children.Count == 3 &&
                    player.MarkedSegments.Count == 2 && player.SkipPanel == null, "两段标记进入时间轴，保存后返回播放画面");
                await Seek(2);
                await Until(() => Equals(player.Skip.Content, "跳过片头"), "未显示手动片头");
                Check(!player.KeepControls(false) && player.KeepControls(true), "手动跳过不挡住整个片头，暂停时仍保留操作栏");
                SendKey(player, Key.K);
                await Until(() => player.LastSample is { Position: >= 11.9 and <= 12.2, Paused: true }, "K 未跳过片头或丢失暂停");
                await Until(() => player.UseReturnPoint(true), "无法撤销片头跳转");
                await Until(() => player.LastSample?.Position is >= 1.9 and <= 2.2, "撤销未回到跳转前位置");
                Check(Equals(player.Skip.Content, "跳过片头"), "跳过自定片头后可撤销并回看");
                await Seek(11);
                await Until(() => player.Skip.IsVisible, "最后一秒没有手动跳过按钮");
                Click(player.Skip);
                await Until(() => player.LastSample?.Position is >= 11.9 and <= 12.2 && player.UseReturnPoint(true),
                    "短距离跳过无法撤销");
                await Until(() => player.LastSample?.Position is >= 10.9 and <= 11.2, "短距离撤销位置不对");
                Check(player.Skip.IsVisible, "片头只剩一秒时，跳过后也可撤销");
                Click(player.NextItemButton);
                await Until(() => player.FileIndex == 1 && player.LastSample is { Paused: true }, "切换第二项失败");
                Click(form.Apply);
                Check(player.MarkedSegments.Count == 0 && !player.Skip.IsVisible,
                    "本片设置不会沿用到新文件，旧面板点击不会写到新片");
                await Seek(22);
                form = await Open();
                form.Group.IsChecked = true;
                form.Automatic.IsChecked = true;
                form.Intro.Text = "00:12";
                form.Credits.Text = "00:09";
                await Task.Delay(850);
                await CapturePlayer(player, "skip-lengths");
                host.Width = host.MinWidth;
                host.Height = host.MinHeight;
                await Task.Delay(220);
                await CapturePlayer(player, "skip-lengths-small");
                Check(form.Flags.Columns == 2 && form.Apply.TranslatePoint(new Point(0, form.Apply.ActualHeight),
                    player.OptionScroll).Y <= player.OptionScroll.ViewportHeight &&
                    form.Remove.TranslatePoint(new Point(), player.OptionScroll).Y >= -1, "最小窗口下设置与应用同屏可用");
                SendKey(form.Credits, Key.Enter);
                Check(player.MarkedSegments.Count == 2 && !player.SidePanel.IsVisible, "输入框回车应用本次队列设置");
                Click(player.NextItemButton);
                await Until(() => player.FileIndex == 2 && player.LastSample is { Paused: true } &&
                    Equals(player.Skip.Content, "保留片头"), "切换后未进入自定片头倒计时");
                await Task.Delay(3200);
                Check(player.KeepControls(false), "自动跳过时不提前收起取消按钮");
                Check(player.LastSample!.Position < 1 && Equals(player.Skip.Content, "保留片头"), "暂停三秒以上不会消耗倒计时");
                Click(player.PlayButton);
                await Until(() => player.LastSample is { Paused: false, Position: >= 11.9 and < 14 }, "三秒倒计时后未跳过片头", 6500);
                Click(player.PlayButton);
                await Until(() => player.LastSample!.Paused, "自动跳过后暂停失败");
                await Seek(3);
                await Until(() => Equals(player.Skip.Content, "跳过片头"), "手动拖回仍在倒计时");
                Check(player.MarkedSegments.Count == 2, "同一队列沿用标记，手动回看不重复跳过");
                Click(player.Chapters);
                var menu = player.ActiveMenu!;
                ClickEntry(menu, "自定片头片尾");
                menu.IsOpen = false;
                await Until(() => player.SkipPanel?.Remove.IsEnabled == true, "章节菜单不能重新打开设置");
                Click(player.SkipPanel!.Remove);
                Check(!player.Skip.IsVisible && player.Volume.IsVisible && player.MarkedSegments.Count == 0 &&
                    player.TimelineMarks.Children.Count == 1 && Equals(player.Chapters.Content, "书签"), "清除后移除时间轴和手动入口");
            }
            finally { await Close(player); }
        }
        finally { temp.Delete(true); }
    }
}
