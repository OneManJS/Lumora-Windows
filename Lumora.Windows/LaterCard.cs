using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Lumora.Windows.Playback;

namespace Lumora.Windows;

internal sealed partial class PosterCard
{
    private const double LaterArtWidth = 192, LaterArtHeight = 108;
    private StackPanel? _laterActions;
    internal TextBlock? LaterMetadata { get; private set; }
    internal TextBlock? LaterTime { get; private set; }
    internal double LaterImageWidth => Item.Type == "Episode" ? LaterArtWidth : 73;

    // 清单用相同大小的画框。单集保留横向剧照，电影保留竖版海报，补边复用同一张图片。
    private void BuildLaterRow(Button play, Button menu, TextBlock order, StackPanel tools)
    {
        var row = new DockPanel { Margin = new Thickness(0, 4, 10, 4) };
        Content = row;
        row.Children.Add(order);
        var art = new Grid { Width = LaterArtWidth, Height = LaterArtHeight, ClipToBounds = true };
        if (Item.Type != "Episode")
        {
            _resultArt = new ImageBrush(Image.Source) { Stretch = Stretch.UniformToFill, Opacity = .24 };
            art.Children.Add(new Border { Background = _resultArt, CornerRadius = new CornerRadius(10) });
        }
        _cover.Width = LaterImageWidth;
        art.Children.Add(_cover);
        row.Children.Add(art);

        _laterActions = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0)
        };
        DockPanel.SetDock(_laterActions, Dock.Right);
        row.Children.Add(_laterActions);
        play.HorizontalAlignment = HorizontalAlignment.Center;
        _laterActions.Children.Add(play);
        var others = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        menu.Margin = new Thickness(6, 0, 0, 0);
        others.Children.Add(tools);
        others.Children.Add(menu);
        _laterActions.Children.Add(others);
        ResizeLater();

        var labels = new StackPanel { Margin = new Thickness(21, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(labels);
        var episode = Item.Type == "Episode";
        string? genres = Item.Genres is { Length: > 0 } ? string.Join(" / ", Item.Genres.Take(2)) : null;
        var parts = episode ? new[] { EpisodeNumber(Item), Item.SeriesName } : new[] { Item.Caption, genres };
        string caption = string.Join("   ·   ", parts.Where(s => !string.IsNullOrWhiteSpace(s)));
        LaterMetadata = new TextBlock
        {
            Text = caption, ToolTip = caption, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = (Brush)FindResource(episode ? "Accent" : "NavText")
        };
        if (caption.Length > 0) labels.Children.Add(LaterMetadata);
        labels.Children.Add(new TextBlock
        {
            Text = Item.Name, ToolTip = Item.Name, FontSize = 19, FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 4, 0, 7), TextTrimming = TextTrimming.CharacterEllipsis
        });
        LaterTime = new TextBlock { FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis };
        labels.Children.Add(LaterTime);
        UpdateLaterTime();
    }

    private void ResizeLater()
    {
        if (_laterActions == null || QuickPlay == null) return;
        bool narrow = Width < 784;
        _laterActions.Orientation = narrow ? Orientation.Vertical : Orientation.Horizontal;
        QuickPlay.Margin = narrow ? new Thickness(0, 0, 0, 8) : new Thickness(0, 0, 17, 0);
    }

    private void UpdateLaterTime()
    {
        if (LaterTime == null) return;
        static string Clock(long ticks) => PlayerView.Clock(Math.Ceiling(TimeSpan.FromTicks(ticks).TotalSeconds));
        long position = Item.ResumeTicks;
        long total = Item.RunTimeTicks.GetValueOrDefault();
        LaterTime.Foreground = (Brush)FindResource(position > 0 ? "Accent" : "Quiet");
        LaterTime.Text = position > 0
            ? "已看至 " + PlayerView.Clock(TimeSpan.FromTicks(position).TotalSeconds) +
                (total > position ? "   ·   剩余 " + Clock(total - position) : "")
            : (Item.UserData?.Played == true ? "已看" : "未开始") +
                (total > 0 ? "   ·   " + Clock(total) : "");
        LaterTime.ToolTip = LaterTime.Text;
    }
}
