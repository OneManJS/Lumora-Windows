using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Lumora.Windows.Server;

namespace Lumora.Windows.Playback;

internal partial class PlayerView
{
    private bool _numberQueue;
    private View? _seasonList;
    private CancellationTokenSource? _queueRequest;

    private void QueueVisibilityChanged(object sender, DependencyPropertyChangedEventArgs args)
    {
        if (args.NewValue is true) return;
        if (IsLocal) CloseFileSearch();
        CancelQueueRequests();
        ClearQueueCovers();
    }

    private void CancelQueueRequests()
    {
        _queueRequest?.Cancel();
        _queueRequest = null;
    }

    private void LocatePlaying(object sender, RoutedEventArgs e)
    {
        if (IsLocal)
        {
            LocalFinder?.Reset();
            RenderFiles(FileIndex);
            Focus();
            return;
        }
        if (PlayingPage == null || _switching || RoomLocked) return;
        _panelRevision++;
        RenderEpisodes(PlayingPage);
    }

    private void ToggleQueueStyle(object sender, RoutedEventArgs e)
    {
        if (IsLocal) { ToggleFileSearch(); return; }
        if (_visiblePage == null || _switching || RoomLocked || _seasonList != null || FromLater) return;
        _numberQueue = !_numberQueue;
        RenderEpisodes(_visiblePage);
    }

    private void ChooseSeason(object sender, RoutedEventArgs e)
    {
        if (PlayingPage?.View.Id is not { } id || _switching || RoomLocked) return;
        if (_seasonList != null && _visiblePage != null) { RenderEpisodes(_visiblePage); return; }
        LoadQueuePage(new View(Shelf.Seasons, "选择季", id));
    }

    private void TurnEpisodes(object sender, RoutedEventArgs e)
    {
        if (IsLocal) { TurnFilePage(sender == Earlier ? -1 : 1); return; }
        if (_visiblePage == null || _switching || _stopping || RoomLocked || FromLater) return;
        var view = _seasonList ?? _visiblePage.View;
        int offset = Math.Max(0, view.Offset + (sender == Earlier ? -1 : 1) * LibraryClient.PageSize);
        LoadQueuePage(view with { Offset = offset });
    }

    private async void LoadQueuePage(View view)
    {
        if (_switching || RoomLocked || _stopping || _client == null || PlayingPage == null ||
            view.Id != PlayingPage.View.Id) return;
        CancelQueueRequests();
        int revision = ++_panelRevision;
        using var request = _queueRequest = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        EpisodePager.IsEnabled = EpisodeScroller.IsEnabled = ShowSeasons.IsEnabled = CompactQueue.IsEnabled = false;
        EpisodeHint.Visibility = Visibility.Visible;
        EpisodeHint.Text = view.Shelf == Shelf.Seasons ? "正在读取季…" : "正在读取剧集…";
        try
        {
            // 打开换季面板才读取当前一页季。查看其它季不会更改连播队列，选中具体单集后才切换。
            var response = await _client.BrowseAsync(view, request.Token);
            if (request.IsCancellationRequested || revision != _panelRevision || _stopping || _switching) return;
            if (RoomLocked) throw new LibraryException("请等待房间恢复连接。");
            bool seasons = view.Shelf == Shelf.Seasons;
            var rows = response.Items.Take(LibraryClient.PageSize).Where(item =>
                (item.SeriesId == null || item.SeriesId == view.Id) &&
                (seasons ? item.Type == "Season" : item.Type == "Episode" &&
                    (item.SeasonId == null || item.SeasonId == view.Season))).ToArray();
            if (rows.Length == 0)
                throw new LibraryException(seasons ? "当前没有可选的季。" : "这一季暂无可播放的剧集。");
            var more = response.Items.Length > LibraryClient.PageSize;
            if (seasons) RenderSeasons(view, rows, more);
            else RenderEpisodes(new SeasonPage(view, rows, more));
        }
        catch (Exception ex)
        {
            if (!request.IsCancellationRequested && revision == _panelRevision && !_stopping)
                EpisodeHint.Text = LibraryClient.Error(ex);
        }
        finally
        {
            if (request == _queueRequest)
            {
                _queueRequest = null;
                EpisodePager.IsEnabled = EpisodeScroller.IsEnabled = ShowSeasons.IsEnabled = true;
                CompactQueue.IsEnabled = _seasonList == null;
            }
        }
    }

