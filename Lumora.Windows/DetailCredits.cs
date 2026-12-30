using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Lumora.Windows.Playback;
using Lumora.Windows.Server;

namespace Lumora.Windows;

internal partial class DetailPane
{
    private const int WorksLimit = 12;
    private int _offset;
    private Credit? _person;
    private CancellationTokenSource? _works;
    private bool _expanded;

    private void FitStory()
    {
        if (Description.ActualWidth < 2 || string.IsNullOrWhiteSpace(Description.Text)) return;
        var text = new FormattedText(Description.Text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(Description.FontFamily, Description.FontStyle, Description.FontWeight, Description.FontStretch),
            Description.FontSize, Brushes.White, VisualTreeHelper.GetDpi(this).PixelsPerDip)
        {
            MaxTextWidth = Description.ActualWidth, MaxLineCount = 4, LineHeight = 25
        };
        FullStory.Visibility = text.Height > 76 ? Visibility.Visible : Visibility.Collapsed;
        Description.MaxHeight = _expanded ? double.PositiveInfinity : 75;
    }

    private void ReadStory(object sender, RoutedEventArgs e)
    {
        _expanded = !_expanded;
        FullStory.Content = _expanded ? "收起简介  ︿" : "展开简介  ﹀";
        FitStory();
    }

