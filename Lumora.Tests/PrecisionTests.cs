using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Lumora.Windows.Playback;

internal static partial class Program
{
    private static async Task CheckPrecisionAsync(PlayerView player)
    {
        Check(PlayerView.ParseTime("83.125", 100) == 83.125 && PlayerView.ParseTime("1：23.125", 100) == 83.125 &&
            PlayerView.ParseTime("2:03:45", 7500) == 7425 && PlayerView.ParseTime("00", 1) == 0 &&
            PlayerView.PreciseClock(3599.99999) == "1:00:00.000", "秒、分秒、时分秒与毫秒格式兼容中文冒号和跨小时进位");
        Check(new[] { "-1", "", "NaN", "+23", "1e1", "1:60", "0:61:10", "3::5", ".1", "3.", "1:2:3:4",
            "2.3:4", "200", "1.2345", "abc", " 1: 6" }.All(text => PlayerView.ParseTime(text, 200) == null),
            "拒绝溢出、空段、负数、指数和到达片长的输入");
        var engine = player.Engine!;
        Click(player.PlayButton);
        await Until(() => player.LastSample?.Paused == true, "精确定位前暂停失败");
        var pos = player.LastSample!.Position;
        Check(SendKey(player, Key.G) && player.OptionsPanel.IsVisible, "按 G 打开操作面板");
        var line = player.OptionRows.Children.OfType<DockPanel>().First();
        var box = line.Children.OfType<TextBox>().Single();
        var jump = line.Children.OfType<Button>().Single();
        var fn = player.OptionRows.Children.OfType<Panel>().SelectMany(p => p.Children.OfType<Button>()).ToArray();
        Button Action(string label) => fn.Single(b => Equals(b.Tag, label));
        await Until(() => box.IsVisible && jump.IsEnabled, "输入框不可用");
        await Until(() => box.SelectionLength == box.Text.Length, "定位输入框没有选中当前时间");
        Check(box.Text.Length > 0 && jump.Background != box.Background && jump.ActualHeight >= 40, "定位框预选时间，按钮拥有独立强调背景");
        box.Text = "01:05";
        Click(jump);
        await Task.Delay(300);
        Check(player.LastSample.Position == pos && player.OptionRows.Children.OfType<TextBlock>()
            .Any(t => t.IsVisible && t.Text.Contains("有效时间")), "非法时间保留原进度并在输入框下提示");
        box.Text = "0:12.250";
        SendKey(box, Key.Enter);
        await Until(() => player.LastSample is { Paused: true, Position: > 12.24 and < 12.30 }, "回车定位失败");
        Check(!SendKey(box, Key.A) && !SendKey(box, Key.Space), "在编辑时间时快捷键不改变播放");
        pos = player.LastSample.Position;
        SendKey(player, Key.OemPeriod);
        await Until(() => player.LastSample is { Paused: true } s && s.Position > pos + .02, "下一帧无效");
        var next = player.LastSample.Position;
        SendKey(player, Key.OemComma);
        await Until(() => player.LastSample is { Paused: true } s && s.Position < next - .02, "上一帧无效");
        Console.WriteLine($"逐帧 · {pos:F6} → {next:F6} → {player.LastSample.Position:F6}");
        Check(Math.Abs(next - pos - 1.0 / 24) < .003 && Math.Abs(player.LastSample.Position - pos) < .003,
            "24 帧片源前进一步再回退，时间戳回到原帧且保持暂停");
        SendKey(player, Key.B);
        Check(engine.Get("ab-loop-b") == "no", "先按 B 不循环");
        Click(Action("A 起点"));
        SendKey(player, Key.B);
        Check(engine.Get("ab-loop-b") == "no", "相同或过近的起终点无效");
        box.Text = "13.750";
        Click(jump);
        await Until(() => player.LastSample.Position is > 13.74 and < 13.80, "终点前定位失败");
        await Task.Delay(300);
        Click(Action("B 终点"));
        await Until(() => player.LastSample.Position is > 12.24 and < 12.30 &&
            Math.Abs(engine.Number("ab-loop-b") - 13.75) < .03, "设 B 未回到 A");
        Check(player.LastSample.Paused && player.TimelineMarks.Children.Count >= 4, "暂停设点回到 A，进度栏显示循环选区");
        await Task.Delay(450);
        await CapturePlayer(player, "precision");
        Click(player.PlayButton);
        await Until(() => !player.LastSample.Paused, "循环无法继续播放");
        SendKey(player, Key.L);
        var last = player.LastSample.Position;
        int rounds = 0;
        var until = Environment.TickCount64 + 5500;
        double min = last, max = last;
        while (rounds < 4 && Environment.TickCount64 < until)
        {
            await Task.Delay(30);
            double current = player.LastSample.Position;
            min = Math.Min(min, current);
            max = Math.Max(max, current);
            if (current < last - .6) rounds++;
            last = current;
        }
        SendKey(player, Key.L, true);
        Console.WriteLine($"循环 · {rounds} 次，采样区间 {min:F3} 至 {max:F3}");
        Check(rounds == 4 && min >= 12.2 && max <= 13.81 && player.Error == null, "2.5 倍连续循环四轮，实际位置未越界");
        SendKey(player, Key.C);
        await Until(() => engine.Get("ab-loop-a") == "no" && player.LastSample.Position > 13.9,
            "取消循环后仍未离开原片段");
        Click(player.PlayButton);
        await Until(() => player.LastSample.Paused, "暂停失败");
        SendKey(player, Key.A);
        player.Seek(24);
        await Until(() => player.LastSample.Position is > 23.95 and < 24.1, "再定位失败");
        SendKey(player, Key.B);
        await Until(() => player.LastSample.Position < 20 && engine.Get("ab-loop-b") != "no", "第二次设点失败");
        player.Seek(34.5);
        await Until(() => player.LastSample.Position is > 34.48 and < 34.6 && engine.Get("ab-loop-b") == "no",
            "主动跳出循环后仍受限");
        Check(engine.Get("ab-loop-a") == "no" && player.LastSample.Paused, "跳出选区清除两个边界且保持原暂停状态");
        SendKey(player, Key.Escape);
        Check(!player.SidePanel.IsVisible && !player.IsStopping, "收起面板不关闭播放器");
    }
}
