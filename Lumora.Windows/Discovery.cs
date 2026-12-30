using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Animation;
using Lumora.Windows.Playback;
using Lumora.Windows.Server;

namespace Lumora.Windows;

public partial class MainWindow
{
    private MediaItem[] _features = [];
    private MediaItem? _series;
    private PosterCard? _nextEpisode;
    private int _feature;
    private int _artRevision;
    private CancellationTokenSource? _artRequest;
    private BitmapSource Twilight => (BitmapSource)FindResource("Twilight");

    private void CancelArt()
    {
        _artRevision++;
        _artRequest?.Cancel();
        _artRequest?.Dispose();
        _artRequest = null;
    }

    private void ClearDiscovery()
    {
        _rotation.Stop();
        _features = [];
        _nextEpisode = null;
        EpisodeNumbers.Children.Clear();
        EpisodeCount.Text = "";
        EpisodeTools.Visibility = EpisodeNumbers.Visibility = Visibility.Collapsed;
        ShelfScroll.Visibility = Visibility.Visible;
        _feature = 0;
        CancelArt();
        Landscape.ImageSource = null;
        FeaturePoster.ImageSource = null;
        PosterLight.Visibility = Visibility.Collapsed;
        FeatureTint.Background = null;
        ResumeRow.Children.Clear();
        FeatureSteps.Children.Clear();
        FeatureProgress.ShowPosition(0, null);
        ExtraRows.Children.Clear();
        ChannelRows.Children.Clear();
        _channelShelves.Clear();
        _savedRow = null;
        Resuming.Visibility = Discovery.Visibility = Visibility.Collapsed;
        SeriesFavorite.Visibility = Visibility.Collapsed;
        FeaturedPlay.Visibility = Visibility.Visible;
        RowTitle.Text = "最近入库";
    }

    private async Task DiscoverAsync(LibraryClient client, MediaItem[] items, CancellationToken ct, double scroll)
    {
        int revision = _motion.InputRevision;
        // 只在本页内挑选候选，避免为每次打开首页做随机全表排序。
        _features = items.OrderBy(i => i.UserData?.Played == true)
            .ThenByDescending(i => i.BackdropImageTags?.Length > 0)
            .ThenByDescending(i => i.ImageTag != null).Take(6).ToArray();
        Discovery.Visibility = Visibility.Visible;
        FeaturePicker.Visibility = _features.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
        ShowFeature(0);
        _rotation.Start();
        await Task.WhenAll(ResumeAsync(client, ct), SavedAsync(client, ct));
        if (!ct.IsCancellationRequested) await LoadChannelsAsync(client, ct);
        // 返回首页时，异步创建的推荐行可能比第一次恢复滚动位置更晚。用户已开始浏览则保持当前位置。
        if (!ct.IsCancellationRequested && scroll > 0 && revision == _motion.InputRevision && SubPage.Content == null)
            ListScroll.ScrollToVerticalOffset(scroll);
    }

    private void ShowSeries(MediaItem series, View view)
    {
        // 剧集资料来自进入时的卡片，选集区只读取当前页。按续播、未看、重看顺序选择入口。
        _features = [series];
        ShowFeature(0);
        bool episodes = view.Shelf == Shelf.Episodes;
        Discovery.Visibility = Visibility.Visible;
        FeaturePicker.Visibility = Visibility.Collapsed;
        ArrangeFeatureArt();
        FeatureParty.Visibility = episodes ? Visibility.Visible : Visibility.Collapsed;
        FeatureLabel.Text = episodes ? view.Title : "剧集";
        RowTitle.Text = episodes ? "选集" : "选择季";
        if (!episodes)
        {
            FeaturedPlay.Visibility = Visibility.Collapsed;
            SeriesFavorite.Margin = new Thickness();
            return;
        }
        RefreshNextEpisode();
    }

    private void RefreshNextEpisode()
    {
        var last = Client?.Positions.LastEpisode(_view.Id, _view.Season);
        _nextEpisode = Cards.Children.OfType<PosterCard>()
            .OrderByDescending(card => card.Item.ResumeTicks > 0)
            .ThenByDescending(card => card.Item.ResumeTicks > 0 && card.Item.Id == last)
            .ThenBy(card => card.Item.UserData?.Played == true).FirstOrDefault();
        if (_nextEpisode == null) return;
        var item = _nextEpisode.Item;
        FeatureProgress.ShowPosition(TimeSpan.FromTicks(item.ResumeTicks).TotalSeconds, item.RunTimeTicks);
        var action = item.ResumeTicks > 0 ? "续播" : item.UserData?.Played == true ? "重看" : "播放";
        PlayLabel.Text = item.IndexNumber is int i ? $"{action}第 {i} 集" : action;
        FeaturedPlay.ToolTip = item.Name;
    }

    private void ShowFavorite(MediaItem item)
    {
        bool saved = item.UserData?.IsFavorite == true;
        SeriesFavorite.Content = saved ? "\uEB52" : "\uEB51";
        SeriesFavorite.Foreground = saved ? new SolidColorBrush(Color.FromRgb(255, 138, 163)) : Brushes.White;
        SeriesFavorite.ToolTip = saved ? "取消收藏" : item.Type == "Series" ? "收藏整部" : "收藏";
        SeriesFavorite.Margin = new Thickness(12, 0, 0, 0);
        SeriesFavorite.Visibility = Visibility.Visible;
        SeriesFavorite.IsEnabled = true;
    }

