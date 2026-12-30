using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Lumora.Windows.Playback;
using Lumora.Windows.Server;

namespace Lumora.Windows;

internal sealed partial class SettingsPane
{
    internal readonly Button Cache = new();
    internal readonly Button Purge = new() { Content = "清理缓存", MinWidth = 106 };
    internal readonly CheckBox DiskImages = new();
    internal readonly TextBlock Space = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap };
    internal Button StartupChoice { get; private set; } = null!;
    internal Button VideoChoice { get; private set; } = null!;
    private Func<Task>? _refreshCache;

    private void CachePage(LibraryClient client)
    {
        var page = AddPage(Cache, "缓存", "缓存与预读", "拖动进度或重播时，优先复用已验证的视频片段。");
        var overview = new StackPanel();
        var top = new DockPanel();
        SetDock(Purge, Dock.Right);
        Purge.VerticalAlignment = VerticalAlignment.Center;
        Purge.Background = Ink("Raised");
        Purge.BorderBrush = Ink("Line");
        top.Children.Add(Purge);
        var total = new TextBlock { FontSize = 24, FontWeight = FontWeights.SemiBold };
        var caption = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
        var status = Caption("");
        status.Margin = new Thickness(0, 3, 0, 0);
        caption.Children.Add(total);
        caption.Children.Add(status);
        top.Children.Add(caption);
        overview.Children.Add(top);

        // 色带表示已占用空间的构成。两类缓存上限独立，不能合并成一个可用配额。
        var meter = new Grid { Height = 6, Margin = new Thickness(0, 12, 0, 8), Visibility = Visibility.Hidden };
        var imagePart = new ColumnDefinition();
        var videoPart = new ColumnDefinition();
        meter.ColumnDefinitions.Add(imagePart);
        meter.ColumnDefinitions.Add(videoPart);
        var videoColor = new SolidColorBrush(Color.FromRgb(166, 158, 247));
        var still = new Border { Background = Ink("Accent"), CornerRadius = new CornerRadius(3) };
        var clip = new Border { Background = videoColor, CornerRadius = new CornerRadius(3) };
        Grid.SetColumn(clip, 1);
        meter.Children.Add(still);
        meter.Children.Add(clip);
        overview.Children.Add(meter);
        var legend = new WrapPanel { Visibility = Visibility.Hidden };
        var imageSpace = new TextBlock { FontSize = 13 };
        void AddLabel(Brush color, TextBlock label)
        {
            var pair = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 24, 0) };
            pair.Children.Add(new Border { Width = 8, Height = 8, CornerRadius = new CornerRadius(4), Background = color,
                Margin = new Thickness(0, 0, 7, 0) });
            pair.Children.Add(label);
            legend.Children.Add(pair);
        }
        AddLabel(still.Background, imageSpace);
        AddLabel(videoColor, Space);
        overview.Children.Add(legend);
        page.Children.Add(new Border
        {
            Background = new LinearGradientBrush(Color.FromRgb(48, 36, 36), Color.FromRgb(27, 30, 44), 18),
            BorderBrush = new SolidColorBrush(Color.FromArgb(23, 255, 235, 215)), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(15), Padding = new Thickness(20, 13, 20, 13),
            Margin = new Thickness(0, 0, 0, 12), Child = overview
        });
        RegisterSetting(Cache, top, Cache, "清理缓存", "查看本机图片、视频分段占用的空间。", "\uE74D");
        _refreshCache = () => MeasureAsync(false);
        Purge.Click += async (_, _) => await MeasureAsync(true);

        async Task MeasureAsync(bool clear)
        {
            if (!Purge.IsEnabled) return;
            Purge.IsEnabled = false;
            total.Text = clear ? "正在清理…" : "正在统计…";
            status.Text = "当前服务器和账号的本机缓存";
            try
            {
                if (clear)
                {
                    client.Videos.Clear();
                    await client.Images.ClearAsync();
                }
                var images = await client.Images.SizeAsync();
                var video = client.Videos.Size;
                total.Text = Amount(images + video);
                if (clear) status.Text = "已清理，播放和观看进度不受影响。";
                meter.Visibility = images + video > 0 ? Visibility.Visible : Visibility.Hidden;
                imagePart.Width = new GridLength(images, GridUnitType.Star);
                videoPart.Width = new GridLength(video, GridUnitType.Star);
                still.Margin = new Thickness(0, 0, video > 0 ? 2 : 0, 0);
                legend.Visibility = Visibility.Visible;
                imageSpace.Text = $"图片  {Amount(images)}";
                Space.Text = $"视频  {Amount(video)}";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                total.Text = "暂时无法访问缓存目录";
                status.Text = "请检查磁盘空间和读写权限。";
                meter.Visibility = legend.Visibility = Visibility.Hidden;
                Space.Text = "";
            }
            finally { Purge.IsEnabled = true; }
        }

        var disk = Group(page);
        DiskImages.Style = (Style)FindResource("Switch");
        DiskImages.IsChecked = _edit.CacheImages;
        DiskImages.Checked += (_, _) => _edit = _edit with { CacheImages = true };
        DiskImages.Unchecked += (_, _) => _edit = _edit with { CacheImages = false };
        Row(disk, "保存封面和背景图", "本机加密保存，最多 256 MiB，退出账号时清理", DiskImages, "\uE91B");
        VideoChoice = Choice(disk, "视频分段暂存", "仅本次登录可复用，关闭客户端时清理，不保存签名地址",
            VideoCache.Sizes, n => n switch { 0 => "关闭", 1024 => "1 GiB", _ => "256 MiB" },
            _edit.VideoMiB, value => _edit = _edit with { VideoMiB = value }, "\uE8B2");

        var network = Group(page);
        StartupChoice = Choice(network, "开播预缓冲", "额外等待不超过 5 秒，可跳过。本地播放和一起看直接开播。",
            Enum.GetValues<PrebufferMode>(), NetworkBuffer.PrebufferName, _edit.Prebuffer,
            mode => _edit = _edit with { Prebuffer = mode }, "\uE916");
        Choice(network, "播放中预读", "提高内存上限可缓解网络波动，也会提前消耗更多流量。",
            new[] { NetworkMode.Economy, NetworkMode.Balanced, NetworkMode.Large },
            mode => $"{NetworkBuffer.Name(mode)} · {NetworkBuffer.For(mode).ForwardMiB} MiB",
            _edit.Network, mode => _edit = _edit with { Network = mode }, "\uE774");
        Tip(page, "网盘每次按需取链。无法确认文件版本或服务端禁止缓存时，仅在内存预读。播放时按 I 查看实时用量。");
    }

    private static string Amount(long bytes) => bytes >= 1048576 ? $"{bytes / 1048576d:0.0} MiB" :
        bytes > 0 ? $"{Math.Max(1, bytes / 1024)} KiB" : "0 B";
}
