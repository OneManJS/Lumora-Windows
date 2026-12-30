using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace Lumora.Windows.Playback;

internal partial class PlayerView
{
    private readonly List<(Button Button, FrameworkElement Target)> _signalAnchors = [];
    private SignalGroup? _audioGroup;
    private Button? _currentAnchor;

    private void BuildSignalSections()
    {
        SignalSummary = new SignalOverview();
        SignalSummary.Adjust.Click += (_, _) => AdjustSignal();
        SignalSummary.Relief.Click += (_, _) => TryAdvice();
        StatsRows.Children.Add(SignalSummary);
        LinkSignal("概览", SignalSummary);
        var video = AddGroup("视频解码", "\uE714", "调整解码", OpenDecoderSettings,
            "画面", "标称帧率", "视频码率", "解码路径", "软解线程", "像素格式");
        LinkSignal("视频", video);
        if (_client != null) _stats.Add("播放版本", video.Add("播放版本"));
        AddGroup("色彩与画质", "\uE790", "画面设置", () => ShowOptions(PictureTab),
            "色域", "传递函数", "输出目标", "MaxCLL", "MaxFALL", "目标峰值", "映射曲线",
            "缩放画质", "去隔行", "去色带", "呈现偏好", "视频输出");
        _audioGroup = AddGroup("音频信号", "\uE767", "声音设置", () => ShowOptions(SoundTab),
            "编码", "声道", "音频码率", "采样率", "实际输出", "输出声道", "声音效果", "音画差值");
        LinkSignal("音频", _audioGroup);
        if (_client != null)
        {
            var network = AddGroup("网络与缓冲", "\uE701", "调整预读", OpenNetworkSettings,
                "读取方式", "读取速度", "已缓冲", "缓冲等待", "开播预读", "预读上限", "回看上限");
            LinkSignal("网络", network);
            AddGroup("缓存与续读", "\uEDA2", null, null, "前向数据", "内核缓存", "可回看", "分段暂存",
                "本次复用", "直放续读", "自动换链");
        }
        StatsPanel.ScrollChanged += (_, _) => TrackSignalSection();
        MarkSignalLink(_signalAnchors[0].Button);
    }

    private SignalGroup AddGroup(string name, string icon, string? label, Action? adjust, params string[] fields)
    {
        var group = new SignalGroup(name, icon, label, adjust == null ? null : () =>
        {
            if (!StatsPanel.IsVisible || ControlsLocked || _stopping || _switching || Engine == null) return;
            adjust();
        });
        foreach (var field in fields) _stats.Add(field, group.Add(field));
        StatsRows.Children.Add(group);
        return group;
    }

    private void LinkSignal(string label, FrameworkElement target)
    {
        var button = new Button
        {
            Style = (Style)FindResource("PlayerTool"), Content = label, Padding = new Thickness(6, 5, 6, 5),
            FontSize = 12, MinWidth = _client == null ? 48 : 42, Focusable = true, ToolTip = $"查看{label}"
        };
        AutomationProperties.SetName(button, $"查看{label}");
        _signalAnchors.Add((button, target));
        StatsLinks.Children.Add(button);
        button.Click += (_, _) =>
        {
            if (!StatsPanel.IsVisible || ControlsLocked || !target.IsVisible) return;
            double top = target == SignalSummary ? 0 : target.TranslatePoint(new Point(), StatsRows).Y;
            StatsPanel.ScrollToVerticalOffset(Math.Clamp(top, 0, StatsPanel.ScrollableHeight));
            MarkSignalLink(button);
        };
    }

    private void TrackSignalSection()
    {
        if (!StatsPanel.IsVisible || StatsPanel.ViewportHeight <= 0) return;
        var selected = _signalAnchors[0].Button;
        if (StatsPanel.VerticalOffset > 1)
        {
            // 末组可能比视口矮，滚到底时组标题不一定贴到上沿。
            if (StatsPanel.ScrollableHeight - StatsPanel.VerticalOffset <= 1)
                selected = _signalAnchors[^1].Button;
            else
                foreach (var (button, target) in _signalAnchors)
                    if (target.TranslatePoint(new Point(), StatsRows).Y <= StatsPanel.VerticalOffset + 6) selected = button;
        }
        MarkSignalLink(selected);
    }

    private void MarkSignalLink(Button selected)
    {
        if (_currentAnchor == selected) return;
        _currentAnchor = selected;
        foreach (var (button, _) in _signalAnchors)
        {
            bool current = button == selected;
            button.Background = current ? (Brush)FindResource("Selected") : Brushes.Transparent;
            button.Foreground = (Brush)FindResource(current ? "Accent" : "NavText");
            button.FontWeight = current ? FontWeights.SemiBold : FontWeights.Normal;
            AutomationProperties.SetItemStatus(button, current ? "当前查看" : "");
        }
    }
}
