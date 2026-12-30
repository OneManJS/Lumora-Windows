using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Lumora.Windows.Server;

namespace Lumora.Windows;

public partial class MainWindow
{
    private readonly DispatcherTimer _rotation = new() { Interval = TimeSpan.FromSeconds(12) };
    private bool? _collapsed;
    private bool IsList => _view.Shelf == Shelf.Later || _browse.IsList(_view);

    private void ConfigureShell()
    {
        LoadViewerSettings();
        ReadBrowserSettings();
        _motion = new CatalogScrolling(ListScroll);
        Cards.IsVisibleChanged += (_, _) => { if (Cards.IsVisible) _listArt?.Update(); };
        Discovery.IsVisibleChanged += (_, _) => UpdateHeaderBackground();
        _noticeTimer.Tick += (_, _) => ShowNotice("");
        _resumeUndoTimer.Tick += (_, _) => ClearResumeUndo();
        StateChanged += (_, _) => RefreshWindowFrame();
        SearchBox.TextChanged += SearchChanged;
        Deactivated += (_, _) => CloseHints();
        SizeChanged += (_, _) => AdaptShell();
        ListScroll.ScrollChanged += (_, e) =>
        {
            if (e.OriginalSource != ListScroll) return;
            _listArt?.Update();
            if (e.ViewportWidthChange != 0) ResizeCards();
            if (e.VerticalChange != 0)
            {
                UpdateHeaderBackground();
                ContinueOnScroll(e);
            }
        };
        _rotation.Tick += (_, _) =>
        {
            if (ActivePlayer == null && _cardMenu == null && _viewer.Rotate && _view == Home && _features.Length > 1 && IsActive && IsEnabled &&
                Discovery.IsVisible && !Showcase.IsMouseOver && !Showcase.IsKeyboardFocusWithin &&
                !SearchBox.IsKeyboardFocused && ListScroll.VerticalOffset < 24 && SeriesFavorite.IsEnabled)
                ShowFeature(_feature + 1);
        };
        PreviewMouseDown += (_, e) =>
        {
            if (ActivePlayer is { IsDocked: false }) return;
            if (!SearchArea.IsMouseOver && !SearchPanel.IsMouseOver) CloseHints();
            if (e.ChangedButton != MouseButton.XButton1 || Client == null) return;
            GoBack(this, e);
            e.Handled = true;
        };
    }

    internal void RefreshWindowFrame()
    {
        bool max = WindowState == WindowState.Maximized;
        Root.Margin = max && ActivePlayer?.IsFullScreen != true ? SystemParameters.WindowResizeBorderThickness : new Thickness(0);
        MaximizeButton.Content = max ? "\uE923" : "\uE922";
    }

    private void Minimize(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);
    private void CloseApp(object sender, RoutedEventArgs e) => Close();
    private void Maximize(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
        else SystemCommands.MaximizeWindow(this);
    }

    private void ToggleNav(object sender, RoutedEventArgs e)
    {
        _collapsed = SidebarColumn.Width.Value > 100;
        AdaptShell();
    }

    private void AdaptShell()
    {
        if (ActivePlayer?.IsDocked == true) ActivePlayer.AdaptMini();
        bool compact = _collapsed ?? ActualWidth < 1150;
        bool low = ActualHeight < 705;
        SidebarColumn.Width = new GridLength(compact ? 88 : 190);
        var visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        Brand.Visibility = AccountText.Visibility = SignOut.Visibility = visibility;
        LogoLine.Margin = new Thickness(0, low ? 11 : 20, compact ? 0 : 15, low ? 12 : 26);
        CollapseNav.ToolTip = compact ? "展开侧栏" : "收起侧栏";
        Profile.HorizontalContentAlignment = compact ? HorizontalAlignment.Center : HorizontalAlignment.Left;
        if (_linkSize != (compact, low))
        {
            _linkSize = (compact, low);
            foreach (var label in Links.Children.OfType<TextBlock>()) label.Visibility = visibility;
            foreach (var button in Links.Children.OfType<Button>().Append(LocalLink).Append(OpenSettings))
                StyleLink(button, compact, low);
        }
        var available = Math.Max(560, ActualWidth - SidebarColumn.Width.Value);
        var narrow = available < 910;
        if (CatalogTools.Visibility == Visibility.Visible)
        {
            var pad = new Thickness(available < 720 ? 9 : 15, 7, available < 720 ? 9 : 15, 7);
            AllItems.Padding = Unwatched.Padding = Watched.Padding = pad;
        }
        SearchArea.Width = available < 760 ? 191 : narrow ? 220 : Math.Clamp(available * .28, 255, 378);
        bool tight = SearchArea.Width < 250;
        SubmitSearch.Visibility = tight ? Visibility.Collapsed : Visibility.Visible;
        SearchBox.Margin = new Thickness(67, 0, tight ? 51 : 82, 0);
        Heading.MaxWidth = Math.Max(80, available - SearchArea.Width - 358);
        UpdateTabs(available);
        FeatureName.FontSize = low ? 36 : narrow ? 42 : Math.Clamp(available * .046, 48, 60);
        Showcase.Height = Math.Round(Math.Clamp(ActualHeight * .427, low ? 270 : 314, Math.Clamp(available * .47, 330, 496)));
        FeatureCopy.Margin = new Thickness(narrow ? 30 : 40, 0, 14, 8);
        FeaturePicker.Margin = new Thickness(0, 0, narrow ? 25 : 34, low ? 21 : 25);
        ArrangeFeatureSteps();
        FeatureActions.Margin = new Thickness(0, low ? 16 : 25, 0, 0);
        FeatureStory.MaxHeight = low ? 25 : 50;
        ArrangeFeatureArt();
    }