    private async void FavoriteSeries(object sender, RoutedEventArgs e)
    {
        if (Client is not { } client || _features.Length == 0 || _page == null || !SeriesFavorite.IsEnabled) return;
        var ct = _page.Token;
        int index = _feature;
        var item = _features[index];
        SeriesFavorite.IsEnabled = false;
        try
        {
            var state = item.UserData ?? new WatchState(0, false, false);
            await client.FavoriteAsync(item.Id, !state.IsFavorite, ct);
            if (ct.IsCancellationRequested) return;
            var updated = item with { UserData = state with { IsFavorite = !state.IsFavorite } };
            _features[index] = updated;
            RecordState(item.Id, updated.UserData!);
            if (_series != null) _series = updated;
            foreach (var card in Cards.Children.OfType<PosterCard>().Where(c => c.Item.Id == updated.Id))
                card.UpdateFavorite(updated);
            if (_feature == index) ShowFavorite(updated);
            if (_view == Home) await SavedAsync(client, ct);
        }
        catch (Exception ex) { if (!ct.IsCancellationRequested) ShowError(ex); }
        finally { if (!ct.IsCancellationRequested) SeriesFavorite.IsEnabled = true; }
    }

    private async void ShowFeature(int index)
    {
        if (_features.Length == 0 || _page == null || Client is not { } client) return;
        CancelArt();
        int revision = _artRevision;
        _artRequest = CancellationTokenSource.CreateLinkedTokenSource(_page.Token);
        var ct = _artRequest.Token;
        _feature = (index + _features.Length) % _features.Length;
        var item = _features[_feature];
        UpdateFeatureProgress(item);
        FeatureName.Text = item.Name;
        FeatureName.ToolTip = item.Name;
        FeaturedPlay.ToolTip = item.Name;
        FeatureMeta.Text = item.Metadata;
        FeatureRating.Visibility = item.CommunityRating is > 0 ? Visibility.Visible : Visibility.Collapsed;
        FeatureRating.Text = $"★ {item.CommunityRating:0.0}";
        FeatureStory.Text = item.Overview;
        FeatureStory.Visibility = string.IsNullOrWhiteSpace(item.Overview) ? Visibility.Collapsed : Visibility.Visible;
        FeaturedDetails.Visibility = item.Type == "Series" && _series != null ? Visibility.Collapsed : Visibility.Visible;
        FeatureDetailLabel.Text = item.Type == "Series" ? "选择剧集" : "影片详情";
        ShowFavorite(item);
        FeatureParty.Visibility = item.Type == "Series" ? Visibility.Collapsed : Visibility.Visible;
        DrawFeatureSteps();
        bool wide = item.BackdropImageTags?.Length > 0;
        var cached = item.ImageTag is { Length: > 0 } tag
            ? ArtworkCache.For(client).Find(new ArtworkCache.Key(item.Id, tag)) : null;
        BitmapSource? image = null;
        if (wide && item.BackdropImageTags![0] is { Length: > 0 } backdrop)
        {
            image = ArtworkCache.For(client).Find(new ArtworkCache.Key(item.Id, backdrop, ArtworkKind.Backdrop));
            if (image == null)
            {
                _ = ApplyFeatureArtAsync(cached, revision);
                image = await PosterCard.LoadImageAsync(client, item, ct, true);
            }
        }
        if (ct.IsCancellationRequested || revision != _artRevision) return;
        if (image == null && item.ImageTag != null)
        {
            if (cached == null) await ApplyFeatureArtAsync(null, revision);
            image = cached ?? await PosterCard.LoadImageAsync(client, item, ct);
        }
        if (ct.IsCancellationRequested || revision != _artRevision) return;
        await ApplyFeatureArtAsync(image, revision);
        if (ct.IsCancellationRequested || revision != _artRevision) return;
        if (SystemParameters.ClientAreaAnimation && Landscape.ImageSource != null)
            ArtLayer.BeginAnimation(OpacityProperty, new DoubleAnimation(.5, 1, TimeSpan.FromMilliseconds(210)));
    }

    private void UpdateFeatureProgress(MediaItem item)
    {
        FeatureLabel.Text = item.UserData?.Played == true ? "值得重温" : $"{DesktopIdentity.Current.Label}精选";
        PlayLabel.Text = item.Type == "Series" ? "播放剧集" : item.ResumeTicks > 0 ? "继续播放" : "立即播放";
        double position = item.Type == "Series" ? 0 : TimeSpan.FromTicks(item.ResumeTicks).TotalSeconds;
        FeatureProgress.ShowPosition(position, item.RunTimeTicks);
    }

    private void ChangeFeature(int index)
    {
        if (!SeriesFavorite.IsEnabled) return;
        _rotation.Stop();
        ShowFeature(index);
        _rotation.Start();
    }

    private void PrevFeature(object sender, RoutedEventArgs e) => ChangeFeature(_feature - 1);
    private void NextFeature(object sender, RoutedEventArgs e) => ChangeFeature(_feature + 1);
    private async void AllResume(object sender, RoutedEventArgs e) => await NavigateAsync(new View(Shelf.Resume, "继续观看"));
    private async void StartFeatured(object sender, RoutedEventArgs e)
    {
        if (_nextEpisode != null) await SelectAsync(_nextEpisode.Item, _nextEpisode, direct: true);
        else if (_features.Length > 0) await SelectAsync(_features[_feature], direct: true);
    }

    private async void OpenFeatured(object sender, RoutedEventArgs e)
    {
        if (_features.Length > 0) await SelectAsync(_features[_feature]);
    }
}
