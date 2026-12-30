using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Lumora.Windows.Playback;

namespace Lumora.Windows;

internal sealed partial class PosterCard
{
    private Grid? _hover;
    private ScaleTransform? _zoom;
    private DockPanel? _footer;
    private TextBlock? _genre, _time;
    private bool _inLater;
    internal Button? QuickLater { get; private set; }
    internal Action<PosterCard>? SaveForLater { private get; set; }
    internal bool OverlayActive => _hover?.IsHitTestVisible == true && !_list;

    private void AddHover(Button play, Button menu)
    {
        play.Width = play.Height = 48;
        play.Content = new System.Windows.Shapes.Path { Fill = (Brush)FindResource("OnAccent"),
            Data = Geometry.Parse("M0,0 L13,8 L0,16 Z"), Margin = new Thickness(3, 0, 0, 0) };
        if (_hover == null)
        {
            _hover = new Grid
            {
                Background = (Brush)FindResource("PosterShade"), Opacity = 0,
                IsHitTestVisible = false, Visibility = Visibility.Collapsed
            };
            Panel.SetZIndex(_hover, 1);
            _cover.Children.Add(_hover);
            _zoom = new ScaleTransform(1, 1);
            Image.RenderTransformOrigin = new Point(.5, .5);
            MouseEnter += (_, _) => UpdateHover(true);
            MouseLeave += (_, _) => UpdateHover(false);
            IsKeyboardFocusWithinChanged += (_, _) => UpdateHover(IsMouseOver);
        }
        _hover.Children.Add(play);
        _hover.Children.Add(menu);
        Image.RenderTransform = _zoom;
        UpdateHover(IsMouseOver);
    }

    // 海报首屏和远处的占位项都不需要构建浮层文字与快捷操作。切换布局后可重新挂回原控件。
    private void EnsureOverlay(Grid hover)
    {
        if (_footer == null)
        {
            _footer = new DockPanel
            {
                VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(12, 0, 12, 12),
                IsHitTestVisible = false
            };
            _time = new TextBlock
            {
                FontSize = 13, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 0, 0)
            };
            DockPanel.SetDock(_time, Dock.Right);
            _footer.Children.Add(_time);
            _genre = new TextBlock
            {
                FontSize = 13, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            _footer.Children.Add(_genre);
            UpdateOverlayText();
        }
        if (_footer.Parent == null) hover.Children.Add(_footer);
        AddLaterButton(hover);
    }

    private void AddLaterButton(Panel host)
    {
        if (SaveForLater == null) return;
        if (QuickLater == null)
        {
            QuickLater = new Button
            {
                Style = (Style)FindResource("RoundButton"), Width = 32, Height = 32, Padding = new Thickness(),
                VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Right,
                FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 15, Background = QuickMenu!.Background,
                Margin = new Thickness(0, 8, 46, 0)
            };
            QuickLater.Click += (_, e) =>
            {
                e.Handled = true;
                if ((_resume || OverlayActive) && QuickLater.IsVisible && QuickLater.IsEnabled) SaveForLater?.Invoke(this);
            };
            RefreshLater(_inLater);
        }
        if (QuickLater.Parent == null) host.Children.Add(QuickLater);
    }

    internal void RefreshLater(bool saved)
    {
        _inLater = saved;
        if (QuickLater is not { } button) return;
        button.Content = saved ? "\uE73E" : "\uE823";
        button.Foreground = saved ? (Brush)FindResource("Accent") : Brushes.White;
        button.ToolTip = saved ? "从稍后看移除" : "加入稍后看";
        AutomationProperties.SetName(button, $"{button.ToolTip}，{Item.Name}");
    }

    private void UpdateOverlayText()
    {
        if (_time == null || _genre == null) return;
        bool resume = Item.ResumeTicks > 0 && Item.Type != "Series";
        long ticks = resume ? Item.ResumeTicks : Item.Type == "Series" ? 0 : Item.RunTimeTicks.GetValueOrDefault();
        _time.Text = ticks > 0 ? PlayerView.Clock(TimeSpan.FromTicks(ticks).TotalSeconds) : "";
        _time.Foreground = resume ? (Brush)FindResource("Gold") : Brushes.White;
        var genres = string.Join(" / ", Item.Genres?.Where(g => !string.IsNullOrWhiteSpace(g)).Take(2) ?? []);
        _genre.Text = resume ? "上次看到" : genres.Length != 0 ? genres : Item.Type switch
        {
            "Episode" when Item.IndexNumber is { } index => $"第 {index} 集",
            "Series" => "选集播放",
            _ => Item.UserData?.Played == true ? "再看一次" : "立即播放"
        };
    }

    private void SetDecorations(bool visible)
    {
        var state = visible ? Visibility.Visible : Visibility.Collapsed;
        if (_duration != null) _duration.Visibility = state;
        if (_rank != null) _rank.Visibility = state;
        if (_badge != null) UpdateBadge();
    }

    private void HideOverlay()
    {
        Image.RenderTransform = Transform.Identity;
        if (_hover == null || _zoom == null) return;
        _hover.BeginAnimation(OpacityProperty, null);
        _zoom.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        _zoom.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        _hover.IsHitTestVisible = false;
        _hover.Opacity = 0;
        _hover.Visibility = Visibility.Collapsed;
        _zoom.ScaleX = _zoom.ScaleY = 1;
        SetDecorations(true);
    }

    private void UpdateHover(bool pointer)
    {
        if (_list || !Revealed || _hover is not { } hover || _zoom is not { } zoom) return;
        bool visible = pointer || IsKeyboardFocusWithin;
        if (visible == hover.IsHitTestVisible) return;
        hover.IsHitTestVisible = visible;
        if (visible)
        {
            EnsureOverlay(hover);
            hover.Visibility = Visibility.Visible;
        }
        SetDecorations(!visible);
        double from = hover.Opacity, scale = zoom.ScaleX;
        hover.Opacity = visible ? 1 : 0;
        zoom.ScaleX = zoom.ScaleY = visible ? 1.035 : 1;
        if (!SystemParameters.ClientAreaAnimation)
        {
            if (!visible) hover.Visibility = Visibility.Collapsed;
            return;
        }
        var duration = TimeSpan.FromMilliseconds(145);
        var fade = new DoubleAnimation(from, visible ? 1 : 0, duration) { FillBehavior = FillBehavior.Stop };
        if (!visible) fade.Completed += (_, _) =>
        {
            if (!hover.IsHitTestVisible) hover.Visibility = Visibility.Collapsed;
        };
        hover.BeginAnimation(OpacityProperty, fade);
        var resize = new DoubleAnimation(scale, visible ? 1.035 : 1, duration) { FillBehavior = FillBehavior.Stop };
        zoom.BeginAnimation(ScaleTransform.ScaleXProperty, resize);
        zoom.BeginAnimation(ScaleTransform.ScaleYProperty, resize);
    }
}