    private void ShowQuality(MediaTrack? video)
    {
        QualityBar.Children.Clear();
        void Badge(string text, bool cinema = false)
        {
            var caption = new TextBlock
            {
                Text = text, FontSize = 12, FontWeight = FontWeights.SemiBold,
                Foreground = cinema ? (Brush)FindResource("Accent") : Brushes.WhiteSmoke
            };
            QualityBar.Children.Add(new Border
            {
                Padding = new Thickness(8, 2, 8, 2), CornerRadius = new CornerRadius(5),
                Margin = new Thickness(0, 0, 7, 2), Child = caption, BorderThickness = new Thickness(1),
                BorderBrush = new SolidColorBrush(cinema ? Color.FromArgb(125, 255, 181, 104) : Color.FromArgb(76, 228, 230, 240)),
                Background = new SolidColorBrush(cinema ? Color.FromArgb(150, 70, 45, 27) : Color.FromArgb(155, 36, 38, 50))
            });
        }
        if (video?.Width >= 7680 && video.Height >= 3240) Badge(video.Height >= 4320 ? "8K UHD" : "8K 宽银幕");
        else if (video?.Width >= 3840 && video.Height >= 1600) Badge(video.Height >= 2160 ? "4K UHD" : "4K 宽银幕");
        else if (video?.Width >= 1920 && video.Height >= 800) Badge(video.Height >= 1080 ? "全高清" : "高清宽银幕");
        var range = SignalLabels.Range(video);
        if (range?.StartsWith("杜比视界") == true) Badge("杜比视界", true);
        else if (range is not (null or "SDR")) Badge(range);
        var audio = _tracks.Where(t => t.Type == "Audio").Max(t => t.Channels);
        if (audio is >= 6) Badge($"{audio} 声道");
        QualityBar.Visibility = QualityBar.Children.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ShowCredits(TextBlock label, string type, string title, int count)
    {
        var people = (Item.People ?? []).Where(p => p.Type == type && !string.IsNullOrWhiteSpace(p.Name))
            .DistinctBy(p => p.Id ?? p.Name).Take(count).ToArray();
        label.Inlines.Clear();
        label.Visibility = people.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (people.Length == 0) return;
        label.Inlines.Add(new Run(title + "  "));
        for (int i = 0; i < people.Length; i++)
        {
            if (i > 0) label.Inlines.Add(new Run("  ·  "));
            var credit = people[i];
            if (string.IsNullOrWhiteSpace(credit.Id)) { label.Inlines.Add(new Run(credit.Name)); continue; }
            var link = new Hyperlink(new Run(credit.Name))
            {
                Tag = credit, TextDecorations = null, Foreground = Brushes.Gainsboro,
                ToolTip = string.IsNullOrWhiteSpace(credit.Role) ? "查看相关作品" : $"饰 {credit.Role}　·　查看相关作品"
            };
            link.MouseEnter += (_, _) => link.Foreground = (Brush)FindResource("Accent");
            link.MouseLeave += (_, _) => link.Foreground = Brushes.Gainsboro;
            link.Click += (_, _) => _ = LoadWorksAsync(credit, 0);
            label.Inlines.Add(link);
        }
    }

    private void CancelWorks()
    {
        _works?.Cancel();
        _works?.Dispose();
        _works = null;
    }

    private void TurnWorks(object sender, RoutedEventArgs e)
    {
        if (_person == null) return;
        _ = LoadWorksAsync(_person, Math.Max(0, _offset + (sender == WorkNext ? WorksLimit : -WorksLimit)));
    }

    private async Task LoadWorksAsync(Credit credit, int offset)
    {
        CancelWorks();
        _works = CancellationTokenSource.CreateLinkedTokenSource(_requests.Token);
        var ct = _works.Token;
        _person = credit;
        _offset = offset;
        CreditsTools.Visibility = More.Visibility = RelatedState.Visibility = Visibility.Visible;
        RelatedTitle.Text = $"{credit.Name} 的作品";
        RelatedState.Text = "正在查找作品…";
        WorkNext.IsEnabled = WorkPrevious.IsEnabled = false;
        Related.Children.Clear();
        More.BringIntoView();
        try
        {
            var view = new View(Shelf.Person, RelatedTitle.Text, credit.Id, Offset: offset);
            var page = await _client.BrowseAsync(view, ct, WorksLimit + 1);
            if (ct.IsCancellationRequested) return;
            WorkPrevious.IsEnabled = offset > 0;
            WorkNext.IsEnabled = page.Items.Length > WorksLimit;
            RelatedState.Text = "当前媒体库暂未收录其他作品。";
            await FillSuggestionsAsync(page.Items.Take(WorksLimit), ct);
        }
        catch (Exception ex)
        {
            if (!ct.IsCancellationRequested) RelatedState.Text = LibraryClient.Error(ex);
        }
    }

    private void RestoreSuggestions(object sender, RoutedEventArgs e)
    {
        CancelWorks();
        _person = null;
        CreditsTools.Visibility = More.Visibility = RelatedState.Visibility = Visibility.Collapsed;
        RelatedTitle.Text = "更多相似影片";
        Related.Children.Clear();
        if (Item.Type == "Movie") _ = LoadSuggestionsAsync(_requests.Token);
    }

    private async Task LoadSuggestionsAsync(CancellationToken ct)
    {
        try
        {
            var result = await _client.SimilarAsync(Item.Id, ct);
            if (ct.IsCancellationRequested || _person != null || Related.Children.Count > 0) return;
            var matches = result.Items.Where(i => i.Id != Item.Id && i.Type == "Movie").DistinctBy(i => i.Id).Take(6);
            await FillSuggestionsAsync(matches, ct);
        }
        catch (Exception) { /* 部分服务器不支持相似影片，保留主详情。 */ }
    }

    private async Task FillSuggestionsAsync(IEnumerable<MediaItem> items, CancellationToken ct)
    {
        foreach (var item in items) Related.Children.Add(new PosterCard(item, _open));
        if (Related.Children.Count == 0) return;
        More.Visibility = Visibility.Visible;
        RelatedState.Visibility = Visibility.Collapsed;
        ResizeRelated();
        if (_person != null) RelatedTitle.BringIntoView();
        await Task.WhenAll(Related.Children.OfType<PosterCard>().Where(c => c.Item.ImageTag != null)
            .Select(async card =>
            {
                var image = await PosterCard.LoadImageAsync(_client, card.Item, ct);
                if (!ct.IsCancellationRequested) card.SetPoster(image);
            }));
    }
}
