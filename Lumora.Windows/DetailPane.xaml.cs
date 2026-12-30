using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Lumora.Windows.Playback;
using Lumora.Windows.Server;

namespace Lumora.Windows;

internal partial class DetailPane : UserControl, IDisposable
{
    private readonly CancellationTokenSource _requests = new();
    private readonly LibraryClient _client;
    private readonly int _posterWidth;
    private readonly Action<DetailPane> _play;
    private readonly Action<Exception> _error;
    private readonly Action _changed;
    private MediaTrack[] _tracks = [];
    internal MediaItem Item { get; private set; }
    internal double StartPosition { get; private set; }
    internal Source? SelectedSource { get; private set; }
    internal MediaTrack? SelectedAudio { get; private set; }
    internal MediaTrack? SelectedSubtitle { get; private set; }
    internal bool SubtitlesOff { get; private set; }

    internal DetailPane(LibraryClient client, MediaItem item, ImageSource? art, int posterWidth,
        Action<DetailPane> play, RoutedEventHandler open, Action<Exception> error, Action changed)
    {
        InitializeComponent();
        _client = client;
        Item = item;
        _posterWidth = posterWidth;
        _play = play;
        _error = error;
        _changed = changed;
        _open = open;
        ShowMetadata(item);
        Poster.ImageSource = art;
        if (CinemaBackdrop.Portrait(art)) DetailTint.Background = (Brush)FindResource("Panel");
        else Backdrop.ImageSource = art ?? (ImageSource)FindResource("Twilight");
        SizeChanged += (_, _) => ArrangePage();
        Description.SizeChanged += (_, args) => { if (args.WidthChanged) FitStory(); };
        Related.SizeChanged += (_, _) => ResizeRelated();
        _ = LoadImagesAsync(_requests.Token);
    }

    private readonly RoutedEventHandler _open;
    private Task<bool>? _fetch;
    internal bool HasDetails { get; private set; }
    internal bool FromBeginning { get; private set; }

    private void ShowMetadata(MediaItem item)
    {
        Item = item;
        NameLabel.Text = MissingName.Text = item.Name;
        NameLabel.ToolTip = item.Name;
        static void Optional(TextBlock label, string? text)
        {
            label.Text = text;
            label.Visibility = string.IsNullOrWhiteSpace(text) ? Visibility.Collapsed : Visibility.Visible;
        }
        Optional(Score, item.CommunityRating is > 0 ? $"★ {item.CommunityRating:0.0}" : null);
        Optional(Original, item.OriginalTitle != item.Name && !string.IsNullOrWhiteSpace(item.OriginalTitle)
            ? item.OriginalTitle : item.Taglines?.FirstOrDefault());
        Optional(Description, item.Overview);
        FitStory();
        ShowCredits(Directors, "Director", "导演", 3);
        ShowCredits(Cast, "Actor", "主演", 6);
        Credits.Visibility = Directors.Visibility == Visibility.Visible || Cast.Visibility == Visibility.Visible
            ? Visibility.Visible : Visibility.Collapsed;
        SelectVersion(item.DefaultSource);
    }

    internal void Prepare(bool refresh)
    {
        if (!refresh && Item.MediaSources != null)
        {
            HasDetails = true;
            if (Item.Type == "Movie") _ = LoadSuggestionsAsync(_requests.Token);
        }
        else _ = EnsureDetailsAsync();
    }

    internal Task<bool> EnsureDetailsAsync()
    {
        if (HasDetails) return Task.FromResult(true);
        if (_fetch is { IsCompleted: false }) return _fetch;
        return _fetch = LoadDetailsAsync(_requests.Token);
    }

