using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Lumora.Windows.Playback;
using Lumora.Windows.Server;

namespace Lumora.Windows;

internal sealed partial class PosterCard
{
    private ImageBrush? _resultArt;
    private TextBlock? _remaining;

    internal static string? EpisodeNumber(MediaItem item)
    {
        string? number = item.IndexNumber is int index ? $"第 {index} 集" : null;
        if (item.ParentIndexNumber is int season) number = $"第 {season} 季  {number}".TrimEnd();
        return number;
    }

    private static string EpisodeLabel(MediaItem item) => string.Join("   ·   ",
        new[] { item.SeriesName, EpisodeNumber(item) }.Where(s => !string.IsNullOrWhiteSpace(s)));

    // 只命中一集时给剧照和简介留出整行。复用列表的操作、已下载的封面和当前观看进度。
    private void BuildSingleEpisode(Button play, Button menu)
    {
        RenderOptions.SetBitmapScalingMode(Image, BitmapScalingMode.HighQuality);
        var body = new Grid();
        Content = body;
        body.Children.Add(new Border
        {
            Background = (Brush)FindResource("Panel"), CornerRadius = new CornerRadius(16),
            BorderBrush = new SolidColorBrush(Color.FromArgb(22, 255, 255, 255)), BorderThickness = new Thickness(1)
        });
        _resultArt = new ImageBrush(Image.Source) { Stretch = Stretch.UniformToFill, Opacity = .26 };
        body.Children.Add(new Border
        {
            Background = _resultArt, IsHitTestVisible = false, CornerRadius = new CornerRadius(16),
            OpacityMask = new LinearGradientBrush(Colors.White, Colors.Transparent, 0)
        });

        var row = new DockPanel { Margin = new Thickness(14, 14, 24, 14) };
        body.Children.Add(row);
        row.Children.Add(_cover);
        var info = new StackPanel { Margin = new Thickness(23, 3, 0, 3), VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(info);
        var meta = new DockPanel();
        info.Children.Add(meta);
        if (Item.CommunityRating is > 0)
        {
            var score = new TextBlock
            {
                Text = $"★ {Item.CommunityRating:0.0}", Foreground = (Brush)FindResource("Gold"),
                FontSize = 14, Margin = new Thickness(9, 0, 0, 0), FontWeight = FontWeights.SemiBold
            };
            DockPanel.SetDock(score, Dock.Right);
            meta.Children.Add(score);
        }
        string label = EpisodeLabel(Item);
        meta.Children.Add(new TextBlock
        {
            Text = label, ToolTip = label, Foreground = (Brush)FindResource("Accent"), FontSize = 14,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        info.Children.Add(new TextBlock
        {
            Text = Item.Name, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 5, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 24
        });
        if (!string.IsNullOrWhiteSpace(Item.Overview))
            info.Children.Add(new TextBlock
            {
                Text = Item.Overview, Foreground = (Brush)FindResource("NavText"), Margin = new Thickness(0, 7, 0, 0),
                TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis,
                FontSize = 14, LineHeight = 22, MaxHeight = 44
            });
        var actions = new DockPanel { Margin = new Thickness(0, 15, 0, 0) };
        info.Children.Add(actions);
        play.Background = (Brush)FindResource("ActionFill");
        play.Foreground = (Brush)FindResource("OnAccent");
        menu.Margin = new Thickness(9, 0, 12, 0);
        menu.VerticalAlignment = VerticalAlignment.Center;
        actions.Children.Add(play);
        actions.Children.Add(menu);
        _remaining = new TextBlock
        {
            Foreground = (Brush)FindResource("Quiet"), FontSize = 13, VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        UpdateRemaining();
        actions.Children.Add(_remaining);
    }

    private void UpdateRemaining()
    {
        if (_remaining == null) return;
        var at = Item.ResumeTicks;
        _remaining.Text = at > 0 && Item.RunTimeTicks is long total && total > at
            ? $"剩余 {PlayerView.Clock(TimeSpan.FromTicks(total - at).TotalSeconds)}"
            : at > 0 ? $"已看至 {PlayerView.Clock(TimeSpan.FromTicks(at).TotalSeconds)}" :
              Item.ProductionYear is > 0 ? $"{Item.ProductionYear} 年" : "";
    }
}