    private void UpdateBar()
    {
        UpdateTabs(ActualWidth - SidebarColumn.Width.Value);
        UpdateHeaderBackground();
    }

    private async void OpenRecent(object sender, RoutedEventArgs e)
    {
        RememberPage();
        await NavigateAsync(new View(Shelf.AllRecent, "最近入库"), false);
    }

    private void SlideShelf(object sender, RoutedEventArgs e) =>
        ShelfScroll.ScrollToHorizontalOffset(ShelfScroll.HorizontalOffset +
            (sender == ShelfLeft ? -1 : 1) * ShelfScroll.ViewportWidth);

    private void ShelfMoved(object sender, ScrollChangedEventArgs e)
    {
        ShelfLeft.IsEnabled = ShelfScroll.HorizontalOffset > 0;
        ShelfRight.IsEnabled = ShelfScroll.HorizontalOffset < ShelfScroll.ScrollableWidth - .5;
        ShelfLeft.Visibility = ShelfRight.Visibility = ShelfScroll.ScrollableWidth > 0 ? Visibility.Visible : Visibility.Collapsed;
        e.Handled = true;
    }

    private void ShelfWheel(object sender, MouseWheelEventArgs e)
    {
        if (_view == Home && Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
            ShelfScroll.ScrollToHorizontalOffset(ShelfScroll.HorizontalOffset - e.Delta);
        else _motion.Move(e.Delta);
        e.Handled = true;
    }

    private void ToggleLayout(object sender, RoutedEventArgs e)
    {
        _motion.Stop();
        var anchor = _pendingAnchor ?? FirstVisibleCard();
        StoreBrowserSettings(_browse.Remember(_view, !IsList));
        UpdateCatalogTools();
        foreach (var card in Cards.Children.OfType<PosterCard>()) card.ChangeLayout(IsList);
        ResizeCards();
        KeepVisible(anchor);
        _listArt?.Update();
    }

    private bool SearchEpisodes => _view is { Shelf: Shelf.Search, SearchType: SearchKind.Episode };

    private PosterCard CreateCard(MediaItem item, bool defer = false, bool single = false, bool seriesPick = false)
    {
        var kind = _view.Shelf switch
        {
            Shelf.Recent when seriesPick => PosterKind.SeriesPick,
            Shelf.Episodes => PosterKind.Episode,
            Shelf.Resume => PosterKind.Resume,
            Shelf.Search when SearchEpisodes && item.Type == "Episode" =>
                single ? PosterKind.SingleEpisodeResult : PosterKind.EpisodeResult,
            _ => PosterKind.Normal
        };
        var card = new PosterCard(item, kind == PosterKind.Episode ? QuickPlayCard : ChooseCard, kind, IsList,
            async source => await SelectAsync(source.Item, source, direct: true), OpenItem, defer);
        if (kind == PosterKind.Resume) card.RestartAction = RestartResumeCard;
        BindActions(card);
        if (_view.Shelf == Shelf.Later) BindLaterRow(card);
        if (Client != null && item.ImageTag is { Length: > 0 } tag)
        {
            var cache = ArtworkCache.For(Client);
            var art = cache.Find(new ArtworkCache.Key(item.Id, tag, card.CatalogArt));
            if (art == null && card.CatalogArt == ArtworkKind.Still)
                art = cache.Find(new ArtworkCache.Key(item.Id, tag));
            card.SetPoster(art);
        }
        return card;
    }
}