    private async Task<bool> LoadDetailsAsync(CancellationToken ct)
    {
        RetrySource.Visibility = Visibility.Collapsed;
        SourceSummary.Text = "正在读取片源、音轨和字幕…";
        SourceLabels.Visibility = Visibility.Visible;
        SourceDetail.Visibility = DefinitionChip.Visibility = Visibility.Collapsed;
        ClearSourceChoices();
        ExpandedInfo.Visibility = Visibility.Collapsed;
        SourceArrow.Visibility = Visibility.Collapsed;
        SourceInfo.IsHitTestVisible = SourceInfo.Focusable = false;
        SourceOptions.Visibility = Visibility.Collapsed;
        Favorite.IsEnabled = false;
        try
        {
            var detail = await _client.PlaybackDetailsAsync(Item.Id, ct, fresh: true);
            if (ct.IsCancellationRequested) return false;
            ShowMetadata(detail);
            Favorite.IsEnabled = true;
            HasDetails = true;
            SourceOptions.Visibility = Visibility.Visible;
            if (Item.Type == "Movie") _ = LoadSuggestionsAsync(ct);
            return true;
        }
        catch (Exception ex)
        {
            if (!ct.IsCancellationRequested)
            {
                SourceSummary.Text = LibraryClient.Error(ex);
                SourceSummary.TextWrapping = TextWrapping.Wrap;
                RetrySource.Visibility = Visibility.Visible;
            }
            return false;
        }
    }

    private async void Retry(object sender, RoutedEventArgs e) => await EnsureDetailsAsync();

    private void ArrangePage()
    {
        double width = Math.Max(ActualWidth, 540);
        bool narrow = width < 855, low = ActualHeight < 670;
        double inset = narrow ? 24 : Math.Clamp(width * .038, 33, 68);
        Art.Height = Hero.MinHeight = Math.Clamp(ActualHeight * .565, low ? 360 : 415, 574);
        NameLabel.FontSize = low ? 35 : narrow ? 39 : Math.Clamp(width * .046, 42, 58);
        NameLabel.MaxHeight = Math.Ceiling(NameLabel.FontSize * 2.77);
        Copy.Margin = new Thickness(inset, low ? 74 : 90, inset, low ? 16 : 24);
        double space = width - inset * 2;
        Cover.Visibility = Visibility.Collapsed;
        if (Backdrop.ImageSource == null && Poster.ImageSource is BitmapSource image && CinemaBackdrop.Portrait(image))
        {
            // 优先保留横幅主体，没有横幅时才把原比例海报放到右侧。
            double ratio = (double)image.PixelWidth / image.PixelHeight;
            Cover.Height = Math.Min(Math.Min(390, Art.Height - 112), space * .31 / ratio);
            Cover.Width = Math.Round(Cover.Height * ratio);
            double right = Math.Max(inset, width * .205 - Cover.Width / 2);
            Cover.Margin = new Thickness(0, (Art.Height + 52 - Cover.Height) / 2, right, 0);
            Cover.Visibility = Visibility.Visible;
            space = width - inset - right - Cover.Width - 22;
        }
        Copy.MaxWidth = Math.Min(space, Math.Clamp(width * .52, narrow ? 420 : 520, 680));
        bool resume = Restart.Visibility == Visibility.Visible;
        double buttons = Copy.MaxWidth - (resume ? 56 : 0);
        LaterCaption.Visibility = buttons < 485 ? Visibility.Collapsed : Visibility.Visible;
        TogetherText.Visibility = buttons < 425 ? Visibility.Collapsed : Visibility.Visible;
        WatchText.Visibility = buttons < 590 ? Visibility.Collapsed : Visibility.Visible;
        RestartText.Visibility = buttons < 645 ? Visibility.Collapsed : Visibility.Visible;
        SaveText.Visibility = buttons < 540 ? Visibility.Collapsed : Visibility.Visible;
        Favorite.Padding = Restart.Padding = Watched.Padding = TogetherButton.Padding = new Thickness(14, 0, 14, 0);
        int playPad = buttons < 425 ? 14 : 23;
        Play.Padding = new Thickness(playPad, 0, playPad, 0);
        Actions.Margin = new Thickness(0, low || resume ? 15 : 23, 0, 0);
        Credits.Margin = new Thickness(1, low ? 7 : 14, 0, 0);
        StreamBar.Margin = new Thickness(inset, 0, inset, 0);
        More.Margin = new Thickness(inset - 6, low ? 20 : 29, inset - 6, 0);
        int controls = SourceOptions.Children.OfType<Button>().Count(b => b.Visibility == Visibility.Visible);
        bool separate = (controls == 3 && width < 853) || (controls >= 2 && width < 684);
        DockPanel.SetDock(SourceOptions, separate ? Dock.Bottom : Dock.Right);
        SourceOptions.Margin = separate ? new Thickness(0, 6, 0, 3) : new Thickness();
        double labelWidth = Math.Clamp((width - 2 * inset - (separate ? 36 : 305)) /
            Math.Max(1, controls) - 54, 65, 178);
        VersionName.MaxWidth = AudioName.MaxWidth = SubtitleName.MaxWidth = labelWidth;
    }