    private void PrepareQueue(View view, bool more, bool seasons)
    {
        CancelQueueRequests();
        ClearQueueCovers();
        _seasonList = seasons ? view : null;
        EpisodeRows.Children.Clear();
        QueueNumbers.Children.Clear();
        EpisodeScroller.ScrollToTop();
        EpisodeHint.Visibility = Visibility.Collapsed;
        bool grid = !seasons && _numberQueue;
        QueueNumbers.Visibility = grid ? Visibility.Visible : Visibility.Collapsed;
        EpisodeRows.Visibility = grid ? Visibility.Collapsed : Visibility.Visible;
        CompactQueue.Content = grid ? "\uE8FD" : "\uE80A";
        CompactQueue.ToolTip = grid ? "查看剧照和播放进度" : "切换数字选集";
        CompactQueue.IsEnabled = !seasons;
        AutoRow.Visibility = seasons ? Visibility.Collapsed : Visibility.Visible;
        Earlier.IsEnabled = view.Offset > 0;
        Later.IsEnabled = more;
        EpisodePager.IsEnabled = EpisodeScroller.IsEnabled = true;
        ShowSeasons.IsEnabled = !string.IsNullOrEmpty(view.Id);
        EpisodePager.Visibility = view.Offset > 0 || more ? Visibility.Visible : Visibility.Collapsed;
        PageLabel.Text = $"第 {view.Offset / LibraryClient.PageSize + 1} 页";
    }

    private void RenderSeasons(View view, MediaItem[] seasons, bool more)
    {
        PrepareQueue(view, more, true);
        SeasonName.Text = "返回选集";
        foreach (var season in seasons)
        {
            bool current = PlayingPage?.View.Season == season.Id;
            var row = new DockPanel();
            var label = new TextBlock { Text = current ? "正在播放" : "选集  ›", FontSize = 12,
                Foreground = (Brush)FindResource(current ? "Accent" : "Quiet"), VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(label, Dock.Right);
            row.Children.Add(label);
            row.Children.Add(new TextBlock { Text = season.Name, TextTrimming = TextTrimming.CharacterEllipsis });
            var button = new Button { Tag = season.Id, Content = row, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Margin = new Thickness(0, 3, 0, 3), Background = (Brush)FindResource(current ? "Selected" : "Panel") };
            button.Click += (_, _) =>
            {
                if (current) LocatePlaying(this, new RoutedEventArgs());
                else LoadQueuePage(new View(Shelf.Episodes, season.Name, view.Id, season.Id));
            };
            EpisodeRows.Children.Add(button);
        }
    }

    private void RenderEpisodes(SeasonPage page)
    {
        _visiblePage = page;
        PrepareQueue(page.View, page.HasMore, false);
        var series = _target!.Item;
        SeasonTitle.Text = series.SeriesName ?? series.Name;
        if (page.IsLater)
        {
            PanelTitle.Text = "稍后看";
            SeasonTitle.Text = $"正在播放   {page.IndexOf(series.Id) + 1} / {page.Items.Length}";
            SeasonTitle.ToolTip = "本次按打开时的清单顺序播放";
        }
        SeasonName.Text = page.Items.FirstOrDefault()?.ParentIndexNumber is int n
            ? n == 0 ? "特别篇" : $"第 {n} 季" : page.View.Title;
        foreach (var item in page.Items)
        {
            bool current = item.Id == CurrentId;
            string state = current ? "正在播放" : _seen.GetValueOrDefault(item.Id) ??
                (item.ResumeTicks > 0 ? $"上次看到 {Clock(TimeSpan.FromTicks(item.ResumeTicks).TotalSeconds)}" :
                item.UserData?.Played == true ? "已看" : item.RunTimeTicks > 0
                    ? Clock(TimeSpan.FromTicks(item.RunTimeTicks.Value).TotalSeconds) : "未看");
            var button = new Button
            {
                Tag = item.Id, Content = QueueContent(item, current, state),
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Background = current ? (Brush)FindResource("Selected") :
                    _numberQueue ? (Brush)FindResource("Panel") : Brushes.Transparent,
                BorderBrush = current ? (Brush)FindResource("DrawerOutline") : Brushes.Transparent,
                Foreground = current ? (Brush)FindResource("Accent") : Brushes.White,
                Padding = _numberQueue ? new Thickness(3, 11, 3, 11) : new Thickness(8),
                Margin = _numberQueue ? new Thickness(3) : new Thickness(1, 3, 1, 3),
                ToolTip = $"{item.Name}  ·  {state}"
            };
            string name = page.IsLater ? $"第 {page.IndexOf(item.Id) + 1} 项" : $"第 {item.IndexNumber} 集";
            System.Windows.Automation.AutomationProperties.SetName(button, $"{name}，{item.Name}，{state}");
            if (!current) button.Click += (_, _) => RequestEpisode(0, page, item);
            else button.Loaded += (_, _) => button.BringIntoView();
            (_numberQueue ? QueueNumbers.Children : EpisodeRows.Children).Add(button);
        }
        if (!_numberQueue) _ = Dispatcher.InvokeAsync(LoadVisibleCovers, System.Windows.Threading.DispatcherPriority.Background);
    }
}
