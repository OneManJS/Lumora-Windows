using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Lumora.Windows.Server;

namespace Lumora.Windows;

internal enum PosterKind { Normal, Episode, Resume, EpisodeResult, SingleEpisodeResult, SeriesPick }

internal sealed partial class PosterCard : Button
{
    public MediaItem Item { get; private set; }
    private readonly TextBlock _heart = new() { Text = "\uEB52", FontFamily = new FontFamily("Segoe MDL2 Assets"),
        Foreground = Brushes.LightPink, Margin = new Thickness(10), FontSize = 17 };
    public Image Image { get; } = new() { Stretch = Stretch.UniformToFill };
    private readonly StackPanel _fallback = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12) };
    private readonly Grid _cover = new() { ClipToBounds = true };
    private readonly PosterKind _kind;
    private bool _episode => _kind == PosterKind.Episode;
    private bool _resume => _kind == PosterKind.Resume;
    private bool EpisodeResult => _kind is PosterKind.EpisodeResult or PosterKind.SingleEpisodeResult;
    private bool SingleResult => _kind == PosterKind.SingleEpisodeResult && !_list;
    private bool _list;
    private bool? _renderedList, _sizedList;
    private Border? _duration, _rank;
    private readonly bool _defer;
    private ProgressBar? _progress;
    private Border? _badge;
    private TextBlock? _quickLabel;
    internal Button? QuickPlay { get; }
    internal Button? EpisodeDetails { get; private set; }
    internal Button? QuickMenu { get; }
    internal StackPanel? ListTools { get; set; }
    internal TextBlock? Ordinal { get; set; }

    public PosterCard(MediaItem item, RoutedEventHandler open, PosterKind kind = PosterKind.Normal, bool list = false,
        Func<PosterCard, Task>? quick = null, RoutedEventHandler? episodeDetails = null, bool defer = false)
    {
        _kind = kind;
        _list = list;
        _defer = defer;
        if (defer)
        {
            Template = null;
            GotKeyboardFocus += (_, _) => Reveal();
        }
        Style = (Style)FindResource(typeof(Button));
        Item = item;
        ToolTip = _episode ? $"点击播放　{item.Name}" : item.Name;
        Click += (sender, args) => { if (args.OriginalSource == this) open(this, args); };
        Padding = new Thickness(5);
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Top;
        Margin = new Thickness(0, 0, 0, 12);
        _cover.Background = CoverIllustration.For(item.Name);
        if (!_episode && !EpisodeResult)
        {
            _fallback.VerticalAlignment = VerticalAlignment.Bottom;
            _fallback.Margin = new Thickness(8, 0, 8, 21);
        }
        _cover.Children.Add(_fallback);
        _fallback.Children.Add(new TextBlock
        {
            Text = item.Name, FontSize = 17, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxHeight = 68
        });
        _cover.Children.Add(Image);
        _cover.Children.Add(_heart);
        UpdateFavorite(item);
        if ((_episode || EpisodeResult) && item.RunTimeTicks is > 0)
        {
            _cover.Children.Add(_duration = new Border { CornerRadius = new CornerRadius(5),
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
                Background = new SolidColorBrush(Color.FromArgb(184, 12, 12, 22)), Margin = new Thickness(10),
                Padding = new Thickness(7, 3, 7, 3), Child = new TextBlock { FontSize = 12,
                    Text = Playback.PlayerView.Clock(TimeSpan.FromTicks(item.RunTimeTicks.Value).TotalSeconds) } });
        }
        UpdateBadge();
        if (item.UserData != null) UpdateProgress(item.UserData);
        if (quick != null && item.Type != "Season")
        {
            var play = QuickPlay = new Button
            {
                Style = (Style)FindResource("PlayAction"), Padding = new Thickness(), ToolTip = PlayTip(item)
            };
            play.Click += async (_, e) => { e.Handled = true; await quick(this); };
            QuickMenu = new Button
            {
                Style = (Style)FindResource("RoundButton"), Width = 32, Height = 32, Padding = new Thickness(),
                Margin = new Thickness(8), HorizontalAlignment = HorizontalAlignment.Right,
                FontFamily = new FontFamily("Segoe MDL2 Assets"), Content = "\uE712", FontSize = 15, ToolTip = "更多操作（右键）"
            };
            System.Windows.Automation.AutomationProperties.SetName(play, $"播放 {item.Name}");
            System.Windows.Automation.AutomationProperties.SetName(QuickMenu, $"{item.Name} 的更多操作");
        }
        if (!defer) BuildLayout(episodeDetails);
    }

    // 切换时每个条目仍使用原来的封面、播放按钮和事件。屏外条目只记录目标布局。
    internal void ChangeLayout(bool list)
    {
        if (_list == list) return;
        _list = list;
        if (!_defer) BuildLayout();
        else if (Content is FrameworkElement body)
        {
            // 沿用已排版的外层按钮，避免切换时集中销毁几十套 WPF 模板。
            body.Visibility = _renderedList == list ? Visibility.Visible : Visibility.Collapsed;
            InvalidateVisual();
        }
    }

    private void BuildLayout(RoutedEventHandler? episodeDetails = null)
    {
        if (_renderedList == _list) return;
        _renderedList = _list;
        if (_kind == PosterKind.SeriesPick && QuickPlay != null && QuickMenu != null)
        {
            BuildSeriesPick(QuickPlay, QuickMenu);
            return;
        }
        if (_resume && QuickPlay != null && QuickMenu != null)
        {
            BuildResume(QuickPlay, QuickMenu);
            return;
        }
        var row = new StackPanel();
        var item = Item;
        bool list = _list, episode = _episode;
        if (_cover.Parent is Panel parent) parent.Children.Remove(_cover);
        Background = list ? (Brush)FindResource("Panel") : Brushes.Transparent;
        _cover.Width = list ? ListCoverWidth : double.NaN;
        _resultArt = null;
        _remaining = null;
        if (QuickPlay is { } play && QuickMenu is { } menu)
        {
            if (play.Parent is Panel oldButtons) oldButtons.Children.Clear();
            menu.Background = list ? Brushes.Transparent : new SolidColorBrush(Color.FromArgb(217, 21, 21, 29));
            menu.VerticalAlignment = list ? VerticalAlignment.Center : VerticalAlignment.Top;
            if (list || SingleResult)
            {
                HideOverlay();
                play.Width = play.Height = double.NaN;
                var label = new StackPanel { Orientation = Orientation.Horizontal };
                label.Children.Add(new TextBlock { Text = "\uE768", FontFamily = new FontFamily("Segoe MDL2 Assets"),
                    FontSize = 13, VerticalAlignment = VerticalAlignment.Center });
                _quickLabel = new TextBlock { FontSize = 14, Text = item.ResumeTicks > 0 ? "继续" : "播放",
                    Margin = new Thickness(7, 0, 0, 0) };
                label.Children.Add(_quickLabel);
                play.Content = label;
                play.Background = (Brush)FindResource("Selected");
                play.Foreground = (Brush)FindResource("Accent");
                play.Padding = new Thickness(17, 9, 17, 9);
                if (Ordinal != null && ListTools != null)
                {
                    BuildLaterRow(play, menu, Ordinal, ListTools);
                    return;
                }
                if (SingleResult)
                {
                    BuildSingleEpisode(play, menu);
                    return;
                }
            }
            else
            {
                play.ClearValue(BackgroundProperty);
                play.ClearValue(ForegroundProperty);
                play.Padding = new Thickness();
                _quickLabel = null;
                AddHover(play, menu);
            }
        }
        if (list)
        {
            var line = new DockPanel();
            line.Children.Add(_cover);
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 0, 7, 0),
                VerticalAlignment = VerticalAlignment.Center };
            if (QuickPlay != null) actions.Children.Add(QuickPlay);
            if (QuickMenu != null) actions.Children.Add(QuickMenu);
            DockPanel.SetDock(actions, Dock.Right);
            line.Children.Add(actions);
            line.Children.Add(row);
            row.Margin = new Thickness(21, 0, 4, 0);
            row.VerticalAlignment = VerticalAlignment.Center;
            Content = line;
        }
        else
        {
            row.Children.Add(_cover);
            Content = row;
        }
        var title = episode && item.IndexNumber is int number ? $"第 {number} 集　{item.Name}" : item.Name;
        var headline = new DockPanel { Margin = new Thickness(1, 9, 0, 3) };
        if (episode && episodeDetails != null)
        {
            EpisodeDetails = new Button
            {
                Content = "详情", Foreground = (Brush)FindResource("Quiet"), FontSize = 12, Background = Brushes.Transparent,
                Padding = new Thickness(7, 4, 7, 4), Margin = new Thickness(7, 0, 0, 0), ToolTip = "简介、版本、音轨与字幕"
            };
            DockPanel.SetDock(EpisodeDetails, Dock.Right);
            EpisodeDetails.Click += (_, args) => { args.Handled = true; episodeDetails(this, args); };
            headline.Children.Add(EpisodeDetails);
        }
        headline.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold,
            FontSize = list ? 19 : 16, VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis });
        row.Children.Add(headline);
        var caption = new DockPanel { Margin = new Thickness(1, 0, 1, 0) };
        if (!episode && item.CommunityRating is > 0)
        {
            var score = new TextBlock
            {
                Text = $"★ {item.CommunityRating:0.0}", Foreground = (Brush)FindResource("Gold"),
                FontSize = 13, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(5, 0, 0, 0)
            };
            DockPanel.SetDock(score, Dock.Right);
            caption.Children.Add(score);
        }
        row.Children.Add(caption);
        caption.Children.Add(new TextBlock { Text = episode ? item.Overview : EpisodeResult ? EpisodeLabel(item) :
            list ? item.Metadata : item.Caption, FontSize = 13,
            TextWrapping = episode ? TextWrapping.Wrap : TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis,
            LineHeight = episode ? 21 : double.NaN, MaxHeight = episode ? 42 : double.PositiveInfinity,
            Foreground = (Brush)FindResource("Quiet") });
        if (list && !string.IsNullOrWhiteSpace(item.Overview))
            row.Children.Add(new TextBlock { Text = item.Overview, Foreground = Brushes.Gainsboro, Margin = new Thickness(0, 12, 0, 5),
                TextWrapping = TextWrapping.Wrap, LineHeight = 22, MaxHeight = 44, TextTrimming = TextTrimming.CharacterEllipsis });
    }

    internal bool Revealed => _renderedList == _list;

    internal void Reveal()
    {
        if (Revealed) return;
        BuildLayout();
        if (Template == null) ClearValue(TemplateProperty);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawing)
    {
        base.OnRender(drawing);
        if (Revealed || ActualWidth < 24 || ActualHeight < 24 || !double.IsFinite(_cover.Height)) return;
        var brush = (Brush)FindResource("Panel");
        drawing.DrawRoundedRectangle(brush, null, new Rect(6, 6, ActualWidth - 12, _cover.Height), 9, 9);
        if (!_list && !_resume)
            drawing.DrawRoundedRectangle(brush, null, new Rect(6, _cover.Height + 17, ActualWidth * .65, 14), 3, 3);
    }

    internal void SetPoster(ImageSource? source)
    {
        Image.Source = source;
        if (_resumeTint != null) _resumeTint.ImageSource = source;
        if (_resultArt != null) _resultArt.ImageSource = source;
        SetSeriesLight(source);
        _fallback.Visibility = source == null ? Visibility.Visible : Visibility.Collapsed;
    }


    private void UpdateBadge()
    {
        var played = Item.UserData?.Played == true;
        if (!played && (!_episode || Item.CommunityRating is not > 0))
        {
            if (_badge != null) _badge.Visibility = Visibility.Collapsed;
            return;
        }
        if (_badge == null)
        {
            _badge = new Border { CornerRadius = new CornerRadius(6), IsHitTestVisible = false,
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
                Background = new SolidColorBrush(Color.FromArgb(210, 14, 16, 24)), Margin = new Thickness(8),
                Padding = new Thickness(7, 3, 7, 3), Child = new TextBlock { FontSize = 12 } };
            _cover.Children.Add(_badge);
        }
        _badge.Visibility = OverlayActive ? Visibility.Collapsed : Visibility.Visible;
        var badge = (TextBlock)_badge.Child;
        badge.Text = played ? "✓ 已看" : $"★ {Item.CommunityRating:0.0}";
        badge.Foreground = played ? (Brush)FindResource("Accent") : (Brush)FindResource("Gold");
    }

    private static string PlayTip(MediaItem item) => item.Type == "Series" ? "续播或从正片开始" :
        item.ResumeTicks > 0 ? $"从 {Playback.PlayerView.Clock(TimeSpan.FromTicks(item.ResumeTicks).TotalSeconds)} 继续" : "立即播放";

    internal void UpdateProgress(WatchState saved)
    {
        var changed = Item.UserData?.Played != saved.Played;
        Item = Item with { UserData = saved };
        if (changed) UpdateBadge();
        UpdateOverlayText();
        if (QuickPlay != null) QuickPlay.ToolTip = PlayTip(Item);
        if (_resume) { UpdateResumeMeter(); return; }
        if (_quickLabel != null) _quickLabel.Text = Item.ResumeTicks > 0 ? "继续" : "播放";
        UpdateRemaining();
        UpdateLaterTime();
        if (_progress == null && Item.Progress > 0)
        {
            _progress = new ProgressBar { Height = 4, Maximum = 1, IsHitTestVisible = false,
                Foreground = (Brush)FindResource("Accent"), Background = Brushes.Black,
                BorderThickness = new Thickness(0), VerticalAlignment = VerticalAlignment.Bottom };
            Panel.SetZIndex(_progress, 2);
            _cover.Children.Add(_progress);
        }
        if (_progress == null) return;
        _progress.Value = Item.Progress;
        _progress.Visibility = Item.Progress > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    internal void UpdateFavorite(MediaItem updated)
    {
        Item = updated;
        _heart.Visibility = updated.UserData?.IsFavorite == true ? Visibility.Visible : Visibility.Collapsed;
    }

    internal void SetRank(int rank)
    {
        // 排名贴在海报上沿，保留下方的片名与续播位置。
        var fill = rank switch
        {
            1 => (Brush)FindResource("ActionFill"),
            2 => new LinearGradientBrush(Color.FromRgb(246, 250, 255), Color.FromRgb(169, 190, 218), 35),
            3 => new LinearGradientBrush(Color.FromRgb(255, 223, 191), Color.FromRgb(219, 149, 107), 35),
            _ => new SolidColorBrush(Color.FromArgb(201, 13, 15, 26))
        };
        var label = new TextBlock { Text = $"{rank:00}", FontFamily = new FontFamily("Segoe UI"),
            FontWeight = FontWeights.Black, FontStyle = FontStyles.Italic, FontSize = 19,
            Foreground = rank <= 3 ? (Brush)FindResource("OnAccent") : Brushes.White };
        _cover.Children.Add(_rank = new Border { Child = label, IsHitTestVisible = false, CornerRadius = new CornerRadius(0, 0, 12, 0),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            Background = fill, Padding = new Thickness(9, 1, 11, 4) });
        _heart.Margin = new Thickness(10, 40, 10, 10);
        System.Windows.Automation.AutomationProperties.SetName(this, $"电影高分榜第 {rank} 名，{Item.Name}");
    }

    private double ListCoverWidth => EpisodeResult ? 208 : Ordinal != null ? LaterImageWidth : 94;

    public void Resize(double width)
    {
        if (Width == width && _sizedList == _list) return;
        _sizedList = _list;
        Width = width;
        if (_kind == PosterKind.SeriesPick && _seriesText != null) { SizeSeriesPick(width); return; }
        var w = _resume ? ResumeCoverWidth : _list ? ListCoverWidth :
            SingleResult ? Math.Clamp(Math.Floor(width * .44), 244, 500) : width - 12;
        if (SingleResult) _cover.Width = w;
        _cover.Height = Ordinal != null ? LaterArtHeight : Math.Round(w * (_episode || EpisodeResult ? 9.0 / 16 : 1.48));
        if (Ordinal != null) ResizeLater();
        _cover.Clip = new RectangleGeometry(new Rect(0, 0, w, _cover.Height), 12, 12);
        // 屏外按钮只占用布局尺寸，不让长目录在首帧为每个标题、封面和操作按钮生成模板。
        if (_defer) Height = _cover.Height + (_resume ? 36 : Ordinal != null ? 20 : _list ? 12 : 66);
    }

    // 整行单集可显示 500 像素宽的剧照。短暂复用建议列表的缩略图，等大图解码完成再替换。
    internal ArtworkKind CatalogArt => _kind == PosterKind.SingleEpisodeResult ? ArtworkKind.Still : ArtworkKind.Poster;
    internal bool NeedsArt => Image.Source == null || CatalogArt == ArtworkKind.Still &&
        Image.Source is BitmapSource bitmap && bitmap.PixelWidth < PosterData.Width(ArtworkKind.Still);

    public static Task<BitmapSource?> LoadImageAsync(LibraryClient client, MediaItem item, CancellationToken ct,
        bool backdrop = false) => ArtworkCache.For(client).LoadAsync(client, item,
            backdrop ? ArtworkKind.Backdrop : ArtworkKind.Poster, ct);
}
