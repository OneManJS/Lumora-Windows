using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Lumora.Windows.Playback;
using Lumora.Windows.Server;

namespace Lumora.Windows;

public partial class MainWindow
{
    private void ShowHintKinds(int revision, string term)
    {
        HintScroll.ScrollToHome();
        HintMoreLabel.Text = $"查看「{term}」的全部结果";
        foreach (var kind in Enum.GetValues<SearchKind>())
        {
            bool active = kind == CurrentScope;
            var name = LabelFor(kind);
            var option = new Button
            {
                Content = name, Tag = kind, FontSize = 13, Height = 32, Padding = new Thickness(5, 0, 5, 0),
                Margin = new Thickness(1, 0, 1, 0), FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = (Brush)FindResource(active ? "OnAccent" : "NavText"),
                Background = active ? (Brush)FindResource("ActionFill") : Brushes.Transparent,
                ToolTip = kind == SearchKind.General ? "综合搜索电影、剧集和视频" : $"只搜{name}"
            };
            AutomationProperties.SetName(option, (active ? "当前范围，" : "改为搜索") + name);
            option.Click += async (_, _) =>
            {
                if (revision != _hintRevision || !option.IsVisible) return;
                await SetSearchKindAsync(kind);
            };
            HintKinds.Children.Add(option);
        }
    }

    // 卡片只使用建议响应里的元数据。缺少封面时显示类型图标，不再为每条结果请求详情。
    internal (Button Entry, Image Cover) MakeHint(MediaItem item, int revision)
    {
        bool resume = item.Type != "Series" && item.ResumeTicks > 0;
        string action = item.Type == "Series" ? "直接播放剧集" : resume ? "继续播放" : "立即播放";
        var row = new DockPanel();
        var play = new Button
        {
            Style = (Style)FindResource("RoundButton"), Width = 36, Height = 36,
            Content = "\uE768", FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 14,
            Padding = new Thickness(2, 0, 0, 0), Margin = new Thickness(10, 0, 0, 0),
            Background = (Brush)FindResource("ActionFill"), Foreground = (Brush)FindResource("OnAccent"),
            ToolTip = action + "（Ctrl+Enter）"
        };
        AutomationProperties.SetName(play, $"{action}，{item.Name}");
        play.Click += async (_, args) =>
        {
            args.Handled = true;
            if (revision == _hintRevision && play.IsVisible) await OpenHintAsync(item, true);
        };
        DockPanel.SetDock(play, Dock.Right);
        row.Children.Add(play);

        bool wide = item.Type == "Episode";
        int w = wide ? 84 : 38, h = wide ? 48 : 54;
        var frame = new Grid
        {
            Width = w, Height = h, Clip = new RectangleGeometry(new Rect(0, 0, w, h), 6, 6),
            Margin = new Thickness(0, 0, 12, 0), Background = (Brush)FindResource("Line")
        };
        frame.Children.Add(new TextBlock
        {
            Text = item.Type == "Series" ? "\uE7F4" : "\uE8B2",
            FontSize = 18, FontFamily = new FontFamily("Segoe MDL2 Assets"), Foreground = (Brush)FindResource("Quiet"),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        });
        var image = new Image { Width = w, Height = h, Stretch = Stretch.UniformToFill };
        frame.Children.Add(image);
        if (resume && item.Progress > 0)
        {
            var rail = new Border { Background = new SolidColorBrush(Color.FromArgb(140, 0, 0, 0)), Height = 4,
                VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 2) };
            rail.Child = new Border { Background = (Brush)FindResource("ActionFill"),
                Width = Math.Clamp(w * item.Progress, 3, w), HorizontalAlignment = HorizontalAlignment.Left };
            frame.Children.Add(rail);
        }
        row.Children.Add(frame);

        var copy = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var top = new DockPanel();
        string badge = resume ? $"续播 {PlayerView.Clock(TimeSpan.FromTicks(item.ResumeTicks).TotalSeconds)}" :
            item.UserData?.Played == true ? "✓ 已看" : item.CommunityRating is > 0 and <= 10 ?
            $"★ {item.CommunityRating:0.0}" : "";
        if (badge.Length > 0)
        {
            var status = new TextBlock
            {
                Text = badge, Foreground = (Brush)FindResource("Gold"), FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0)
            };
            DockPanel.SetDock(status, Dock.Right);
            top.Children.Add(status);
        }
        top.Children.Add(new TextBlock { Text = item.Name, FontSize = 15, FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap });
        copy.Children.Add(top);
        copy.Children.Add(new TextBlock
        {
            Text = item.Metadata, Foreground = (Brush)FindResource("Quiet"), FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 4, 0, 0)
        });
        row.Children.Add(copy);
        var entry = new Button
        {
            Content = row, Tag = item, Background = Brushes.Transparent, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(9, 5, 10, 5), Margin = new Thickness(0, 1, 0, 1), Height = 66,
            ToolTip = $"{item.Name}\n{item.Metadata}"
        };
        AutomationProperties.SetName(entry, $"{item.Name}，{item.Metadata} {badge}");
        entry.Click += async (_, args) =>
        {
            if (revision == _hintRevision && entry.IsVisible && args.OriginalSource == entry) await OpenHintAsync(item);
        };
        return (entry, image);
    }
}
