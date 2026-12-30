using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;

namespace Lumora.Windows;

public partial class MainWindow
{
    // 每次进入发现页只建一次，图片跟随原海报的加载与回收，不额外发出图片请求。
    private void DrawFeatureSteps()
    {
        if (_features.Length < 2) return;
        if (FeatureSteps.Children.Count == 0)
        {
            for (int i = 0; i < _features.Length; i++) AddFeatureStep(i);
            ArrangeFeatureSteps();
        }
        FeatureCount.Text = $"{_feature + 1:00} / {_features.Length:00}";
        for (int i = 0; i < FeatureSteps.Children.Count; i++)
        {
            var step = (Button)FeatureSteps.Children[i];
            bool current = i == _feature;
            step.Tag = current ? "current" : null;
            AutomationProperties.SetItemStatus(step, current ? "正在展示" : "");
        }
    }

    private void AddFeatureStep(int index)
    {
        var item = _features[index];
        var step = new Button
        {
            Style = (Style)FindResource("FeatureTile"),
            Background = CoverIllustration.For(item.Name)
        };
        var card = Cards.Children.OfType<PosterCard>().FirstOrDefault(c => c.Item.Id == item.Id);
        if (card != null && item.ImageTag != null)
        {
            var picture = new ImageBrush { Stretch = Stretch.UniformToFill, AlignmentY = AlignmentY.Top };
            BindingOperations.SetBinding(picture, ImageBrush.ImageSourceProperty,
                new Binding(nameof(Image.Source)) { Source = card.Image, Mode = BindingMode.OneWay });
            var sample = new Border { CornerRadius = new CornerRadius(7), Background = picture };
            RenderOptions.SetBitmapScalingMode(sample, BitmapScalingMode.HighQuality);
            step.Content = sample;
        }
        var tip = new StackPanel { MaxWidth = 198 };
        tip.Children.Add(new TextBlock { Text = item.Name, FontWeight = FontWeights.SemiBold,
            FontSize = 15, TextTrimming = TextTrimming.CharacterEllipsis });
        tip.Children.Add(new TextBlock { Text = item.Metadata, Foreground = (Brush)FindResource("Quiet"),
            FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 4, 0, 0) });
        step.ToolTip = new ToolTip { Content = tip, Placement = System.Windows.Controls.Primitives.PlacementMode.Top };
        ToolTipService.SetInitialShowDelay(step, 230);
        AutomationProperties.SetName(step, $"第 {index + 1} 部，{item.Name}");
        step.Click += (_, _) =>
        {
            if (FeatureSteps.Children.Contains(step) && index != _feature) ChangeFeature(index);
        };
        FeatureSteps.Children.Add(step);
    }

    private void ArrangeFeatureSteps()
    {
        double width = ActualWidth - SidebarColumn.Width.Value;
        bool compact = width < 832 || ActualHeight < 640;
        FeatureCount.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
        FeatureSteps.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        if (compact) return;
        // 最窄时也要留足左侧四个操作按钮、两端翻页箭头和窗口边距。
        double size = Math.Floor(Math.Clamp((width - 582) / 6, 41, 64));
        foreach (var step in FeatureSteps.Children.OfType<Button>())
        {
            step.Width = size - 4;
            step.Height = Math.Round(size * 1.04);
        }
    }

    private void NavigateFeatures(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.None || _features.Length < 2) return;
        int index = e.Key switch
        {
            Key.Home => 0,
            Key.End => _features.Length - 1,
            Key.Left => (_feature + _features.Length - 1) % _features.Length,
            Key.Right => (_feature + 1) % _features.Length,
            _ => -1
        };
        if (index < 0) return;
        e.Handled = true;
        if (!SeriesFavorite.IsEnabled) return;
        if (_feature != index) ChangeFeature(index);
        if (FeatureSteps.IsVisible) ((Button)FeatureSteps.Children[index]).Focus();
    }
}