    private async Task LoadImagesAsync(CancellationToken ct)
    {
        var item = Item;
        if (item.BackdropImageTags is { Length: > 0 } &&
            await PosterCard.LoadImageAsync(_client, item, ct, true) is { } wide && !ct.IsCancellationRequested)
        {
            Backdrop.ImageSource = wide;
            DetailTint.Background = null;
            ArrangePage();
            return;
        }
        if (ct.IsCancellationRequested) return;
        if (Poster.ImageSource == null && item.ImageTag != null &&
            await PosterCard.LoadImageAsync(_client, item, ct) is { } poster && !ct.IsCancellationRequested)
            Poster.ImageSource = poster;
        if (ct.IsCancellationRequested || Poster.ImageSource is not BitmapSource bitmap) return;
        if (CinemaBackdrop.Portrait(bitmap))
        {
            var tint = await CinemaBackdrop.TintAsync(bitmap);
            if (ct.IsCancellationRequested) return;
            DetailTint.Background = tint;
            Backdrop.ImageSource = null;
        }
        else Backdrop.ImageSource = bitmap;
        ArrangePage();
    }

    private void ResizeRelated()
    {
        if (Related.ActualWidth < 100) return;
        var columns = Math.Max(3, (int)Math.Round(Related.ActualWidth / _posterWidth));
        if (Related.Children.Count == 6 && columns == 5 && Related.ActualWidth >= 855) columns = 6;
        foreach (var card in Related.Children.OfType<PosterCard>())
            card.Resize(Math.Floor(Related.ActualWidth / columns));
    }

    private void SelectVersion(Source? source)
    {
        SelectedSource = source;
        Meta.Text = source?.RunTimeTicks is > 0
            ? (Item with { RunTimeTicks = source.RunTimeTicks }).Metadata : Item.Metadata;
        Versions.Visibility = Item.MediaSources is { Length: > 1 } ? Visibility.Visible : Visibility.Collapsed;
        VersionName.Text = $"版本  {source?.Label}";
        VersionName.ToolTip = source?.Label;
        _tracks = new PlaybackTarget(Item, source).Streams;
        var video = _tracks.FirstOrDefault(s => s.Type == "Video");
        ShowQuality(video);
        var container = source?.Container?.TrimStart('.').ToUpperInvariant();
        var codec = string.IsNullOrWhiteSpace(video?.Codec) ? null : SignalOverview.CodecName(video.Codec);
        var parts = new List<string?> { container, codec };
        if (video is { Width: > 0, Height: > 0 }) parts.Add($"{video.Width} × {video.Height}");
        if (video?.BitDepth > 0) parts.Add($"{video.BitDepth} bit");
        if (SignalLabels.Range(video) is { } range) parts.Add(range);
        var surround = _tracks.Where(t => t.Type == "Audio").Select(t => SignalLabels.Audio(t.Codec, t.AudioHint))
            .Where(s => s != null && (s.StartsWith("Dolby") || s.StartsWith("DTS"))).Distinct().Take(2).ToArray();
        parts.AddRange(surround);
        if (source?.Bitrate > 0) parts.Add($"{source.Bitrate / 1e6:0.#} Mbps");
        int audioCount = _tracks.Count(t => t.Type == "Audio" && !t.IsExternal);
        int subtitleCount = _tracks.Count(t => t.Type == "Subtitle");
        if (audioCount > 0) parts.Add($"{audioCount} 条音轨");
        if (subtitleCount > 0) parts.Add($"{subtitleCount} 条字幕");
        Technical.Text = string.Join("   ·   ", parts.Where(p => !string.IsNullOrWhiteSpace(p)));
        if (Technical.Text == "") Technical.Text = source?.Label ?? "原画播放";
        Definition.Text = PlayerView.PictureLabel(video?.Width ?? 0, video?.Height ?? 0);
        DefinitionChip.Visibility = Visibility.Visible;
        var summary = new[] { container, codec, video?.BitDepth > 0 ? $"{video.BitDepth} bit" : null, surround.FirstOrDefault() };
        SourceSummary.Text = string.Join("   ·   ", summary.Where(p => !string.IsNullOrWhiteSpace(p)));
        if (SourceSummary.Text.Length == 0) SourceSummary.Text = source?.Label ?? "原画播放";
        SourceDetail.Text = string.Join("   ·   ", new[] { Item.MediaSources is { Length: > 1 } list ? $"{list.Length} 个版本" : null,
            audioCount > 0 ? $"{audioCount} 条音轨" : null, subtitleCount > 0 ? $"{subtitleCount} 条字幕" : null }
            .Where(p => p != null));
        SourceDetail.Visibility = SourceDetail.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        SourceSummary.TextWrapping = TextWrapping.NoWrap;
        SourceLabels.Visibility = Visibility.Visible;
        ClearSourceChoices();
        ExpandedInfo.Visibility = Visibility.Collapsed;
        SourceInfo.IsHitTestVisible = SourceInfo.Focusable = Technical.Text != "原画播放" || SourceDetail.Text.Length > 0;
        SourceInfo.ToolTip = "展看片源参数";
        SourceArrow.Text = "\uE70D";
        SourceArrow.Visibility = SourceInfo.IsHitTestVisible ? Visibility.Visible : Visibility.Collapsed;
        Audio.Visibility = audioCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        SelectTrack(true, null);
        SelectTrack(false, null);
        UpdateProgress(Item.UserData);
    }

