using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using Lumora.Windows.Playback;
using Lumora.Windows.Server;

namespace Lumora.Windows;

/// <summary>发现页的续播入口。横图按剧照展示，竖图保留海报及原始比例。</summary>
internal partial class HomeResumeCard : Button
{
    private readonly MediaItem _item;
    private readonly string _position;
    private readonly string _duration;
    private double _posterRatio;

    internal HomeResumeCard(MediaItem item)
    {
        _item = item;
        InitializeComponent();
        Tag = item.Id;
        bool episode = item.Type == "Episode";
        Heading.Text = episode && !string.IsNullOrWhiteSpace(item.SeriesName) ? item.SeriesName : item.Name;
        Category.Text = episode ? PosterCard.EpisodeNumber(item) ?? "剧集" : item.Caption;
        if (episode) Badge.Visibility = Visibility.Visible;
        Scene.Background = CoverIllustration.For(Heading.Text);
        double seconds = TimeSpan.FromTicks(item.ResumeTicks).TotalSeconds;
        _position = seconds switch
        {
            <= 0 => "立即播放",
            < 1 => "已看不足 1 秒",
            _ => $"已看至 {PlayerView.Clock(seconds)}"
        };
        Track.Visibility = item.Progress > 0 ? Visibility.Visible : Visibility.Collapsed;
        string detail = Heading.Text == item.Name ? Category.Text : $"{Category.Text}  ·  {item.Name}";
        _duration = seconds > 0 && item.RunTimeTicks is > 0
            ? $"  /  {PlayerView.Clock(TimeSpan.FromTicks(item.RunTimeTicks.Value).TotalSeconds)}" : "";
        Position.Text = _position + _duration;
        ToolTip = $"{Heading.Text}　{detail}\n{Position.Text}　右键查看更多操作";
        AutomationProperties.SetName(this, $"{Heading.Text}，{detail}，{Position.Text}");
        MouseEnter += (_, _) => ScaleArt(1.04);
        MouseLeave += (_, _) => ScaleArt(1);
    }

    internal async Task LoadArtAsync(LibraryClient client, CancellationToken ct)
    {
        BitmapSource? image = null;
        if (!string.IsNullOrWhiteSpace(_item.BackdropImageTags?.FirstOrDefault()))
            image = await PosterCard.LoadImageAsync(client, _item, ct, backdrop: true);
        if (!ct.IsCancellationRequested && image == null && !string.IsNullOrWhiteSpace(_item.ImageTag))
            image = await PosterCard.LoadImageAsync(client, _item, ct);
        if (ct.IsCancellationRequested || image == null) return;

        if (!CinemaBackdrop.Portrait(image))
        {
            Scene.Background = new ImageBrush(image) { Stretch = Stretch.UniformToFill };
            return;
        }

        var tint = await CinemaBackdrop.TintAsync(image);
        if (ct.IsCancellationRequested) return;
        Scene.Background = tint;
        Scene.Opacity = .66;
        Shade.Visibility = Visibility.Collapsed;
        _posterRatio = (double)image.PixelWidth / image.PixelHeight;
        Poster.Background = new ImageBrush(image) { Stretch = Stretch.Uniform };
        Poster.Visibility = Visibility.Visible;
        Badge.Visibility = Visibility.Visible;
        Badge.Background = Brushes.Transparent;
        Badge.Padding = new Thickness(0, 5, 0, 0);
        Category.Foreground = (Brush)FindResource("NavText");
        Category.FontSize = 13;
        Titles.VerticalAlignment = VerticalAlignment.Center;
        Titles.Margin = new Thickness(0, 24, 0, 48);
        Subtitle.Text = _item.Type == "Episode"
            ? (Heading.Text == _item.Name ? "" : _item.Name)
            : string.Join("  ·  ", _item.Genres?.Take(2) ?? []);
        FitPoster();
    }

    private void FitFrame(object sender, SizeChangedEventArgs e)
    {
        Frame.Clip = new RectangleGeometry(new Rect(e.NewSize), 14, 14);
        FitPoster();
    }

    private void FitPoster()
    {
        if (_posterRatio <= 0) return;
        Poster.Width = Math.Max(0, Math.Min(Frame.ActualWidth * .34, (Frame.ActualHeight - 27) * _posterRatio));
        Poster.Height = Poster.Width / _posterRatio;
        // 优先保留断点时间。侧栏展开时，较窄的海报卡片不展示次要信息。
        double space = Frame.ActualWidth - Poster.Width - 45;
        bool tight = Frame.ActualHeight < 176;
        Subtitle.Visibility = !tight && !string.IsNullOrWhiteSpace(Subtitle.Text) ? Visibility.Visible : Visibility.Collapsed;
        Play.Width = Play.Height = tight ? 30 : 36;
        Position.Margin = new Thickness(0, 0, Play.Width + 7, 13);
        Position.Text = space >= 212 ? _position + _duration : _position;
    }

    private void FitProgress(object sender, SizeChangedEventArgs e) =>
        Progress.Width = Math.Min(e.NewSize.Width, Math.Max(3, e.NewSize.Width * _item.Progress));

    private void ScaleArt(double scale)
    {
        if (_posterRatio > 0 || !SystemParameters.ClientAreaAnimation) return;
        var zoom = new DoubleAnimation(scale, TimeSpan.FromMilliseconds(180))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
        };
        Zoom.BeginAnimation(ScaleTransform.ScaleXProperty, zoom);
        Zoom.BeginAnimation(ScaleTransform.ScaleYProperty, zoom);
    }
}
