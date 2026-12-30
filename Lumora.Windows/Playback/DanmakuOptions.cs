using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Lumora.Windows.Playback;

internal partial class PlayerView
{
    private string CommentStatus
    {
        get
        {
            if (_commentLoad != null) return "正在整理弹幕…";
            if (CommentError != null) return CommentError + (_comments == null ? "" : "\n保留了上次载入的弹幕。");
            if (_comments == null) return "可直接拖入本地 XML 弹幕";
            return $"{(CommentsVisible ? "显示中" : "已隐藏")}   ·   已选 {CommentCount:N0} / {_comments.Comments.Length:N0} 条" +
                (_comments.Skipped > 0 ? $"\n忽略 {_comments.Skipped:N0} 条重复或无效内容" : "");
        }
    }

    private void DanmakuOptions()
    {
        var name = new TextBlock
        {
            FontSize = 13, Margin = new Thickness(2, 10, 1, 6), Foreground = (Brush)FindResource("Quiet"),
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        OptionRows.Children.Add(name);
        Choices(("载入 XML", () => false, PickComments),
            ("显示弹幕", () => CommentsVisible, ToggleComments), ("移除", () => false, RemoveComments));
        var actions = (Panel)OptionRows.Children[^1];
        _optionBindings.Add(() =>
        {
            name.Text = _comments?.Name ?? "仅本机可见，切集或换版本后清空";
            name.ToolTip = name.Text;
            actions.Children[1].IsEnabled = _comments != null;
            ((Button)actions.Children[1]).Content = CommentsVisible ? "隐藏弹幕" : "显示弹幕";
            actions.Children[2].IsEnabled = _comments != null || _commentLoad != null || CommentError != null;
        });

        void Options(string title, (string Name, int Value)[] values, Func<int> current, Action<int> set)
        {
            Section(title);
            Choices(values.Select(option => (option.Name, (Func<bool>)(() => current() == option.Value),
                (Action)(() => set(option.Value)))).ToArray());
            var row = (Panel)OptionRows.Children[^1];
            _optionBindings.Add(() => row.IsEnabled = _commentLoad == null);
        }
        Options("密度", [("稀疏", 3), ("标准", 5), ("密集", 8)], () => _commentStyle.Lines,
            n => ChangeComments(_commentStyle with { Lines = n }));
        Options("滚动速度", [("0.75×", 12), ("1×", 9), ("1.5×", 6)], () => _commentStyle.Travel,
            n => ChangeComments(_commentStyle with { Travel = n }));
        Options("不透明度", [("50%", 50), ("80%", 80), ("100%", 100)], () => _commentStyle.Opacity,
            n => ChangeComments(_commentStyle with { Opacity = n }));

        Section("时间同步", "每次调整 0.5 秒，点击中间的数值重置。");
        var offset = new UniformGrid { Rows = 1 };
        void Shift(double amount)
        {
            _commentDelay = amount == 0 ? 0 : Math.Clamp(_commentDelay + amount, -30, 30);
            _overlayPosition = -1;
        }
        var reset = DrawerAction("重置", () => Shift(0));
        reset.Foreground = (Brush)FindResource("Accent");
        offset.Children.Add(DrawerAction("提前", () => Shift(-.5)));
        offset.Children.Add(reset);
        offset.Children.Add(DrawerAction("延后", () => Shift(.5)));
        OptionRows.Children.Add(offset);
        _optionBindings.Add(() =>
        {
            offset.IsEnabled = _comments != null;
            reset.Content = $"{_commentDelay:+0.0;-0.0;0.0} 秒";
        });

        Section("屏蔽关键词", "用逗号分隔，清空后点应用即可恢复。");
        var keywords = new TextBox
        {
            Text = _commentStyle.Filter, MaxLength = 128, Padding = new Thickness(9, 6, 9, 6),
            Margin = new Thickness(2, 3, 4, 3), VerticalContentAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetName(keywords, "弹幕屏蔽关键词");
        void Filter()
        {
            if (_commentLoad != null || !keywords.IsVisible) return;
            ChangeComments(_commentStyle with { Filter = keywords.Text.Trim() });
            Focus();
        }
        keywords.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || e.IsRepeat) return;
            e.Handled = true;
            Filter();
        };
        var apply = DrawerAction("应用", Filter);
        apply.Width = 68;
        DockPanel.SetDock(apply, Dock.Right);
        var line = new DockPanel();
        line.Children.Add(apply);
        line.Children.Add(keywords);
        OptionRows.Children.Add(line);
        _optionBindings.Add(() => apply.IsEnabled = _commentLoad == null);
        Section("文件说明", "支持含 d 节点和 p 时间参数的 XML 文件，限 8 MiB、5 万条。按 D 显示或隐藏，Shift+D 打开弹幕设置。设置仅在当前播放器有效。");
    }
}
