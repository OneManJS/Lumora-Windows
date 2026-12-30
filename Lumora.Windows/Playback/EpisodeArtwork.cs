using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Lumora.Windows.Server;

namespace Lumora.Windows.Playback;

internal partial class PlayerView
{
    private readonly List<(Image Image, MediaItem Item)> _queueCovers = [];
    private readonly HashSet<Image> _requestedCovers = [];
    private CancellationTokenSource? _coverBatch;

    private FrameworkElement QueueContent(MediaItem item, bool current, string state)
    {
        var index = FromLater ? (PlayingPage!.IndexOf(item.Id) + 1).ToString("00") : item.IndexNumber?.ToString("00");
        if (_numberQueue) return new TextBlock
        {
            Text = index ?? item.Name, FontWeight = FontWeights.SemiBold, FontSize = 15,
            TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis
        };
        var row = new DockPanel();
        var art = new Grid { Background = (Brush)FindResource("Panel"), Width = 92, Height = 52,
            Clip = new RectangleGeometry(new Rect(0, 0, 92, 52), 6, 6), Margin = new Thickness(0, 0, 11, 0) };
        art.Children.Add(new TextBlock
        {
            Text = index ?? "▶", Foreground = (Brush)FindResource(current ? "Accent" : "Quiet"),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, FontSize = 20
        });
        if (item.ImageTag is { Length: > 0 } tag && _client != null)
        {
            var image = new Image { Source = ArtworkCache.For(_client).Find(new ArtworkCache.Key(item.Id, tag)),
                Stretch = Stretch.UniformToFill };
            art.Children.Add(image);
            if (image.Source == null) _queueCovers.Add((image, item));
        }
        if (current)
        {
            art.Children.Add(new Border { Background = Brushes.Black, Opacity = .58 });
            art.Children.Add(new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M2,9 V14 M7,4 V19 M12,1 V22 M17,7 V16 M22,5 V18"),
                Stroke = (Brush)FindResource("Accent"), StrokeThickness = 2.5,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            });
        }
        else if (item.Progress > 0)
            art.Children.Add(new Border { Background = (Brush)FindResource("ActionFill"), Height = 3,
                Width = 92 * item.Progress, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom });
        row.Children.Add(art);
        var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        labels.Children.Add(new TextBlock
        {
            Text = index == null ? item.Name : $"{index}   {item.Name}", TextTrimming = TextTrimming.CharacterEllipsis,
            FontWeight = FontWeights.SemiBold
        });
        if (FromLater && item.Type == "Episode") state += $"  ·  {item.Caption}";
        labels.Children.Add(new TextBlock { Text = state, FontSize = 12, Margin = new Thickness(0, 5, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = (Brush)FindResource(current ? "Accent" : "Quiet") });
        row.Children.Add(labels);
        return row;
    }

    private void ClearQueueCovers()
    {
        _coverBatch?.Cancel();
        _coverBatch?.Dispose();
        _coverBatch = null;
        _queueCovers.Clear();
        _requestedCovers.Clear();
    }

    private void QueueScrolled(object sender, ScrollChangedEventArgs e) => LoadVisibleCovers();

    private void LoadVisibleCovers()
    {
        if (_client == null || _stopping || _queueCovers.Count == 0 || !EpisodeRows.IsVisible) return;
        // 只为侧栏视口内和相邻一行取图，切季、收起时取消尚未完成的请求。
        foreach (var (image, item) in _queueCovers)
        {
            if (_requestedCovers.Contains(image) || !image.IsVisible || !image.IsArrangeValid) continue;
            var y = image.TranslatePoint(new Point(), EpisodeScroller).Y;
            if (y < -124 || y > EpisodeScroller.ViewportHeight + 76) continue;
            _requestedCovers.Add(image);
            _coverBatch ??= CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            _ = LoadCoverAsync(_client, image, item, _coverBatch.Token);
        }

        static async Task LoadCoverAsync(LibraryClient client, Image image, MediaItem item, CancellationToken ct)
        {
            var cover = await PosterCard.LoadImageAsync(client, item, ct);
            if (!ct.IsCancellationRequested && cover != null) image.Source = cover;
        }
    }
}