    internal void RestorePlayedVersion(PlaybackTarget target)
    {
        if (target.Item.Id != Item.Id || SelectedSource?.Identity(Item.Id) == (target.ItemId, target.SourceId)) return;
        if (Item.MediaSources?.FirstOrDefault(v => v.Identity(Item.Id) == (target.ItemId, target.SourceId)) is { } source)
            SelectVersion(source);
    }

    private void ToggleSourceInfo(object sender, RoutedEventArgs e)
    {
        bool expand = ExpandedInfo.Visibility == Visibility.Collapsed;
        ExpandedInfo.Visibility = expand ? Visibility.Visible : Visibility.Collapsed;
        SourceInfo.ToolTip = expand ? "收起片源参数" : "展看片源参数";
        SourceArrow.Text = expand ? "\uE70E" : "\uE70D";
        SourceLabels.Visibility = expand ? Visibility.Collapsed : Visibility.Visible;
        if (expand) ShowSourceChoices(); else ClearSourceChoices();
    }

    internal void UpdateProgress(WatchState? state)
    {
        Item = Item with { UserData = state };
        UpdateFavorite();
        // 短剪辑可能容不下同组长版的续播点。先保留原始位置，再按当前选中的版本判断。
        var ticks = SelectedSource?.RunTimeTicks is > 0 ? state?.PlaybackPositionTicks ?? 0 : Item.ResumeTicks;
        var seconds = TimeSpan.FromTicks(ticks).TotalSeconds;
        StartPosition = SelectedSource?.ResumeAt(seconds) ?? seconds;
        Restart.Visibility = StartPosition > 0 ? Visibility.Visible : Visibility.Collapsed;
        WatchedProgress.ShowPosition(StartPosition, SelectedSource?.RunTimeTicks is > 0 ?
            SelectedSource.RunTimeTicks : Item.RunTimeTicks, remaining: true);
        PlayText.Text = StartPosition > 0 ? "继续播放" : "立即播放";
        bool played = state?.Played == true;
        WatchIcon.Text = played ? "\uE73E" : "\uECCA";
        WatchIcon.Foreground = played ? (Brush)FindResource("Accent") : Brushes.White;
        WatchText.Text = played ? "已看" : "未看";
        Watched.ToolTip = played ? "标为未看" : "标为已看";
        Watched.Visibility = Item.Type is "Movie" or "Video" or "Episode" ? Visibility.Visible : Visibility.Collapsed;
        if (IsLoaded) ArrangePage();
    }

