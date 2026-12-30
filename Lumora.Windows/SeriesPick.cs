using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace Lumora.Windows;

internal sealed partial class PosterCard
{
    private Grid? _seriesText;
    private Border? _seriesLight;
    private ImageBrush? _seriesBrush;
    private TextBlock? _seriesName;
    private TextBlock? _seriesSummary;
    internal Button? SeriesEpisodes { get; private set; }

    // 保留原比例的完整海报。右边复用现有图片的中部作为底色，有横幅时再用横幅替换。
    private void BuildSeriesPick(Button play, Button menu)
    {
        var body = new Grid { ClipToBounds = true };
        body.SizeChanged += (_, e) => body.Clip = new RectangleGeometry(new Rect(e.NewSize), 14, 14);
        Background = Brushes.Transparent;
        Content = body;
        body.Children.Add(new Border { Background = (Brush)FindResource("Panel") });
        _seriesBrush = new ImageBrush { Stretch = Stretch.UniformToFill };
        _seriesLight = new Border
        {
            Background = _seriesBrush, Opacity = .68, HorizontalAlignment = HorizontalAlignment.Right,
            OpacityMask = new LinearGradientBrush(Colors.Transparent, Colors.White, 0)
            {
                GradientStops = { new GradientStop(Color.FromArgb(55, 255, 255, 255), .38) }
            }, IsHitTestVisible = false
        };
        body.Children.Add(_seriesLight);
        var line = new DockPanel { Margin = new Thickness(14) };
        body.Children.Add(line);
        line.Children.Add(_cover);
        _seriesText = new Grid { HorizontalAlignment = HorizontalAlignment.Stretch };
        line.Children.Add(_seriesText);
        var top = new StackPanel { VerticalAlignment = VerticalAlignment.Top };
        _seriesText.Children.Add(top);
        _seriesName = new TextBlock
        {
            Text = Item.Name, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis
        };
        top.Children.Add(_seriesName);
        var caption = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };
        top.Children.Add(caption);
        if (Item.CommunityRating is > 0)
            caption.Children.Add(new TextBlock { Text = $"★ {Item.CommunityRating:0.0}", FontSize = 13,
                FontWeight = FontWeights.SemiBold, Foreground = (Brush)FindResource("Gold"), Margin = new Thickness(0, 0, 12, 0) });
        caption.Children.Add(new TextBlock { Text = Item.Metadata, FontSize = 13, Foreground = (Brush)FindResource("NavText"),
            TextTrimming = TextTrimming.CharacterEllipsis });
        var story = string.IsNullOrWhiteSpace(Item.Overview) ? Item.Taglines?.FirstOrDefault() : Item.Overview;
        if (!string.IsNullOrWhiteSpace(story))
            top.Children.Add(_seriesSummary = new TextBlock
            {
                Text = story.Trim(), TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis,
                FontSize = 14, LineHeight = 22, MaxHeight = 44, Margin = new Thickness(0, 10, 0, 0), Foreground = Brushes.Gainsboro
            });
        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom };
        _seriesText.Children.Add(actions);
        var label = new StackPanel { Orientation = Orientation.Horizontal };
        label.Children.Add(new System.Windows.Shapes.Path { Data = Geometry.Parse("M0,0 L10,6 L0,12 Z"), VerticalAlignment =
            VerticalAlignment.Center, Fill = (Brush)FindResource("OnAccent"), Margin = new Thickness(1, 0, 7, 0) });
        label.Children.Add(new TextBlock { Text = "播放", FontWeight = FontWeights.SemiBold, FontSize = 14 });
        play.Content = label;
        play.Padding = new Thickness(15, 0, 15, 0);
        play.Height = 36;
        actions.Children.Add(play);
        SeriesEpisodes = new Button { Style = (Style)FindResource("RoundButton"), Height = 36, Padding = new Thickness(14, 0, 14, 0),
            Margin = new Thickness(9, 0, 9, 0), Content = "选集", FontSize = 14 };
        AutomationProperties.SetName(SeriesEpisodes, $"选择 {Item.Name} 的集数");
        SeriesEpisodes.Click += (_, e) => { e.Handled = true; OnClick(); };
        actions.Children.Add(SeriesEpisodes);
        menu.Width = menu.Height = 36;
        menu.Margin = new Thickness();
        actions.Children.Add(menu);
        AutomationProperties.SetName(this, $"{Item.Name}，选集");
        ToolTip = $"{Item.Name}　点击选集，Ctrl + Enter 播放";
    }

    private void SizeSeriesPick(double width)
    {
        bool wide = width >= 660;
        double w = _cover.Width = wide ? 138 : 114;
        _cover.Height = Math.Round(w * 1.48);
        _cover.Clip = new RectangleGeometry(new Rect(0, 0, w, _cover.Height), 10, 10);
        _seriesLight!.Width = width * (wide ? .58 : .49);
        _seriesLight.Opacity = wide ? .93 : .28;
        _seriesName!.FontSize = wide ? 26 : 20;
        if (_seriesSummary != null) _seriesSummary.MaxHeight = wide ? 66 : 44;
        _seriesText!.Margin = wide ? new Thickness(26, 7, Math.Max(0, width * .44 - 54), 7) : new Thickness(17, 0, 0, 0);
    }

    internal void SetSeriesLight(ImageSource? image)
    {
        if (_seriesBrush == null || image == null) return;
        _seriesBrush.ImageSource = image;
        _seriesBrush.Viewbox = CinemaBackdrop.Portrait(image) ? new Rect(0, .12, 1, .57) : new Rect(0, 0, 1, 1);
    }
}
