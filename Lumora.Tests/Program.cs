using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Lumora.Windows;
using Lumora.Windows.Playback;
using Lumora.Windows.Server;

internal static partial class Program
{
    private static string _output = "";
    private static readonly CancellationToken None = CancellationToken.None;

    [STAThread]
    public static int Main(string[] args)
    {
        var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.InitializeComponent();
        app.MainWindow = new Window();
        int code = 1;
        app.Dispatcher.InvokeAsync(async () =>
        {
            try
            {
                _output = Path.GetFullPath(args[2]);
                Directory.CreateDirectory(_output);
                if (args.Contains("--windows-live")) await WindowsLiveAsync(args[0]);
                else if (args[0] == "--release-check") await ReleaseCheck(args[1]);
                else if (args[0] == "--decode") await DecodeAsync(Path.GetFullPath(args[1]));
                else if (args[0] == "--fallbacks") await DecoderFallbacksAsync(Path.GetFullPath(args[1]));
                else if (args[0] == "--matrix") await DecoderMatrixAsync(Path.Combine(args[1], "matrix"));
                else if (args[0] == "--classic") await ClassicContainersAsync(Path.Combine(args[1], "matrix", "classic"));
                else if (args[0] == "--angles") await CheckVideoAnglesAsync(Path.Combine(args[1], "matrix"));
                else if (args[0] == "--hdr") await CheckHdrMappingAsync(Path.Combine(args[1], "matrix"));
                else if (args[0] == "--sustain") await SustainedPlaybackAsync(Path.Combine(args[1], "matrix", "Sustain-60.mkv"));
                else if (args[0] == "--ultra") await UltraPlaybackAsync(Path.Combine(args[1], "matrix"));
                else if (args[0] == "--memory") await DecoderMemoryAsync(Path.GetFullPath(Path.Combine(args[1], "matrix")));
                else if (args[0] == "--pressure") await PressureAsync(Path.GetFullPath(Path.Combine(args[1], "matrix", "HEVC-8K.mkv")));
                else if (args[0] == "--marathon") await MarathonAsync(Path.GetFullPath(args[1]));
                else if (args[0] == "--openings")
                {
                    var folder = Path.Combine(args[1], "matrix");
                    await OpeningGuardAsync(folder);
                    await ProfileOpeningAsync(folder);
                }
                else if (args[0] == "--adaptive") await AdaptiveVideoAsync(Path.Combine(args[1], "matrix"));
                else if (args[0] == "--render") await RenderChecksAsync(Path.GetFullPath(args[1]));
                else if (args[0] == "--appearance")
                {
                    await CheckAppearanceAsync();
                    await CheckWelcomeAsync(Path.GetFullPath(args[1]));
                }
                else if (args[0] == "--restored-tracks") await CheckRestoredTracksAsync(args[1]);
                else if (args[0] == "--desktop") await DesktopChecksAsync(Path.GetFullPath(args[1]));
                else if (args[0] == "--pip") await DesktopVideoAsync(Path.GetFullPath(args[1]));
                else if (args[0] == "--picture") await PictureControlsAsync(Path.GetFullPath(args[1]));
                else if (args[0] == "--controls") await ControlChecksAsync(Path.GetFullPath(args[1]));
                else if (args[0] == "--gestures") await GestureChecksAsync(Path.GetFullPath(args[1]));
                else if (args[0] == "--scrub") await TimelineScrubChecksAsync(Path.GetFullPath(args[1]));
                else if (args[0] == "--input") await CheckDesktopInputAsync(Path.GetFullPath(args[1]));
                else if (args[0] == "--taskbar") await TaskbarChecksAsync(Path.GetFullPath(args[1]));
                else if (args[0] == "--lock") await ScreenLockChecksAsync(Path.GetFullPath(args[1]));
                else if (args[0] == "--focus") await WindowBarChecksAsync(Path.GetFullPath(args[1]));
                else if (args[0] == "--endurance") await EnduranceAsync(Path.GetFullPath(args[1]));
                else if (args[0] == "--responses") await CheckResponsesAsync(Path.GetFullPath(args[1]));
                else if (args[0] == "--turnover") await CheckTurnoverAsync(Path.GetFullPath(args[1]));
                else if (args[0] == "--handoff") await VideoHandoffAsync(Path.GetFullPath(args[1]));
                else if (args[0] == "--peek") await LocalPreviewChecksAsync(Path.GetFullPath(args[1]));
                else if (args[0] == "--peek-4k") await LocalPreviewCostAsync(Path.GetFullPath(args[1]));
                else if (args[0] == "--sidecars") await CheckLocalCaptionsAsync(Path.GetFullPath(args[1]));
                else if (args[0] == "--caption-switch") await CheckCaptionSwitchesAsync(Path.GetFullPath(args[1]));
                else if (args[0] == "--clearance") await CheckCaptionClearanceAsync(Path.GetFullPath(args[1]));
                else if (args[0] == "--dialogue") await DialogueChecksAsync(Path.GetFullPath(args[1]));
                else if (args[0] == "--moments") await MomentChecksAsync(Path.GetFullPath(args[1]));
                else if (args[0] == "--skips") await CheckSkipLengthsAsync(Path.GetFullPath(args[1]));
                else if (args[0] == "--repeat") await RepeatChecksAsync(Path.GetFullPath(args[1]));
                else if (args[0] == "--frame-cost") await FrameCostAsync(Path.GetFullPath(args[1]));
                else if (args[0] == "--frame-live") await FrameLiveAsync(Path.GetFullPath(args[1]));
                else if (args[0] == "--frames") await CheckFramesAsync(Path.GetFullPath(args[1]));
                else if (args[0] == "--local")
                {
                    await LocalChecksAsync(Path.GetFullPath(args[1]));
                    await CheckBookmarksAsync(Path.GetFullPath(args[1]));
                }
                else if (args[0] == "--file-reopen") await CheckFileReopenAsync(Path.GetFullPath(args[1]));
                else if (args[0] == "--proxy") await CheckProxyAsync();
                else if (args[0] == "--cache")
                {
                    await CheckPersistentImagesAsync();
                    await CheckVideoCacheAsync();
                    await CheckCloudLinksAsync();
                    await CheckCloudHttpAsync();
                }
                else if (args[0] == "--cloud") await RotatingNetworkAsync(Path.GetFullPath(args[1]));
                else if (args[0] == "--server-resume") await ServerResumeChecksAsync();
                else if (args[0] == "--server-live") await ServerPlaybackChecksAsync(Path.GetFullPath(args[1]));
                else if (args[0] == "--prebuffer") await PrebufferChecksAsync(Path.GetFullPath(args[1]));
                else if (args[0] == "--stream") await StreamChecksAsync(Path.GetFullPath(args[1]));
                else if (args[0] == "--network")
                {
                    await ServerResumeChecksAsync();
                    await ServerPlaybackChecksAsync(Path.GetFullPath(args[1]));
                    await StreamChecksAsync(Path.GetFullPath(args[1]));
                    await PrebufferChecksAsync(Path.GetFullPath(args[1]));
                    await RotatingNetworkAsync(Path.GetFullPath(args[1]));
                }
                else if (args[0] == "--profiles") await ProfileTestsAsync(Path.GetFullPath(args[1]));
                else if (args[0] == "--sound") await SoundModeTestsAsync(Path.GetFullPath(args[1]));
                else if (args[0] == "--short") await ShortNoticeChecksAsync(Path.GetFullPath(args[1]));
                else if (args.Contains("--rooms")) await RoomChecksAsync(args[0]);
                else if (args.Contains("--web")) await WebRoomsAsync(args[0], args[1]);
                else if (args.Contains("--theater")) await CinemaAsync(args[0], args[1]);
                else if (args.Contains("--experience")) await ExperienceAsync(args[0], args[1]);
                else if (args.Contains("--recovery")) await RecoveryAsync(args[0], args[1]);
                else if (args.Contains("--resume-layout")) await CheckHomeResumeAsync(args[0], args[1]);
                else if (args.Contains("--resume")) await CheckResumeActionsAsync(args[0], args[1]);
                else if (args.Contains("--watched")) await CheckWatchedAsync(args[0], args[1]);
                else if (args.Contains("--timer")) await CheckTimerAsync(args[0], args[1]);
                else if (args.Contains("--danmaku")) await CheckDanmakuAsync(args[0], args[1]);
                else if (args.Contains("--cues")) await NoticeChecksAsync(args[0], args[1]);
                else if (args.Contains("--later")) await LaterChecksAsync(args[0], args[1]);
                else if (args.Contains("--browse")) await CheckBrowseSettingsAsync(args[0], args[1]);
                else if (args.Contains("--transitions")) await CheckTransitionsAsync(args[0]);
                else if (args.Contains("--player")) await PlaybackChecksAsync(args[0], args[1]);
                else
                {
                    await Contract();
                    await CheckProxyAsync();
                    await CheckPersistentImagesAsync();
                    await CheckVideoCacheAsync();
                    await CheckCloudLinksAsync();
                    await CheckCloudHttpAsync();
                    await CheckSeasonAsync();
                    await Integration(args[0], args[1]);
                    await RoomChecksAsync(args[0]);
                    await RecoveryAsync(args[0], args[1]);
                }
                Console.WriteLine("全部验收通过");
                code = 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); }
            finally { app.Shutdown(code); }
        });
        app.Run();
        return code;
    }

    private static void Check(bool result, string name)
    {
        if (!result) throw new InvalidOperationException(name);
        Console.WriteLine($"通过 · {name}");
    }

    private static async Task Until(Func<bool> predicate, string reason, int limit = 12_000)
    {
        long deadline = Environment.TickCount64 + limit;
        while (!predicate())
        {
            if (Environment.TickCount64 > deadline) throw new TimeoutException(reason);
            await Task.Delay(70);
        }
    }

    private static async Task CapturePlayer(PlayerView window, string name, MainWindow? browser = null)
    {
        // HwndHost 的视频不在 WPF 可视树中。按实际宿主位置合并同一窗口的原生画面和控件两层。
        window.UpdateLayout();
        await Task.Delay(270);
        var file = Path.Combine(_output, name + "-video.png");
        if (File.Exists(file)) File.Delete(file);
        window.Engine!.Command("screenshot-to-file", file, "window");
        await Until(() => DecodedFrame(file), "播放器画面未就绪");
        var frame = new BitmapImage();
        frame.BeginInit();
        frame.UriSource = new Uri(file);
        frame.CacheOption = BitmapCacheOption.OnLoad;
        frame.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
        frame.EndInit();
        if (browser == null) Capture(window, name, frame);
        else Capture(browser, name, frame);
    }

    private static void Capture(ContentControl window, string name, BitmapSource? frame = null)
    {
        window.UpdateLayout();
        var element = (FrameworkElement)window.Content;
        var bmp = new RenderTargetBitmap((int)element.ActualWidth, (int)element.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(element);
        var player = window as PlayerView ?? (window as MainWindow)?.ActivePlayer;
        if (player != null && frame != null)
        {
            var layer = new DrawingVisual();
            var origin = player.Video.TranslatePoint(new Point(), element);
            using (var drawing = layer.RenderOpen())
                drawing.DrawImage(frame, new Rect(origin, player.Video.RenderSize));
            bmp.Render(layer);
            foreach (var card in new[] { player.NextNotice, player.JumpNotice })
            {
                // 测试窗口不激活。用正式浮层的布局和坐标合成，不把置顶 Popup 弹到用户桌面上。
                if (card?.Showing != true) continue;
                card.Measure(new Size(card.Width, double.PositiveInfinity));
                card.Arrange(new Rect(card.DesiredSize));
                card.UpdateLayout();
                var image = new RenderTargetBitmap((int)Math.Ceiling(card.ActualWidth), (int)Math.Ceiling(card.ActualHeight),
                    96, 96, PixelFormats.Pbgra32);
                image.Render(card);
                var anchor = player.VideoArea.TranslatePoint(card.Offset, element);
                var popup = new DrawingVisual();
                using (var draw = popup.RenderOpen()) draw.DrawImage(image, new Rect(anchor, card.RenderSize));
                bmp.Render(popup);
            }
            if (player.ControlsLocked)
            {
                var unlock = player.UnlockButton;
                unlock.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                unlock.Arrange(new Rect(unlock.DesiredSize));
                unlock.UpdateLayout();
                var image = new RenderTargetBitmap((int)Math.Ceiling(unlock.ActualWidth), (int)Math.Ceiling(unlock.ActualHeight),
                    96, 96, PixelFormats.Pbgra32);
                image.Render(unlock);
                var anchor = player.VideoArea.TranslatePoint(new Point(player.UnlockPrompt.HorizontalOffset,
                    player.UnlockPrompt.VerticalOffset), element);
                var popup = new DrawingVisual();
                using (var draw = popup.RenderOpen()) draw.DrawImage(image, new Rect(anchor, unlock.RenderSize));
                bmp.Render(popup);
            }
            if (player.SeekHint.IsOpen && player.PreviewCard.IsVisible)
            {
                // Popup 属于另一窗口，按控件实际尺寸和指定位置合入画面。
                var card = player.PreviewCard;
                var image = new RenderTargetBitmap((int)Math.Ceiling(card.ActualWidth), (int)Math.Ceiling(card.ActualHeight),
                    96, 96, PixelFormats.Pbgra32);
                image.Render(card);
                var anchor = player.Timeline.TranslatePoint(new Point(player.SeekHint.HorizontalOffset, player.SeekHint.VerticalOffset), element);
                var popup = new DrawingVisual();
                using (var draw = popup.RenderOpen()) draw.DrawImage(image, new Rect(anchor, card.RenderSize));
                bmp.Render(popup);
            }
        }
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bmp));
        using var output = File.Create(Path.Combine(_output, name + ".png"));
        png.Save(output);
    }

    private static void Show(PlayerView player) => Show(player.Standalone());

    private static void Show(Window window)
    {
        window.ShowInTaskbar = false;
        window.ShowActivated = false;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Top = 50;
        window.Left = -3500;
        window.Show();
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static async Task Integration(string address, string localPath)
    {
        await CheckLoginAddressAsync(address, Path.GetDirectoryName(localPath)!);
        var settings = Path.Combine(Path.GetDirectoryName(localPath)!, "test.json");
        var main = new MainWindow(settings);
        Show(main);
        await Task.Delay(200);
        CheckBlankAddress(main.Welcome);
        Capture(main, "login");
        var initialWidth = main.Width;
        var initialHeight = main.Height;
        main.Width = main.MinWidth;
        main.Height = main.MinHeight;
        await Task.Delay(120);
        Capture(main, "login-small");
        Click(main.Welcome.LocalSettings);
        Check(main.GuestSettings.IsVisible && main.GuestPanel.Content is SettingsPane, "未登录可进入本地播放设置");
        var guest = (SettingsPane)main.GuestPanel.Content!;
        Click(guest.Picture);
        Capture(main, "settings-local");
        Click(guest.Save);
        Check(main.Welcome.IsVisible && !main.GuestSettings.IsVisible, "本地播放设置保存后回到登录页");
        main.Width = initialWidth;
        main.Height = initialHeight;
        main.ServerBox.Text = address;
        main.NameBox.Text = "admin";
        main.Password.Password = Environment.GetEnvironmentVariable("LUMORA_TEST_PASSWORD")!;
        main.Remember.IsChecked = true;
        Click(main.LoginButton);
        await Until(() => main.Cards.Children.Count > 0, "登录或列表超时");
        await Until(() => main.Cards.Children.OfType<PosterCard>().Count(c => c.Image.Source != null) == 9, "首页海报未就绪");
        await Task.Delay(800);
        Capture(main, "catalog");
        await CheckCinemaLayoutAsync(main);
        await CheckDiscoveryAsync(main);
        Check(main.Cards.Children.Count == 10, "真实登录、最近入库和条目类型过滤");
        Check(main.FeatureSteps.Children.Count == 6 && main.FeatureName.Text == "日落之后", "优先轮换有背景图的影片");
        Check(main.Brand.IsVisible, "宽窗口默认展示拾光标识与完整导航");
        Click(main.CollapseNav);
        Check(!main.Brand.IsVisible, "收起导航后保留图标与短标题");
        Click(main.CollapseNav);
        Check(main.Brand.IsVisible, "恢复完整导航栏");
        Click(main.OpenSettings);
        var preferences = (SettingsPane)main.SubPage.Content;
        await AccountSearchAsync(main, preferences);
        preferences.Rotate.IsChecked = false;
        preferences.Continuous.IsChecked = true;
        preferences.Volume.Value = 43;
        Capture(main, "settings");
        Click(preferences.Picture);
        Capture(main, "settings-display");
        Click(preferences.Tracks);
        Capture(main, "settings-language");
        await CheckCaptionPreferencesAsync(main, preferences, settings);
        Click(preferences.Cache);
        await Observe(() => preferences.Purge.IsEnabled && preferences.Space.Text.Contains("视频"), "缓存占用读取失败");
        Capture(main, "settings-cache");
        Click(preferences.Save);
        var viewerPath = Path.Combine(Path.GetDirectoryName(settings)!, "viewer.json");
        Check(Equals(main.SearchAction.Content, "Ctrl F"), "离开偏好设置后恢复搜索影片快捷键提示");
        Check(main.SubPage.Content == null && ViewerSettings.Read(viewerPath) is
            { Rotate: false, AutoPlay: true, Volume: 43, SubtitleOpacity: 80, SubtitleHdrPeak: 120 },
            "保存浏览、播放和字幕外观偏好");
        Check(!File.ReadAllText(settings).Contains(Environment.GetEnvironmentVariable("LUMORA_TEST_PASSWORD")!),
            "不保存登录密码");
        var savedLogin = JsonSerializer.Deserialize<Preferences>(File.ReadAllText(settings))!;
        Check(savedLogin.Login != null && savedLogin.Address == address, "勾选保持登录后保存恢复会话所需的地址");
        using (var wrongAddress = new LibraryClient(new Uri(address + "other/"), savedLogin.Device))
        {
            try
            {
                await wrongAddress.RestoreAsync(savedLogin.Login!, None);
                throw new Exception("地址变更后不应发送凭据");
            }
            catch (System.Security.Cryptography.CryptographicException)
            {
                Console.WriteLine("通过 · 服务器地址变更后拒绝解密");
            }
        }
        main.Close();
        main = new MainWindow(settings);
        Check(main.ServerBox.Text == "", "自动登录开始前不回填服务器地址");
        Show(main);
        await Until(() => main.Client != null && main.Cards.Children.Count > 0, "恢复会话超时");
        await Until(() => main.Cards.Children.OfType<PosterCard>().Count(c => c.Image.Source != null) == 9, "海报未加载");
        Check(main.Client!.User.Name == "admin" && main.ServerBox.Text == "", "重开窗口后直接恢复登录，地址框仍为空");
        Check(main.Client.Images.DiskHits > 0, $"重开客户端复用真实服务的加密图缓存 {main.Client.Images.DiskHits} 次");
        var client = main.Client!;
        var library = (await client.ViewsAsync(None)).Items.Single();
        var items = (await client.BrowseAsync(new View(Shelf.Library, "", library.Id), None)).Items;
        var series = items.Single(i => i.Type == "Series");
        var season = (await client.BrowseAsync(new View(Shelf.Seasons, "", series.Id), None)).Items.Single();
        var episodes = (await client.BrowseAsync(new View(Shelf.Episodes, "", series.Id, season.Id), None)).Items;
        Check(episodes.Length == 2 && episodes[0].Name == "星空" && episodes[1].Name == "归途", "媒体库、季和单集");
        var seriesCard = main.Cards.Children.OfType<PosterCard>().Single(c => c.Item.Id == series.Id);
        main.Height = main.MinHeight;
        main.ListScroll.ScrollToVerticalOffset(110);
        await Until(() => main.ListScroll.VerticalOffset > 100, "首页未能滚动");
        Click(seriesCard);
        await Until(() => main.Cards.Children.OfType<PosterCard>().Count(c => c.Item.Type == "Episode") == 2,
            "单季剧直达剧集失败");
        await Until(() => main.Cards.Children.OfType<PosterCard>().All(c => c.Image.Source != null), "剧照未载入");
        Check(main.PlayLabel.Text == "播放第 1 集" && main.FeatureName.Text == series.Name, "单季剧直达选集");
        main.Height = Math.Min(804, SystemParameters.WorkArea.Height);
        await Task.Delay(200);
        Capture(main, "episodes");
        main.Width = main.MinWidth;
        main.Height = main.MinHeight;
        await Task.Delay(300);
        Capture(main, "episodes-small");
        main.Width = Math.Min(1200, SystemParameters.WorkArea.Width);
        Click(main.SeriesFavorite);
        await Until(() => main.SeriesFavorite.IsEnabled, "剧集收藏超时");
        await client.FavoriteAsync(episodes[0].Id, true, None);
        var favorites = (await client.BrowseAsync(new View(Shelf.Favorites, ""), None)).Items;
        Check(favorites.Select(x => x.Id).ToHashSet().SetEquals([series.Id, episodes[0].Id]), "同时收藏剧集与单集");
        Click(main.SeriesFavorite);
        await Until(() => main.SeriesFavorite.IsEnabled, "取消整剧收藏超时");
        Check((await client.BrowseAsync(new View(Shelf.Favorites, ""), None)).Items.Single().Id == episodes[0].Id,
            "取消整剧收藏保留单集");
        await client.FavoriteAsync(episodes[0].Id, false, None);
        Click(main.Back);
        await Until(() => main.Cards.Children.OfType<PosterCard>().Count(c => c.Image.Source != null) == 9,
            "回到首页后海报未正确加载");
        await Until(() => main.ListScroll.VerticalOffset > 100, "返回首页后未保留滚动位置");
        main.Height = Math.Min(804, SystemParameters.WorkArea.Height);
        var movie = items.Single(i => i.Name == "远山来信");
        var detail = await client.DetailsAsync(movie.Id, None);
        Check(detail.MediaSources?.Length > 0, "服务器返回可播放版本");
        Check(detail.MediaStreams?.FirstOrDefault(t => t.Type == "Video") is { Width: 640, Height: 360, BitDepth: 8 },
            "真实 FFprobe 数据和字符串位深");
        Check((await client.BrowseAsync(new View(Shelf.Search, "", Term: movie.Name), None)).Items.Length == 1, "搜索");
        await client.FavoriteAsync(movie.Id, true, None);
        Check((await client.BrowseAsync(new View(Shelf.Favorites, ""), None)).Items.Single().Id == movie.Id, "收藏");
        await client.FavoriteAsync(movie.Id, false, None);
        var poster = main.Cards.Children.OfType<PosterCard>().Single(c => c.Item.Id == movie.Id);
        Check(poster.Image.Source != null, $"服务端海报解码，图片标识 {poster.Item.ImageTag}");
        Check(ReferenceEquals(poster.Image.Source, await PosterCard.LoadImageAsync(client, poster.Item, None)),
            "同一会话的海报按版本复用解码结果");
        Click(poster);
        await Until(() => main.SubPage.Content is DetailPane, "进入详情失败");
        var info = (DetailPane)main.SubPage.Content;
        await Until(() => info.Related.Children.OfType<PosterCard>().Count(c => c.Image.Source != null) >= 4, "相似影片海报加载失败");
        Capture(main, "detail");
        Click(info.SourceInfo);
        main.UpdateLayout();
        Check(info.ExpandedInfo.IsVisible && info.Technical.Text.Contains("音轨"), "展开完整片源参数");
        Capture(main, "detail-expanded");
        Button TrackChoice(int index) => SourceButtons(info).Single(b => b.Tag is MediaTrack t && t.Index == index);
        var oldAudio = TrackChoice(1);
        Click(TrackChoice(2));
        Click(TrackChoice(4));
        Check(info.SubtitleName.Text.Split("外挂").Length == 2 && !info.SubtitleName.Text.Contains("SUBRIP"),
            "预选字幕的来源与 SRT 格式各显示一次");
        Check(info.SelectedAudio?.Index == 2 && info.SelectedSubtitle is { Index: 4, IsExternal: true },
            "详情页展开后可直接点选第二音轨和外挂字幕");
        Capture(main, "detail-tracks");
        Click(info.SourceInfo);
        Click(oldAudio);
        Check(info.SelectedAudio?.Index == 2 && info.SourceChoices.Children.Count == 0, "收起后旧音轨按钮不能更改预选");
        Check(!info.ExpandedInfo.IsVisible, "收起片源参数");
        static string CreditText(TextBlock block) => string.Join(" ", block.Inlines.OfType<Hyperlink>()
            .SelectMany(link => link.Inlines.OfType<Run>()).Select(run => run.Text));
        Console.WriteLine($"演职员 · {CreditText(info.Directors)} · {CreditText(info.Cast)}");
        Check(CreditText(info.Directors).Contains("方予安") && CreditText(info.Cast).Contains("林映雪"),
            "通过服务器演职员目录展示导演与主演");
        Check(info.NameLabel.Text == movie.Name && info.Original.Text == detail.OriginalTitle && main.Back.IsVisible,
            "在主窗口展示影片资料");
        main.Width = main.MinWidth;
        main.Height = main.MinHeight;
        await Task.Delay(180);
        Capture(main, "detail-small");
        main.Width = Math.Min(1200, SystemParameters.WorkArea.Width);
        main.Height = Math.Min(804, SystemParameters.WorkArea.Height);
        var credit = info.Cast.Inlines.OfType<Hyperlink>().Single(l => l.Tag is Credit { Name: "林映雪" });
        credit.RaiseEvent(new RoutedEventArgs(Hyperlink.ClickEvent));
        await Until(() => info.CreditsTools.IsVisible && info.Related.Children.Count > 0, "演员作品列表未显示");
        Check(info.Related.Children.OfType<PosterCard>().Single().Item.Id == movie.Id &&
            info.RelatedTitle.Text.Contains("林映雪"), "按演职员 ID 读取作品且不引入无关影片");
        Click(info.RestoreRelated);
        await Until(() => info.Related.Children.Count > 0 && !info.CreditsTools.IsVisible, "未恢复相似影片");
        Click(info.Related.Children.OfType<PosterCard>().First());
        await Until(() => main.SubPage.Content is DetailPane other && other.Item.Id != movie.Id, "打开相似影片失败");
        Click(main.Back);
        info = (DetailPane)main.SubPage.Content;
        Check(info.Item.Id == movie.Id, "相似影片逐级返回");
        Click(info.Favorite);
        await Until(() => info.Item.UserData?.IsFavorite == true, "详情收藏失败");
        Click(info.Favorite);
        await Until(() => info.Item.UserData?.IsFavorite == false, "详情取消收藏失败");
        static void Choose(ContextMenu menu, int index) =>
            ((MenuItem)menu.Items[index]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Choose(info.TrackMenu(info.Audio), 2);
        Choose(info.TrackMenu(info.Subtitles), 1);
        Check(info.SubtitlesOff && info.SelectedAudio?.Index == 2, "可预选第二音轨并关闭字幕");
        Choose(info.TrackMenu(info.Subtitles), 3);
        Check(info.SelectedSubtitle is { IsExternal: true, Index: 4 } && !info.SubtitlesOff, "可预选服务器外挂字幕");
        var remote = main.CreatePlayer(client, info.Item, info);
        remote.ApplySettings(ViewerSettings.Read(viewerPath) with { AudioLanguage = "zh", SubtitleLanguage = "off" },
            info.SelectedAudio, info.SelectedSubtitle);
        remote.Silent = true;
        Click(main.Back);
        await Until(() => main.SubPage.Content == null && main.Cards.Children.Count == 10, "从影片详情返回失败");
        var local = new PlayerView(localPath) { Silent = true };
        local.ApplySettings(new ViewerSettings(Decoder: DecoderMode.Software, Speed: 1.25, SubScale: 1.5,
            AudioLanguage: "en", SubtitleLanguage: "off"));
        Show(local);
        await Ready(local);
        var mpv = local.Engine!;
        Check(mpv.Number("speed") == 1.25 && mpv.Number("sub-scale") == 1.5 && mpv.Get("hwdec") == "no" &&
            mpv.Get("sid") == "no", "起播即应用解码、倍速、字幕缩放和关闭字幕");
        await Until(() => mpv.Get("aid") == "2", "未选中默认英语音轨");
        Check(mpv.Get("aid") == "2" && mpv.Get("sid") == "no", "默认音轨按语言匹配，默认字幕可关闭");
        Check(mpv.Number("width") == 640 && mpv.Get("vo-configured") == "yes", "本地 MKV 真实视频输出");
        Console.WriteLine($"{mpv.Get("mpv-version")} · {mpv.Get("current-vo")} · {mpv.Get("hwdec-current")}");
        Check(mpv.Tracks("audio").Count == 2 && mpv.Tracks("sub").Count(t => t.ExternalFile == null) == 1,
            "识别双音轨和内嵌字幕");
        var sidecar = mpv.Tracks("sub").Single(t => t.ExternalFile != null);
        Check(sidecar.ExternalFile!.EndsWith(".zh.srt") && mpv.Tracks("audio").Any(t => t.Title.Contains("英语")),
            "本地精确匹配带语言后缀的字幕，排除其他文件并显示中文音轨名称");
        Click(local.More);
        await Task.Delay(200);
        local.ChangeDecoder(DecoderMode.Software);
        await Until(() => mpv.Get("hwdec") == "no" && mpv.Get("hwdec-current") == "no", "切换软件解码失败");
        local.ChangeDecoder(DecoderMode.Auto);
        await Until(() => mpv.Get("hwdec") != "no" && mpv.Number("time-pos") > 1.4, "重新启用自动解码失败");
        Check(mpv.Number("width") == 640, "播放中切换软硬解");
        Click(local.PlayButton);
        await Until(() => mpv.Get("pause") == "yes", "暂停失败");
        mpv.Command("set", "aid", "2");
        mpv.Command("set", "sid", "1");
        mpv.SetNumber("speed", 1.5);
        await Until(() => mpv.Get("aid") == "2" && mpv.Get("sid") == "1" && mpv.Number("speed") == 1.5, "轨道或倍速切换失败");
        Check(mpv.Tracks("audio").Single(t => t.Selected).Index == 2, "音轨绝对索引、字幕及倍速切换");
        var screenshot = Path.Combine(_output, "frame.png");
        if (File.Exists(screenshot)) File.Delete(screenshot);
        mpv.Command("screenshot-to-file", screenshot, "subtitles");
        await Until(() => File.Exists(screenshot) && new FileInfo(screenshot).Length > 1000, "截图失败");
        Click(local.Screen);
        Check(local.IsFullScreen, "全屏");
        Click(local.Screen);
        Click(local.PlayButton);
        await Until(() => mpv.Get("pause") == "no", "继续播放失败");
        await Close(local);

        Show(remote);
        await Ready(remote);
        await Until(() => remote.Engine?.Get("aid") == "2", "预选第二音轨未生效");
        Check(remote.Engine!.Number("volume") == 43 && remote.AutoPlay.IsChecked == true,
            "重开主窗口后起播应用音量和连播偏好");
        await Until(() => remote.Engine?.Get("sub-text")?.Contains("拾光外挂字幕验收") == true, "服务端外挂字幕未显示");
        await Until(() => remote.Engine?.Tracks("sub").Any(t => t.Selected && t.ExternalFile != null) == true,
            "内核未确认已选择的外挂字幕轨");
        Check(remote.Engine!.Tracks("sub").Single(t => t.Selected).ExternalFile?.EndsWith("/4.vtt") == true,
            "真实拾光外挂字幕转 WebVTT，libmpv 加载并显示中文");
        await CapturePlayer(remote, "player-controls");
        remote.Seek(38);
        await Until(() => remote.Engine?.Number("time-pos") >= 38, "远程定位失败");
        await Task.Delay(650);
        await Close(remote);
        var saved = await client.DetailsAsync(movie.Id, None);
        Check(saved.ResumeTicks is >= 370_000_000 and < 500_000_000, $"服务器保存续播点 {saved.ResumeTicks}");
        Check((await client.BrowseAsync(new View(Shelf.Resume, ""), None)).Items.Any(i => i.Id == movie.Id), "继续观看列表");
        Click(main.Links.Children.OfType<Button>().First());
        await Until(() => main.ResumeRow.Children.Count > 0, "发现页缺少继续观看");
        await Task.Delay(800);
        Capture(main, "resume");
        var resumeTile = main.FeatureSteps.Children.OfType<Button>().Single(b =>
            System.Windows.Automation.AutomationProperties.GetName(b).EndsWith(movie.Name, StringComparison.Ordinal));
        Click(resumeTile);
        await Until(() => main.FeatureProgress.IsVisible && main.FeatureName.Text == movie.Name, "精选没有显示续播点");
        Check(main.FeatureProgress.Label.Contains(PlayerView.Clock(TimeSpan.FromTicks(saved.ResumeTicks).TotalSeconds))
            && Math.Abs(main.FeatureProgress.Fraction - saved.Progress) < .01, "精选进度与服务器续播点、原片片长一致");
        await Task.Delay(440);
        Capture(main, "catalog-resume");
        Click(main.Cards.Children.OfType<PosterCard>().Single(c => c.Item.Id == movie.Id));
        await Until(() => main.SubPage.Content is DetailPane { HasDetails: true, IsVisible: true },
            "有进度的影片详情未完成服务器进度复核");
        var again = (DetailPane)main.SubPage.Content;
        Check(again.Restart.IsVisible && again.StartPosition >= 37, "续播和从头播放同时可用");
        Check(again.WatchedProgress.IsVisible && again.WatchedProgress.Label.Contains("剩余"),
            "详情展示上次位置和当前版本剩余时长");
        await Task.Delay(400);
        Capture(main, "detail-resume");
        Click(main.Back);
        var resume = new PlayerView(client, new PlaybackTarget(saved, saved.MediaSources![0]),
            TimeSpan.FromTicks(saved.ResumeTicks).TotalSeconds) { Silent = true };
        Show(resume);
        await Ready(resume);
        Check(resume.Timeline.Value > 37, "从服务器续播");
        resume.Seek(82);
        await resume.Finished.WaitAsync(TimeSpan.FromSeconds(18));
        Check(resume.Completed && resume.Error == null, "末帧自然结束");
        Check((await client.DetailsAsync(movie.Id, None)).UserData?.Played == true, "服务器确认已看");
        Click(main.Links.Children.OfType<Button>().Single(b => b.Tag is View { Shelf: Shelf.Movies }));
        await Until(() => main.Cards.Children.Count == 9 && main.CatalogTools.IsVisible, "电影筛选栏缺失");
        Click(main.Watched);
        await Until(() => main.Cards.Children.Count == 1, "已看筛选未生效");
        Check(main.Cards.Children.OfType<PosterCard>().Single().Item.Id == movie.Id, "按已看状态筛选电影");
        Click(main.Unwatched);
        await Until(() => main.Cards.Children.Count == 8, "未看筛选未生效");
        await main.SetOrderAsync(CatalogOrder.CommunityRating);
        await Until(() => main.Cards.Children.OfType<PosterCard>().Count(c => c.Image.Source != null) == 7,
            "按评分排序的海报未载入");
        Check(main.Cards.Children.OfType<PosterCard>().First().Item.Name == "行星轨道", "未看影片按评分降序");
        Capture(main, "movies");
        poster = main.Cards.Children.OfType<PosterCard>().First();
        void HighlightPoster(bool enter) => poster.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount)
            { RoutedEvent = enter ? Mouse.MouseEnterEvent : Mouse.MouseLeaveEvent });
        HighlightPoster(true);
        await Task.Delay(230);
        Check(poster.OverlayActive && poster.QuickLater?.IsVisible == true && poster.QuickMenu!.IsVisible &&
            poster.QuickLater.TranslatePoint(new Point(poster.QuickLater.ActualWidth, 0), poster).X <
            poster.QuickMenu.TranslatePoint(new Point(), poster).X, "海报快捷操作独立且无重叠");
        Capture(main, "movie-actions");
        Click(main.LayoutButton);
        await Task.Delay(250);
        Capture(main, "list");
        Check(!poster.OverlayActive && !poster.QuickLater!.IsVisible, "列表模式不残留上一次的悬浮按钮");
        Check(main.Cards.Children.OfType<PosterCard>().All(c => c.ActualWidth > 540 && (c.Image.Source != null) ==
            (c.Item.ImageTag != null)), "切换简介列表复用海报并保留缺图条目");
        Click(main.LayoutButton);
        await Until(() => poster.Revealed && poster.ActualWidth < 500, "海报布局未恢复");
        HighlightPoster(true);
        Check(poster.OverlayActive && poster.QuickLater!.IsVisible && poster.QuickPlay!.IsVisible,
            "切回海报仍可直接加入清单和播放");
        HighlightPoster(false);
        Click(main.Direction);
        await Until(() => main.Cards.Children.Count == 8, "升序未生效");
        Check(main.Cards.Children.OfType<PosterCard>().First().Item.Name == "日落之后", "切换升序保留未看筛选");
        await TestCatalogFiltersAsync(main);
        var first = await client.DetailsAsync(episodes[0].Id, None);
        var playing = new PlayerView(client, new PlaybackTarget(first, first.MediaSources?.FirstOrDefault()), 0) { Silent = true };
        Show(playing);
        await Ready(playing);
        await Until(() => playing.NextItemButton.IsVisible && playing.NextItemButton.IsEnabled,
            $"从续播入口定位首集失败，季标识 {first.SeasonId}");
        Check(!playing.PreviousItemButton.IsEnabled && !playing.AutoPlay.IsChecked.GetValueOrDefault(),
            "从详情自动定位单集，首集不可向前，默认关闭连播");
        Click(playing.EpisodeButton);
        await Until(() => playing.EpisodeRows.Children.Count == 2 && playing.SidePanel.IsVisible, "选集侧栏缺失");
        await CapturePlayer(playing, "queue");
        Click(playing.InfoButton);
        await Until(() => playing.StatsPanel.IsVisible && SignalFields(playing).Count() > 32 &&
            Reading(playing, "播放版本").IsVisible, "播放信息缺失");
        await CapturePlayer(playing, "stats");
        Click(playing.InfoButton);
        playing.Volume.Value = 32;
        var english = playing.Engine!.Tracks("audio").Single(t => t.Title.Contains("英语"));
        playing.SelectAudio(english);
        playing.ChangeDecoder(DecoderMode.CopyBack);
        playing.Engine!.SetNumber("speed", 1.5);
        playing.Engine.Command("set", "mute", "yes");
        await Until(() => playing.Engine.Get("mute") == "yes" && playing.Rate.Content.ToString() == "1.5×" &&
            playing.Engine.Get("aid") == "2" && playing.Engine.Get("hwdec") == MpvEngine.DecoderOption(DecoderMode.CopyBack),
            "预设播放参数未生效");
        Click(playing.Screen);
        var handle = playing.Video.Handle;
        var previousEngine = playing.Engine;
        Click(playing.NextItemButton);
        Click(playing.NextItemButton);
        await Until(() => playing.CurrentId == episodes[1].Id && playing.Engine != previousEngine, "播放器未切换到第二集");
        await Ready(playing);
        Check(playing.IsFullScreen && playing.Video.Handle == handle && playing.Engine?.Video == previousEngine!.Video &&
              playing.Engine!.Number("volume") == 32 && playing.Engine.Number("speed") == 1.5 &&
              playing.Engine.Get("mute") == "yes", "同窗切集保留全屏、音量、静音与倍速");
        var resultingAudio = playing.Engine!.Tracks("audio").Single(t => t.Selected);
        Check(english.Id == "2" && resultingAudio.Id == "3" && resultingAudio.Language == english.Language &&
            resultingAudio.Title.Contains("英语") && playing.Engine.Get("hwdec") == MpvEngine.DecoderOption(DecoderMode.CopyBack),
            "英语从第二音轨移至第三音轨，跨集匹配语言并保留兼容硬解");
        Check(!playing.NextItemButton.IsEnabled && playing.PreviousItemButton.IsEnabled &&
              (await client.DetailsAsync(first.Id, None)).UserData?.Played != true &&
              (await client.DetailsAsync(episodes[1].Id, None)).UserData?.Played != true, "快速重复切集未误标，季末不可向后");
        Click(playing.Screen);
        Click(playing.EpisodeButton);
        Click(playing.EpisodeRows.Children.OfType<Button>().First());
        await Until(() => playing.CurrentId == first.Id, "侧栏切回首集失败");
        await Ready(playing);
        Check(playing.Engine!.Tracks("audio").Single(t => t.Selected).Id == english.Id, "反向切集重新选择英语音轨");
        playing.AutoPlay.IsChecked = true;
        playing.Seek(73);
        await Until(() => playing.StopAuto.IsVisible && playing.Timeline.Value > 72, "片尾取消连播按钮未显示");
        Click(playing.StopAuto);
        Check(!playing.StopAuto.IsVisible && playing.AutoPlay.IsChecked == false && playing.CurrentId == first.Id,
            "片尾一键取消本次连播，不退出当前集");
        playing.AutoPlay.IsChecked = true;
        playing.Seek(81);
        await Until(() => playing.CurrentId == episodes[1].Id, "末帧未自动连播下一集");
        await Ready(playing);
        Check(playing.Engine?.Video == previousEngine!.Video && (await client.DetailsAsync(first.Id, None)).UserData?.Played == true &&
              (await client.DetailsAsync(episodes[1].Id, None)).UserData?.Played != true,
            "自然连播仅标记上一集已看");
        Click(playing.PreviousItemButton);
        await Close(playing);
        Check((await client.DetailsAsync(episodes[1].Id, None)).UserData?.Played != true,
            "切集过程中关闭不会误报完播");
        await CheckRealCacheAsync(main, client);
        Click(main.SignOut);
        await Until(() => main.Client == null, "退出失败");
        Check(main.Welcome.IsVisible && main.ServerBox.Text == "" &&
            JsonSerializer.Deserialize<Preferences>(File.ReadAllText(settings)) is { Login: null, Address: "" },
            "退出保持登录的账号后同时清空地址和会话");
        main.Close();
    }

    private static async Task Ready(PlayerView player)
    {
        await Until(() => player.Timeline.Value > 0 && player.Timeline.IsEnabled || player.Error != null,
            "播放器未就绪 " + player.Info.Text, 18000);
        if (player.Error != null) throw new Exception(player.Error);
    }

    private static async Task Close(PlayerView player)
    {
        player.Close();
        await player.Finished.WaitAsync(TimeSpan.FromSeconds(15));
        if (player.Error != null) throw new Exception(player.Error);
    }

    private static async Task Contract()
    {
        var address = LibraryClient.ParseAddress("https://example.invalid/proxy/emby");
        foreach (var input in new[] { "file:///x", "https://u:p@a/", "https://h/?api_key=x", "https://h/#frag" })
        {
            try { LibraryClient.ParseAddress(input); throw new Exception("接受了无效地址"); }
            catch (LibraryException) { }
        }
        var mock = new Mock();
        var direct = new Mock();
        using var client = new LibraryClient(address, "device", mock, directHandler: direct);
        await client.LoginAsync("guest", "example", None);
        var item = JsonSerializer.Deserialize<MediaItem>("""{"Id":"item","Type":"Movie","Name":"测试"}""")!;
        await CheckArtworkAsync(client, mock, item);
        var target = new PlaybackTarget(item, new Source("source#2", "item2", null, null, null));
        Chapter[] marks = [new(0, null, "IntroStart"), new(42_000_000, null, "IntroEnd"),
            new(99_000_000, null, "CreditsStart"), new(1, null, "CreditsEnd")];
        Check(Segment.FromChapters(marks) is [{ From: 0, To: 4.2 }] &&
            new PlaybackTarget(item with { Chapters = marks }, target.Version).Chapters.Length == 0,
            "片头跳过标记、非法区间和版本隔离");
        await using (var relay = new MediaRelay(client, target))
        {
            await relay.StartAsync(None);
            using var player = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
            using var request = new HttpRequestMessage(HttpMethod.Get, relay.Video);
            request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(32, 63);
            using var response = await player.SendAsync(request);
            Check(response.StatusCode == HttpStatusCode.PartialContent && response.Headers.Location == null &&
                direct.StreamOk && !relay.Video.Contains("sample-token") && mock.StreamOk,
                "子路径、版本 ID、Range 和无令牌直链跳转");
            Check((await player.GetAsync(relay.Subtitle(1))).StatusCode == HttpStatusCode.NotFound, "拒绝未声明的字幕路径");
        }
        var reporter = new PlaybackReporter(client, target);
        await reporter.StopAsync(false);
        reporter.Record(new Sample(0, 0, false, 1, 75, false, 1, -1), true);
        Check(mock.Events.Count == 0, "未起播不覆盖进度");
        reporter = new PlaybackReporter(client, target);
        reporter.Record(new Sample(12, 50, false, 1, 75, false, 1, -1), true);
        reporter.Record(new Sample(24, 50, true, 1, 75, false, 2, 3), true);
        await reporter.StopAsync(false);
        await reporter.StopAsync(true);
        Check(mock.Events.Count is 2 or 3 && mock.Events[^1].GetProperty("PositionTicks").GetInt64() == 240000000 &&
              !mock.Events[^1].GetProperty("PlayedToCompletion").GetBoolean() &&
              mock.Events.Select((ev, i) => ev.GetProperty("EventSequence").GetInt32() == i + 1
                  && ev.GetProperty("ItemId").GetString() == "item2").All(x => x), "有序上报、停止幂等和切换版本");
        mock.Events.Clear();
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        reporter = new PlaybackReporter(client, target, pending.Task);
        for (var i = 0; i < 20; i++) reporter.Record(new Sample(i, 50, false, 1, 75, false, 1, -1), true);
        var stopped = reporter.StopAsync(false);
        Check(mock.Events.Count == 0 && !stopped.IsCompleted, "慢网切集保留样本，开始和停止不会越过上一集");
        pending.SetResult();
        await stopped.WaitAsync(TimeSpan.FromSeconds(5));
        Check(mock.Events.Count == 2 && mock.Events[0].GetProperty("PositionTicks").GetInt64() == 0 &&
              mock.Events[^1].GetProperty("PositionTicks").GetInt64() == 190000000, "慢网结束后只上报首帧和停止位置");
    }

    private sealed class Mock : HttpMessageHandler
    {
        public bool StreamOk;
        public byte[] Picture = [];
        public int PictureRequests;
        public readonly TaskCompletionSource PictureSent = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource PictureAllowed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public List<JsonElement> Events { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var uri = request.RequestUri!;
            if (uri.Host == "cdn.invalid")
            {
                StreamOk = request.Headers.Range?.ToString() == "bytes=32-63" &&
                    !request.Headers.Contains("X-Emby-Token");
                var chunk = new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = new ByteArrayContent(new byte[32]) };
                chunk.Content.Headers.ContentRange = new System.Net.Http.Headers.ContentRangeHeaderValue(32, 63, 128);
                return chunk;
            }
            if (uri.AbsolutePath.EndsWith("/AuthenticateByName"))
                return new HttpResponseMessage { Content = new StringContent(
                    """{"User":{"Id":"user","Name":"guest"},"AccessToken":"sample-token"}""", Encoding.UTF8, "application/json") };
            if (uri.AbsolutePath.EndsWith("/Images/Primary"))
            {
                Interlocked.Increment(ref PictureRequests);
                PictureSent.TrySetResult();
                await PictureAllowed.Task.WaitAsync(ct);
                return new HttpResponseMessage { Content = new ByteArrayContent(Picture) };
            }
            if (uri.AbsolutePath.EndsWith("/stream"))
            {
                StreamOk = uri.AbsolutePath == "/proxy/emby/Videos/item2/stream" && uri.Query.Contains("source%232")
                    && request.Headers.Range?.ToString() == "bytes=32-63"
                    && request.Headers.GetValues("X-Emby-Token").Single() == "sample-token";
                var response = new HttpResponseMessage(HttpStatusCode.Found);
                response.Headers.Location = new Uri("https://cdn.invalid/path");
                return response;
            }
            Events.Add(JsonSerializer.Deserialize<JsonElement>(await request.Content!.ReadAsStringAsync(ct)));
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }
    }
}
