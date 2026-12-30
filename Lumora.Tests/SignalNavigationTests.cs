using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Lumora.Windows.Playback;

internal static partial class Program
{
    private static IEnumerable<SignalField> SignalFields(PlayerView player) => VisualElements<SignalField>(player.StatsRows);
    private static TextBlock Reading(PlayerView player, string name) =>
        SignalFields(player).Single(field => field.Label == name).Value;
    private static Button SignalLink(PlayerView player, string name) =>
        player.StatsLinks.Children.OfType<Button>().Single(b => Equals(b.Content, name));
    private static bool IsReadingVisible(PlayerView player, string name)
    {
        var target = Reading(player, name);
        return target.IsVisible && target.ActualHeight > 0 &&
            target.TranslatePoint(new Point(), player.StatsPanel).Y >= -1 &&
            target.TranslatePoint(new Point(0, target.ActualHeight), player.StatsPanel).Y <= player.StatsPanel.ViewportHeight + 1;
    }

    private static void HeaderFits(PlayerView player, int count)
    {
        var buttons = player.StatsLinks.Children.OfType<Button>().ToArray();
        var start = player.StatsLinks.TranslatePoint(new Point(), player.PanelTitle).X;
        var close = ((DockPanel)player.PanelTitle.Parent).Children.OfType<Button>().Single();
        var end = player.StatsLinks.TranslatePoint(new Point(player.StatsLinks.ActualWidth, 0), close).X;
        Check(player.StatsLinks.IsVisible && buttons.Length == count &&
            buttons.All(b => b.IsVisible && b.Focusable && b.ActualWidth >= 40 && b.ActualHeight >= 25 &&
                AutomationProperties.GetName(b).StartsWith("查看")) &&
            start >= player.PanelTitle.ActualWidth && player.PanelTitle.ActualWidth > 70 && end <= 0,
            $"标题、收起按钮和 {count} 个播放信息入口可读且互不遮挡");
    }

    private static async Task CheckSignalNavigationAsync(PlayerView player, bool audio)
    {
        var host = Window.GetWindow(player)!;
        var scroll = player.StatsPanel;
        var initial = player.Engine;
        Button Link(string label) => SignalLink(player, label);
        bool Active(string label) => AutomationProperties.GetItemStatus(Link(label)) == "当前查看";
        HeaderFits(player, 3);
        Check(Active("概览") && player.StatsLinks.Children.OfType<Button>().All(b => !Equals(b.Content, "网络")),
            "本地播放信息优先展示概览，不显示网络入口");
        Click(Link("视频"));
        await Until(() => IsReadingVisible(player, "解码路径") && scroll.VerticalOffset > 0, "视频入口未定位到解码数据");
        Check(Active("视频") && IsReadingVisible(player, "软解线程"), "最小窗口一键查看解码、码率和软解参数");
        await CapturePlayer(player, "signal-video-small");
        scroll.ScrollToEnd();
        await Until(() => Active("音频") && scroll.VerticalOffset == scroll.ScrollableHeight, "手动滚动到末尾未标注音频");
        var fields = player.StatsRows.Children.OfType<SignalGroup>().ToList();
        var sound = fields[^1].Adjust!;
        Check(audio ? IsReadingVisible(player, "实际输出") :
            !Reading(player, "实际输出").IsVisible && VisualElements<TextBlock>(fields[^1]).Any(t => t.IsVisible && t.Text.Contains("音轨")),
            "自动收起无音轨时的空读数，保留音频状态说明");
        await CapturePlayer(player, "signal-sound-small");
        Click(Link("概览"));
        await Until(() => Active("概览") && scroll.VerticalOffset == 0, "未回到概览");
        Click(Link("音频"));
        await Until(() => scroll.VerticalOffset > 0 && Active("音频"), "音频入口未定位");
        Click(sound);
        Check(!player.StatsLinks.IsVisible && player.OptionsPanel.IsVisible && player.SoundTab.IsVisible,
            "声音设置可直达，切换面板后收起信息导航");
        Click(fields[0].Adjust!);
        Check(player.Engine == initial && !player.StatsPanel.IsVisible && player.OptionsPanel.IsVisible,
            "隐藏的调节按钮不能跳回播放信息或重建会话");
        Click(player.InfoButton);
        await Until(() => player.StatsPanel.IsVisible && scroll.VerticalOffset == 0 && Active("概览"), "重新打开未回到概览");
        host.Width = 1180;
        host.Height = 760;
        await Task.Delay(100);
        Click(Link("视频"));
        await Until(() => IsReadingVisible(player, "软解线程") && scroll.VerticalOffset > 0, "放大后视频入口无法使用");
        await CapturePlayer(player, "signal-video");
        Click(Link("音频"));
        await Until(() => Active("音频") && scroll.VerticalOffset == scroll.ScrollableHeight, "放大后未显示音频");
        await CapturePlayer(player, "signal-sound");
        Check(player.Engine == initial && player.StatsRows.Children.OfType<SignalGroup>().Count() == 3 &&
            SignalFields(player).GroupBy(f => f.Label).All(group => group.Count() == 1),
            "反复查看不重复生成字段，不改变播放会话");
    }

    private static async Task CheckMediaLinksAsync(PlayerView player)
    {
        var scroll = player.StatsPanel;
        var initial = player.Engine;
        await Until(() => scroll.ViewportHeight > 0 && player.StatsLinks.ActualWidth > 0, "媒体库信息未展开");
        HeaderFits(player, 4);
        Click(SignalLink(player, "音频"));
        await Until(() => IsReadingVisible(player, "实际输出") && IsReadingVisible(player, "编码"),
            "媒体库信息页没有定位音频信号");
        Check(Reading(player, "编码").Text != "—", "媒体库实播读到音频编码和输出");
        await CapturePlayer(player, "signal-audio-media");
        Click(SignalLink(player, "网络"));
        await Until(() => IsReadingVisible(player, "预读上限") && IsReadingVisible(player, "已缓冲"), "网络入口没有定位预读上限");
        var network = player.StatsRows.Children.OfType<SignalGroup>().Single(g =>
            VisualElements<SignalField>(g).Any(field => field.Label == "已缓冲"));
        Click(network.Adjust!);
        await Until(() => player.OptionsPanel.IsVisible && player.OptionScroll.VerticalOffset > 0, "网络入口没打开预读设置");
        Check(!player.StatsLinks.IsVisible && player.Engine == initial && player.Network == NetworkMode.Economy,
            "信息页直达网络设置，原预读参数和播放会话不变");
        Click(player.InfoButton);
        await Until(() => scroll.IsVisible && scroll.VerticalOffset == 0, "信息页没有回到概览");
        Click(SignalLink(player, "网络"));
        await Until(() => IsReadingVisible(player, "已缓冲"), "再次定位到网络信息失败");
    }
}