    private static string TrackName(MediaTrack? track)
    {
        if (track == null) return "自动";
        if (string.IsNullOrWhiteSpace(track.DisplayTitle)) return TrackCaption(track, track.Type == "Audio");
        return track.IsExternal && !track.DisplayTitle.Contains("外挂", StringComparison.Ordinal)
            ? $"外挂  ·  {track.DisplayTitle}" : track.DisplayTitle;
    }

    private void SelectTrack(bool audio, MediaTrack? track, bool off = false)
    {
        if (audio) SelectedAudio = track;
        else { SelectedSubtitle = track; SubtitlesOff = off; }
        var label = audio ? AudioName : SubtitleName;
        var text = off ? "关闭" : track == null ? "自动" : TrackCaption(track, audio);
        label.Text = (audio ? "音轨" : "字幕") + "  " + text;
        label.ToolTip = off ? "关闭字幕" : TrackName(track);
        if (ExpandedInfo.Visibility == Visibility.Visible)
        {
            if (track != null && !_choices.Any(pair => ReferenceEquals(pair.Choice.Tag, track))) ShowSourceChoices();
            else RefreshSourceChoices();
        }
    }

    private void ChooseTrack(object sender, RoutedEventArgs e) => TrackMenu((Button)sender).IsOpen = true;

    internal ContextMenu TrackMenu(Button sender)
    {
        var source = SelectedSource;
        bool audio = sender == Audio;
        var current = audio ? SelectedAudio : SelectedSubtitle;
        var menu = new ContextMenu { PlacementTarget = sender, Placement = PlacementMode.Bottom };
        void Option(MediaTrack? track, bool off = false)
        {
            var entry = new MenuItem { Header = off ? "关闭字幕" : TrackName(track),
                IsChecked = track == current && (audio || off == SubtitlesOff) };
            entry.Click += (_, _) =>
            {
                if (!_requests.IsCancellationRequested && ReferenceEquals(source, SelectedSource))
                    SelectTrack(audio, track, off);
            };
            menu.Items.Add(entry);
        }
        Option(null);
        if (!audio) Option(null, true);
        foreach (var track in SelectableTracks(audio)) Option(track);
        return menu;
    }

    private void ChooseVersion(object sender, RoutedEventArgs e)
    {
        var original = SelectedSource;
        var menu = new ContextMenu { PlacementTarget = Versions, Placement = PlacementMode.Bottom };
        foreach (var version in Item.MediaSources ?? [])
        {
            var entry = new MenuItem { Header = version.Label, IsChecked = SelectedSource == version };
            entry.Click += (_, _) =>
            {
                if (_requests.IsCancellationRequested || !ReferenceEquals(original, SelectedSource) ||
                    ReferenceEquals(original, version)) return;
                bool expanded = ExpandedInfo.IsVisible;
                SelectVersion(version);
                if (expanded) ToggleSourceInfo(SourceInfo, new RoutedEventArgs());
            };
            menu.Items.Add(entry);
        }
        menu.IsOpen = true;
    }

    private void Start(object sender, RoutedEventArgs e)
    {
        FromBeginning = sender == Restart;
        _play(this);
        FromBeginning = false;
    }

    private void UpdateFavorite()
    {
        bool saved = Item.UserData?.IsFavorite == true;
        Heart.Text = saved ? "\uEB52" : "\uEB51";
        Heart.Foreground = saved ? (Brush)FindResource("Accent") : Brushes.White;
        SaveText.Text = saved ? "已收藏" : "收藏";
        Favorite.ToolTip = saved ? "取消收藏" : "添加到我的收藏";
    }

    private async void ToggleFavorite(object sender, RoutedEventArgs e)
    {
        Actions.IsEnabled = false;
        var ct = _requests.Token;
        var state = Item.UserData ?? new WatchState(0, false, false);
        try
        {
            await _client.FavoriteAsync(Item.Id, !state.IsFavorite, ct);
            if (ct.IsCancellationRequested) return;
            Item = Item with { UserData = (Item.UserData ?? state) with { IsFavorite = !state.IsFavorite } };
            _changed();
            UpdateFavorite();
        }
        catch (Exception ex) { if (!ct.IsCancellationRequested) _error(ex); }
        finally { Actions.IsEnabled = true; }
    }

    public void Dispose()
    {
        CancelWorks();
        _requests.Cancel();
        _requests.Dispose();
    }
}
