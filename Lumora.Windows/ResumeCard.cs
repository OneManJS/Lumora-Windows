using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace Lumora.Windows;

internal sealed partial class PosterCard
{
    private const double ResumeCoverWidth = 112;
    private ImageBrush? _resumeTint;
    internal WatchMeter? ResumeMeter { get; private set; }
    internal Button? ResumeRestart { get; private set; }
    internal Action<PosterCard>? RestartAction { private get; set; }
    internal TextBlock? ResumeSubtitle { get; private set; }

    private void BuildResume(Button play, Button menu)
    {
        // 背景和左侧海报使用同一份已解码图片，不再为续播列表请求整张背景图。
        var body = new Grid();
        Content = body;
        Background = Brushes.Transparent;
        var panel = new Border
        {
            Background = (Brush)FindResource("Panel"), CornerRadius = new CornerRadius(15),
            BorderThickness = new Thickness(1), BorderBrush = new SolidColorBrush(Color.FromArgb(18, 255, 255, 255))
        };
        body.Children.Add(panel);
        _resumeTint = new ImageBrush(Image.Source) { Stretch = Stretch.UniformToFill, Opacity = .23 };
        var ambient = new Border
        {
            Background = _resumeTint, CornerRadius = new CornerRadius(15), IsHitTestVisible = false,
            OpacityMask = new LinearGradientBrush(Colors.White, Colors.Transparent, 15)
            {
                GradientStops = { new GradientStop(Color.FromArgb(65, 255, 255, 255), .67) }
            }
        };
        body.Children.Add(ambient);

        var line = new DockPanel { Margin = new Thickness(12, 12, 18, 12) };
        body.Children.Add(line);
        _cover.Width = ResumeCoverWidth;
        line.Children.Add(_cover);
        var info = new Grid { Margin = new Thickness(19, 1, 0, 1) };
        line.Children.Add(info);
        var heading = new DockPanel { VerticalAlignment = VerticalAlignment.Top };
        info.Children.Add(heading);
        menu.Margin = new Thickness(7, 0, 0, 0);
        menu.VerticalAlignment = VerticalAlignment.Top;
        menu.Background = new SolidColorBrush(Color.FromArgb(78, 12, 14, 23));
        DockPanel.SetDock(menu, Dock.Right);
        heading.Children.Add(menu);

        var title = new StackPanel();
        heading.Children.Add(title);
        bool episode = Item.Type == "Episode";
        string film = episode && !string.IsNullOrWhiteSpace(Item.SeriesName) ? Item.SeriesName : Item.Name;
        title.Children.Add(new TextBlock
        {
            Text = film, ToolTip = film, FontSize = 20, FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        var parts = episode ? new[] { EpisodeNumber(Item), film != Item.Name ? Item.Name : null } :
            new[] { Item.Caption, Item.Genres?.FirstOrDefault() };
        string detail = string.Join("   ·   ", parts.Where(s => !string.IsNullOrWhiteSpace(s)));
        ResumeSubtitle = new TextBlock
        {
            Text = detail, ToolTip = detail, FontSize = 13, Foreground = (Brush)FindResource("NavText"),
            TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 4, 0, 0)
        };
        title.Children.Add(ResumeSubtitle);
        ResumeMeter = new WatchMeter(wide: true) { Margin = new Thickness(0, 7, 0, 0) };
        info.Children.Add(ResumeMeter);

        var actions = new DockPanel { VerticalAlignment = VerticalAlignment.Bottom, LastChildFill = false };
        info.Children.Add(actions);
        var action = new StackPanel { Orientation = Orientation.Horizontal };
        action.Children.Add(new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M0,0 L10,6 L0,12 Z"), Fill = (Brush)FindResource("OnAccent"),
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0)
        });
        _quickLabel = new TextBlock { FontSize = 14, FontWeight = FontWeights.SemiBold };
        action.Children.Add(_quickLabel);
        play.Content = action;
        play.Padding = new Thickness(15, 0, 15, 0);
        play.Height = 36;
        actions.Children.Add(play);
        ResumeRestart = new Button
        {
            Style = (Style)FindResource("RoundButton"), Height = 36, Padding = new Thickness(13, 0, 13, 0),
            Margin = new Thickness(9, 0, 0, 0), Background = Brushes.Transparent,
            Content = "从头播放", FontSize = 13
        };
        AutomationProperties.SetName(ResumeRestart, $"从头播放 {Item.Name}");
        ResumeRestart.Click += (_, e) =>
        {
            e.Handled = true;
            if (ResumeRestart.IsVisible && ResumeRestart.IsEnabled) RestartAction?.Invoke(this);
        };
        actions.Children.Add(ResumeRestart);
        AddLaterButton(actions);
        if (QuickLater != null)
        {
            QuickLater.VerticalAlignment = VerticalAlignment.Center;
            QuickLater.Margin = new Thickness(6, 0, 0, 0);
            DockPanel.SetDock(QuickLater, Dock.Right);
        }
        UpdateResumeMeter();
    }

    private void UpdateResumeMeter()
    {
        if (ResumeMeter == null || ResumeRestart == null || _quickLabel == null || QuickPlay == null) return;
        bool continuing = Item.ResumeTicks > 0;
        ResumeMeter.ShowPosition(TimeSpan.FromTicks(Item.ResumeTicks).TotalSeconds, Item.RunTimeTicks, true);
        _quickLabel.Text = continuing ? "继续播放" : Item.UserData?.Played == true ? "再看一次" : "立即播放";
        ResumeRestart.Visibility = continuing ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetName(QuickPlay, $"{_quickLabel.Text} {Item.Name}，{ResumeMeter.Label}");
    }
}
