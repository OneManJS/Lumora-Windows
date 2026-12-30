using System.IO;
using System.Net;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Lumora.Windows.Playback;
using Lumora.Windows.Server;

namespace Lumora.Windows;

internal sealed record Preferences(string Device, string Address, string? Login = null);

public partial class MainWindow : Window
{
    private readonly string _settingsPath;
    private readonly string _device;
    private readonly CancellationTokenSource _lifetime = new();
    private CancellationTokenSource? _page;
    private readonly Stack<(View Page, double Scroll, double Left, MediaItem? Series, int Pages)> _stack = new();
    private static readonly View Home = new(Shelf.Recent, "发现");
    private View _view = Home;
    internal LibraryClient? Client { get; private set; }

    internal static string DefaultSettingsPath => Path.Combine(Environment.GetFolderPath(
        Environment.SpecialFolder.LocalApplicationData), "Lumora", "windows.json");

    public MainWindow() : this(DefaultSettingsPath) { }

    internal MainWindow(string settings, string? activation = null)
    {
        InitializeComponent();
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        _settingsPath = settings;
        _later = new LaterList(settings, null);
        ConfigureShell();
        ConfigureWelcome();
        ApplyBrand();
        if (activation != null)
        {
            Loaded += RunAuthorization;
            async void RunAuthorization(object sender, RoutedEventArgs e)
            {
                Loaded -= RunAuthorization;
                await AuthorizeAsync(activation);
            }
        }
        Closing += StopPlayersBeforeClosing;
        _device = Guid.NewGuid().ToString("N");
        try
        {
            if (File.Exists(settings) && JsonSerializer.Deserialize<Preferences>(File.ReadAllText(settings))
                is { } saved && Guid.TryParseExact(saved.Device, "N", out _))
            {
                _device = saved.Device;
                if (activation == null && saved.Login is { Length: > 0 } session &&
                    (!Identity.Pinned || saved.Address == Identity.Endpoint(null).AbsoluteUri))
                {
                    Remember.IsChecked = true;
                    Loaded += Restore;
                    async void Restore(object sender, RoutedEventArgs e)
                    {
                        Loaded -= Restore;
                        // 只有通用包或与预设站点一致的记录可以恢复。
                        await ConnectAsync(saved.Address, session);
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            LoginError.Text = "上次的服务器配置无法读取，请重新填写。";
        }
        SourceInitialized += (_, _) => App.DarkTitle(this);
        Loaded += (_, _) => FirstField.Focus();
        Closed += (_, _) =>
        {
            SaveTrackMemory(_viewer, _tracks, closing: true);
            _lifetime.Cancel();
            _rotation.Stop();
            _noticeTimer.Stop();
            ClearResumeUndo();
            ClearSubPage();
            CancelPage();
            Client?.Dispose();
            _lifetime.Dispose();
        };
    }

    private async void Login(object sender, RoutedEventArgs e) => await ConnectAsync(ServerBox.Text);

    private async Task ConnectAsync(string addressText, string? session = null, string? code = null)
    {
        if (!Fields.IsEnabled || Client != null) return;
        LoginError.Text = "";
        LibraryClient? pending = null;
        var ct = _lifetime.Token;
        try
        {
            var address = Identity.Endpoint(addressText);
            if (session == null && code == null && string.IsNullOrWhiteSpace(NameBox.Text)) throw new LibraryException("请输入用户名。");
            if (session == null && address.Scheme == "http" && !address.IsLoopback &&
                MessageBox.Show(this, $"与 {Identity.Describe(address)} 的 HTTP 连接未加密，登录密码和媒体可能被截获。仍要继续吗？",
                    "确认服务器地址", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No)
                != MessageBoxResult.Yes) return;
            Fields.IsEnabled = false;
            LoginButton.Content = "正在连接…";
            var artRoot = Path.Combine(Path.GetDirectoryName(_settingsPath)!, "Cache", "Images");
            pending = new LibraryClient(address, _device, imageCacheRoot: artRoot);
            ApplyCaching(pending);
            if (code != null) await pending.AuthorizeAsync(code, ct);
            else if (session == null) await pending.LoginAsync(NameBox.Text, Password.Password, ct);
            else await pending.RestoreAsync(session, ct);
            ct.ThrowIfCancellationRequested();
            Password.Clear();
            Client = pending;
            pending = null;
            Welcome.Visibility = Visibility.Collapsed;
            Catalog.Visibility = Visibility.Visible;
            UserName.Text = Client.User.Name;
            Avatar.Text = string.IsNullOrEmpty(UserName.Text) ? "拾" : System.Globalization.StringInfo.GetNextTextElement(UserName.Text).ToUpperInvariant();
            ServerLabel.Text = Identity.Describe(Client.Address);
            SignOut.ToolTip = $"退出登录  ·  {ServerLabel.Text}";
            // 外部唤起独立会话，不覆盖其他窗口已保存的登录和本地记录。
            var notice = code == null ? StartLoginFiles(Client, session) : "";
            _ = DiscoverUpgradeAsync(Client, ct);
            BuildLinks([]);
            _ = LoadLibrariesAsync(Client, ct);
            PreparePlayerControls();
            await NavigateAsync(Home);
            if (notice.Length > 0) ShowNotice(notice);
        }
        catch (Exception ex)
        {
            if (!ct.IsCancellationRequested) LoginError.Text = session == null
                ? LibraryClient.Error(ex) : "未能恢复上次登录，请检查连接或重新登录。";
        }
        finally
        {
            pending?.Dispose();
            Fields.IsEnabled = true;
            LoginButton.Content = "登录";
            if (session != null && Client == null && !ct.IsCancellationRequested) FirstField.Focus();
        }
    }

    private async Task LoadLibrariesAsync(LibraryClient client, CancellationToken ct)
    {
        try
        {
            var result = await client.ViewsAsync(ct);
            if (client == Client && !ct.IsCancellationRequested) BuildLinks(result.Items);
        }
        catch (Exception)
        {
            if (client == Client && !ct.IsCancellationRequested)
                ShowNotice("媒体库分组加载失败，仍可浏览全部影片。");
        }
    }

    private async void Logout(object sender, RoutedEventArgs e)
    {
        if (Client == null) return;
        var client = Client;
        SignOut.IsEnabled = false;
        ResetUpgrade();
        ClearResumeUndo();
        _resumeWrite = null;
        ActivePlayer?.Close();
        Catalog.IsEnabled = false;
        CancelPage();
        ClearSubPage();
        var (cleared, message) = EndLoginFiles(client);
        ResetLaterBar();
        try
        {
            await DrainPlayersAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            await client.LogoutAsync(timeout.Token);
        }
        catch (LibraryException ex) when (ex.Status == HttpStatusCode.Unauthorized) { }
        catch (Exception) { message += "已在本机退出，未能确认服务器撤销凭据。"; }
        finally
        {
            try { await client.Images.ClearAsync(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { message += " 本机图片缓存未能完全清理。"; }
            client.Dispose();
            _pages.Clear();
            _sparePlayer = null;
            Client = null;
            _series = null;
            _stack.Clear();
            _shelfStarts.Clear();
            Cards.Children.Clear();
            ClearDiscovery();
            Links.Children.Clear();
            SearchBox.Clear();
            ServerBox.Clear();
            NameBox.Clear();
            UserName.Text = ServerLabel.Text = Avatar.Text = "";
            Catalog.Visibility = Visibility.Collapsed;
            Catalog.IsEnabled = SignOut.IsEnabled = true;
            Welcome.Visibility = Visibility.Visible;
            Remember.IsChecked = false;
            LoginError.Text = cleared ? message : "无法清除本地配置，请在服务器设备管理中确认撤销此设备。";
            FirstField.Focus();
        }
    }

    private void BuildLinks(MediaItem[] libraries)
    {
        _linkSize = null;
        Links.Children.Clear();
        void Link(string icon, View view)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(new TextBlock { Text = icon, Style = (Style)FindResource("Glyph") });
            row.Children.Add(new TextBlock { Text = view.Title, Width = 108, TextTrimming = TextTrimming.CharacterEllipsis });
            var button = new Button { Content = row, Tag = view, Style = (Style)FindResource("Nav"), ToolTip = view.Title };
            button.Click += async (_, _) => { SearchBox.Clear(); await NavigateAsync(view); };
            Links.Children.Add(button);
        }
        Link("\uE80F", Home);
        Link("\uE81C", new View(Shelf.Resume, "继续观看"));
        Link("\uE8B2", new View(Shelf.Movies, "电影"));
        Link("\uE7F4", new View(Shelf.Series, "剧集"));
        Link("\uEB51", new View(Shelf.Favorites, "我的收藏"));
        Link("\uE823", LaterView);
        AddRoomLink();
        if (libraries.Length > 0)
            Links.Children.Add(new TextBlock { Text = "我的媒体库", Margin = new Thickness(15, 26, 0, 8),
                FontSize = 12, Foreground = (Brush)FindResource("Quiet") });
        foreach (var library in libraries)
            Link("\uE8B7", new View(Shelf.Library, library.Name, library.Id));
        AdaptShell();
        Highlight();
    }

    private void Highlight()
    {
        var root = _stack.Count > 0 ? _stack.Last().Page : _view;
        bool settings = SubPage.Content is SettingsPane;
        RefreshSearchAction();
        OpenSettings.Background = settings ? (Brush)FindResource("NavActive") : Brushes.Transparent;
        OpenSettings.Foreground = (Brush)FindResource(settings ? "Accent" : "NavText");
        foreach (var button in Links.Children.OfType<Button>())
        {
            bool active = SubPage.Content is Together.RoomLobby ? button == Together :
                !settings && button.Tag is View v &&
                ((v.Shelf == root.Shelf && v.Id == root.Id) || (v == Home && root.Shelf == Shelf.AllRecent));
            button.Background = active ? (Brush)FindResource("NavActive") : Brushes.Transparent;
            button.Foreground = (Brush)FindResource(active ? "Accent" : "NavText");
            button.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
        }
    }

    private void CancelPage()
    {
        CloseWatchPrompt();
        if (_scopeMenu != null) _scopeMenu.IsOpen = false;
        _listArt = null;
        _layoutRevision++;
        _pendingAnchor = null;
        _motion.Stop();
        CloseHints();
        if (_cardMenu != null) _cardMenu.IsOpen = false;
        _page?.Cancel();
        _page?.Dispose();
        _page = null;
    }

    private async Task NavigateAsync(View view, bool clear = true, double scroll = 0, double left = 0, int pages = 1)
    {
        if (Client is not { } client) return;
        CancelPage();
        ClearSubPage();
        _page = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        var ct = _page.Token;
        if (clear)
        {
            _stack.Clear();
            _shelfStarts.Clear();
            view = _browse.Apply(view);
        }
        view = ChannelTitle(view);
        _view = view;
        ResetLaterBar();
        Highlight();
        UpdateCatalogTools();
        if (view.Shelf is not (Shelf.Seasons or Shelf.Episodes)) _series = null;
        RestoreHeading();
        bool hero = view == Home || view.Shelf is Shelf.Seasons or Shelf.Episodes;
        CatalogStrip.Margin = new Thickness(0, hero ? 0 : 78, 0, 0);
        ShelfScroll.HorizontalScrollBarVisibility = view == Home ? ScrollBarVisibility.Hidden : ScrollBarVisibility.Disabled;
        ShelfScroll.ScrollToLeftEnd();
        ShelfTools.Visibility = view == Home ? Visibility.Visible : Visibility.Collapsed;
        UpdateBar();
        Next.IsEnabled = Previous.IsEnabled = false;
        BeginCatalogRange();
        Paging.Visibility = view.Offset > 0 ? Visibility.Visible : Visibility.Collapsed;
        Cards.Children.Clear();
        ClearDiscovery();
        ListScroll.ScrollToTop();
        ShowNotice("");
        PageInfo.Text = "";
        LoadingPage(ct);
        try
        {
            var response = await ReadPageAsync(client, view, ct);
            if (ct.IsCancellationRequested) return;
            EndPage();
            var items = response.Items.Take(LibraryClient.PageSize).ToArray();
            if (view.Shelf == Shelf.Seasons && view.Offset == 0 && items.Length == 1)
            {
                await NavigateAsync(new View(Shelf.Episodes, items[0].Name,
                    view.Id, items[0].Id), false);
                return;
            }
            Empty.Text = items.Length != 0 ? "" : view.Filtered ? "暂无符合条件的影片，可在筛选中重置" :
                view.Shelf == Shelf.Search ? view.SearchType == SearchKind.General ? "没有找到匹配的影片" :
                    $"没有匹配的{LabelFor(view.SearchType)}，可切换到综合搜索" :
                view.Shelf == Shelf.Resume ? "暂无继续观看的影片，播放后可在这里接着看" : "这里还没有影片";
            if (items.Length == 0 && view.Filtered) ResetEmptyFilter.Visibility = Visibility.Visible;
            Next.IsEnabled = response.Items.Length > LibraryClient.PageSize;
            Previous.IsEnabled = view.Offset > 0;
            Paging.Visibility = Next.IsEnabled || Previous.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
            PageInfo.Text = $"第 {view.Offset / LibraryClient.PageSize + 1} 页　·　{items.Length} 项";
            bool defer = UseViewport(items.Length);
            foreach (var item in items) Cards.Children.Add(CreateCard(item, defer, items.Length == 1 && view.Offset == 0));
            if (view.Shelf == Shelf.Later) UpdateLaterBar();
            ResizeCards();
            if (view == Home && items.Length > 0) _ = DiscoverAsync(client, items, ct, scroll);
            if (_series != null && items.Length > 0) ShowSeries(_series, view);
            if (view.Shelf == Shelf.Episodes && items.Length > 0) PrepareEpisodes(response.TotalRecordCount);
            if (view == Home && left > 0) ShelfScroll.ScrollToHorizontalOffset(left);
            LoadCatalogArt(client, ct);
            for (int i = 1; i < pages && CanContinue && !ct.IsCancellationRequested; i++)
                await ExtendCatalogAsync(client, ct);
            if (!ct.IsCancellationRequested && scroll > 0) ListScroll.ScrollToVerticalOffset(scroll);
        }
        catch (Exception ex)
        {
            if (ct.IsCancellationRequested) return;
            EndPage();
            Empty.Text = LibraryClient.Error(ex);
            RetryCatalog.Visibility = Visibility.Visible;
            Previous.IsEnabled = view.Offset > 0;
        }
    }

    private async Task LoadPostersAsync(LibraryClient client, PosterCard[] cards, CancellationToken ct)
    {
        try
        {
            var missing = cards.Where(c => c.NeedsArt).ToArray();
            if (missing.Length == 0) return;
            await Parallel.ForEachAsync(missing,
                new ParallelOptions { MaxDegreeOfParallelism = 5, CancellationToken = ct },
                async (card, token) =>
                {
                    var image = await ArtworkCache.For(client).LoadAsync(client, card.Item, card.CatalogArt, token);
                    if (image != null && !token.IsCancellationRequested)
                        await Dispatcher.InvokeAsync(() => card.SetPoster(image), System.Windows.Threading.DispatcherPriority.Background, token);
                });
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    private void ResizeCards()
    {
        var width = ListScroll.ViewportWidth - 52;
        if (width < 100) return;
        int columns = IsList ? 1 : _view.Shelf == Shelf.Resume ? Math.Clamp((int)(width / 436), 1, 4) :
            SearchEpisodes ? (Cards.Children.Count == 1 && _view.Offset == 0 ? 1 : Math.Max(2, (int)(width / 292))) :
            _view.Shelf == Shelf.Episodes ? Math.Max(2, (int)(width / 270)) :
            Math.Max(3, (int)Math.Round(width / _viewer.PosterWidth));
        foreach (var card in Cards.Children.OfType<PosterCard>()) card.Resize(Math.Floor(width / columns));
        ResizeRows(width);
    }

    private async void OpenItem(object sender, RoutedEventArgs e)
    {
        if (sender is PosterCard card) await SelectAsync(card.Item, card);
    }

    private async void NextPage(object sender, RoutedEventArgs e) =>
        await NavigateAsync(_view with { Offset = _view.Offset + LibraryClient.PageSize * _visiblePages }, false);

    private async void PrevPage(object sender, RoutedEventArgs e) =>
        await NavigateAsync(_view with { Offset = Math.Max(0, _view.Offset - LibraryClient.PageSize) }, false);

    private async void Reload(object sender, RoutedEventArgs e) => await RefreshPageAsync();

    private void Shortcut(object sender, KeyEventArgs e)
    {
        if (WatchLayer.Content is WatchPrompt prompt)
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                if (!prompt.Busy) CloseWatchPrompt();
            }
            return;
        }
        if (ActivePlayer is { } view && (!view.IsDocked || view.IsKeyboardFocusWithin)) return;
        if (e.Key == Key.O && (Keyboard.Modifiers == ModifierKeys.Control ||
            Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift)))
        {
            e.Handled = true;
            if (!e.IsRepeat) PickLocal(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
            return;
        }
        var pane = (GuestSettings.IsVisible ? GuestPanel.Content : SubPage.Content) as SettingsPane;
        if (pane?.IsVisible == true && (e.Key != Key.Escape || !SearchBox.IsKeyboardFocusWithin) &&
            pane.FindShortcut(e.Key, Keyboard.Modifiers))
        {
            if (e.Key == Key.F && (SearchPanel.IsVisible || _hintsRequest != null)) CloseHints();
            e.Handled = true;
            return;
        }
        if (GuestSettings.IsVisible && e.Key == Key.Escape)
        {
            e.Handled = true;
            CloseGuestSettings(sender, e);
            return;
        }
        if (Client == null) return;
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            e.Handled = true;
            SearchBox.Focus();
            SearchBox.SelectAll();
        }
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            if (SearchPanel.IsVisible || _hintsRequest != null) CloseHints();
            else GoBack(sender, e);
        }
        if (e.Key == Key.System && e.SystemKey == Key.Left)
        {
            GoBack(sender, e);
            e.Handled = true;
        }
        if (SubPage.Content == null && Paging.IsVisible && Keyboard.Modifiers == ModifierKeys.Control &&
            e.OriginalSource is not System.Windows.Controls.Primitives.TextBoxBase)
        {
            if (e.Key == Key.Left && Previous.IsEnabled) { e.Handled = true; PrevPage(sender, e); }
            if (e.Key == Key.Right && Next.IsEnabled) { e.Handled = true; NextPage(sender, e); }
        }
        if (e.Key == Key.F5 && !e.IsRepeat) { e.Handled = true; Reload(sender, e); }
    }

}
