using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Lumora.Windows.Playback;

internal partial class PlayerView
{
    private void EditPosition(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        EditTime();
    }

    private void TimeOptions()
    {
        Section("跳转到时间", "输入秒数、分:秒或时:分:秒，支持毫秒。");
        var line = new DockPanel { Margin = new Thickness(2, 0, 2, 5) };
        var entry = _timeEntry = new TextBox
        {
            Text = PreciseClock(Math.Max(0, PlaybackPosition)), MaxLength = 18,
            Padding = new Thickness(12, 8, 6, 8), VerticalContentAlignment = VerticalAlignment.Center,
            FontSize = 15, FontFamily = new FontFamily("Consolas"), Margin = new Thickness(0, 0, 5, 0)
        };
        AutomationProperties.SetName(entry, "跳转到时间");
        var warning = new TextBlock
        {
            Foreground = Brushes.LightPink, Visibility = Visibility.Collapsed, FontSize = 13,
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 3, 4, 2)
        };
        void Jump()
        {
            if (!CanEditTime || _selectedTab != KeysTab || !entry.IsVisible) return;
            if (ParseTime(entry.Text, Timeline.Maximum) is not double target)
            {
                warning.Text = $"请输入早于 {PreciseClock(Timeline.Maximum)} 的有效时间。";
                warning.Visibility = Visibility.Visible;
                return;
            }
            warning.Visibility = Visibility.Collapsed;
            Seek(target);
            if (_seekTarget is double reached && reached < target - .001)
                ShowAction($"保留片尾出画时间，定位到 {PreciseClock(reached)}");
            Focus();
        }
        var jump = DrawerAction("跳转", Jump);
        jump.Width = 67;
        jump.Style = (Style)FindResource("Primary");
        jump.ClearValue(BackgroundProperty);
        jump.Height = 44;
        jump.Margin = new Thickness(2, 0, 2, 0);
        DockPanel.SetDock(jump, Dock.Right);
        line.Children.Add(jump);
        line.Children.Add(entry);
        entry.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            if (!e.IsRepeat) Jump();
        };
        entry.TextChanged += (_, _) => warning.Visibility = Visibility.Collapsed;
        OptionRows.Children.Add(line);
        OptionRows.Children.Add(warning);
        var position = new TextBlock
        {
            FontSize = 13, Margin = new Thickness(2, 4, 0, 6), Foreground = (Brush)FindResource("Accent")
        };
        OptionRows.Children.Add(position);
        if (Room != null)
        {
            line.IsEnabled = !RoomLocked;
            position.Text = RoomLocked ? "进度由房主控制" : "一起看时暂停逐帧与片段循环";
            return;
        }
        Choices(("上一帧", () => false, () => FrameStep(false)), ("下一帧", () => false, () => FrameStep(true)));
        var step = (Panel)OptionRows.Children[^1];
        Section("片段循环", "依次设置起点、终点。跳出选区会取消循环。");
        var range = new TextBlock
        {
            FontSize = 15, Margin = new Thickness(2, 0, 0, 10), Foreground = (Brush)FindResource("Accent"),
            FontWeight = FontWeights.SemiBold
        };
        OptionRows.Children.Add(range);
        Choices(("A 起点", () => _loopA != null, () => MarkLoop(false)),
            ("B 终点", () => Looping, () => MarkLoop(true)),
            ("取消循环", () => false, () => ClearLoop(true)));
        var loop = (Panel)OptionRows.Children[^1];
        _optionBindings.Add(() =>
        {
            line.IsEnabled = CanEditTime;
            step.IsEnabled = CanEditTime && Engine!.Number("width") > 0;
            loop.IsEnabled = CanEditTime;
            loop.Children[1].IsEnabled = loop.Children[2].IsEnabled = _loopA != null;
            position.Text = Timeline.IsEnabled ? $"当前   {PreciseClock(PlaybackPosition)}    /    {Clock(Timeline.Maximum)}" :
                "当前片源不可定位";
            string Point(double? time) => time is double t ? PreciseClock(t) : "—";
            range.Text = $"A   {Point(_loopA)}     ·     B   {Point(_loopB)}";
        });
    }
}
