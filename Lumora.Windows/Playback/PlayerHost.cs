using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Shell;
using Lumora.Windows.Server;

namespace Lumora.Windows.Playback;

internal partial class PlayerView
{
    private readonly TaskCompletionSource _finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private WindowState _previous;
    private MaximizedFrame? _maximizedFrame;
    private WindowChrome? _chrome;
    private ResizeMode _resize;
    private int _loadingRevision;
    private WindowStyle _style;
    internal Task Finished => _finished.Task;
    internal event Action<PlayerView>? Returning;
    internal bool IsFullScreen => _fullscreen;
    internal Sample? LastSample => _last;
    internal PlaybackTarget? Target => _target;
    internal bool IsStopping => _stopping;

    private void ConfigureSurface()
    {
        ConfigureInput();
        Controls.IsEnabledChanged += (_, args) =>
        {
            if (args.NewValue is false && ControlsLocked)
            {
                EndScreenLock();
                if (_fullscreen && !_stopping && !_failed) ShowOverlays(this, EventArgs.Empty);
            }
            if (args.NewValue is false && !_stopping && !_failed) _taskbar?.Waiting();
        };
        TimelineMarks.SizeChanged += (_, _) => DrawMarkers();
        OptionScroll.SizeChanged += (_, e) => SkipPanel?.AdaptHeight(e.NewSize.Height);
        SizeChanged += (_, _) => AdaptPlayer();
        SizeChanged += DeferWindowBars;
        Focusable = true;
        PreviewMouseDown += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.XButton1) return;
            e.Handled = true;
            if (ControlsLocked) { RemindUnlock(); return; }
            Close();
        };
    }

    private void UpdateTitle()
    {
        if (Window.GetWindow(this) is { } window) window.Title = $"{Movie.Text} · {DesktopIdentity.Current.Label}";
    }

    private void BeginLoading()
    {
        Recovery.Visibility = Visibility.Collapsed;
        _capturing = null;
        SnapshotButton.IsEnabled = false;
        VersionButton.IsEnabled = false;
        PlayerLinks.IsEnabled = true;
        _pauseTarget = null;
        _minimizedPlayback = false;
        _wheelDelta = 0;
        _requestedSpeed = null;
        _seeks.Clear();
        _seekTarget = null;
        _lastVolume = -1;
        _actionTop = 16;
        _adjustments.Clear();
        _zoomStep = _rotation = 0;
        CancelPreview();
        _pictures.Clear();
        ResetFrames();
        _bufferedAt = 0;
        BufferedBar.Width = 0;
        _singleClick.Stop();
        CancelDrag();
        Loading.Header = OpeningLabel();
        Loading.Artwork ??= CachedOpeningArt();
        Loading.Visibility = Visibility.Visible;
        Controls.IsEnabled = MiniPlay.IsEnabled = false;
        Video.Visibility = Visibility.Hidden;
        PlaybackStatus.Text = LoadingText.Text = _changingVersion ? "正在切换版本…" :
            _switching ? IsLocal ? "正在切换文件…" : FromLater ? "正在切换影片…" : "正在切换剧集…" : "正在打开影片…";
        _timer.Interval = TimeSpan.FromMilliseconds(24);
        WaitTime.Text = "";
        CancelOpening.Visibility = Visibility.Collapsed;
        ResetPrebuffer();
        _ = ShowSlowOpeningAsync(++_loadingRevision, _lifetime.Token);
    }

    private async Task ShowSlowOpeningAsync(int revision, CancellationToken ct)
    {
        long start = Environment.TickCount64;
        try
        {
            await Task.Delay(1200, ct);
            while (!ct.IsCancellationRequested && !_ready && !_failed && revision == _loadingRevision)
            {
                if (_firstFrameAvailable) break;
                LoadingText.Text = ResolveTarget != null ? "正在读取片源" :
                    Engine == null ? "正在启动播放内核" :
                    _relay?.Stage == StreamStage.WaitingForServer ? "正在等待媒体服务器响应" :
                    Engine.Get("paused-for-cache") == "yes" ? NetworkBuffer.Waiting(Engine) :
                    _relay?.Stage == StreamStage.Redirecting ? "正在连接直链片源" :
                    _relay?.Stage == StreamStage.Reading ? "正在读取视频数据" : "正在打开影片";
                WaitTime.Text = $"  ·  已等待 {(Environment.TickCount64 - start) / 1000} 秒";
                CancelOpening.Visibility = IsMini ? Visibility.Collapsed : Visibility.Visible;
                await Task.Delay(1000, ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    private void ShowFrame()
    {
        Video.Visibility = Visibility.Visible;
        Loading.Visibility = Visibility.Collapsed;
        Loading.Artwork = null;
        Controls.IsEnabled = true;
        SnapshotButton.IsEnabled = true;
        SetRoomControls();
        ReadMoments();
        ApplyWindowBars();
        // 换片后重建当前标签页，已离开可视树的调色滑块和按钮不能再操作新的播放内核。
        if (_selectedTab != null && OptionsPanel.IsVisible) SwitchOptions(_selectedTab, new RoutedEventArgs());
        ShowFileNotice();
        AdaptPlayer();
        _timer.Interval = TimeSpan.FromMilliseconds(80);
        PlaybackStatus.Text = "";
    }

    internal Window Standalone()
    {
        var window = new Window
        {
            Style = (Style)FindResource("Shell"),
            Title = Movie.Text,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Width = Math.Min(1180, SystemParameters.WorkArea.Width),
            Height = Math.Min(760, SystemParameters.WorkArea.Height),
            MinWidth = 820,
            MinHeight = 480,
            Content = this
        };
        WindowChrome.SetWindowChrome(window, new WindowChrome
        {
            CaptionHeight = 48, ResizeBorderThickness = new Thickness(6),
            UseAeroCaptionButtons = false, GlassFrameThickness = new Thickness(0)
        });
        window.AllowDrop = true;
        window.PreviewDragOver += (_, e) => LocalFiles.DragFiles(e, ControlsLocked);
        window.PreviewDrop += (_, e) =>
        {
            if (LocalFiles.Drop(e, ControlsLocked) is not { } files) return;
            if (files.Length == 1 && AddCompanionFile(files[0], e.KeyStates)) return;
            if (IsLocal) _ = AppendLocalAsync(files);
        };
        window.SourceInitialized += (_, _) => App.DarkTitle(window);
        window.Closing += (_, e) =>
        {
            if (Finished.IsCompleted) return;
            e.Cancel = true;
            Close();
        };
        ReturnButton.ToolTip = "关闭播放（Esc）";
        CancelPlayback.Content = "关闭播放";
        _ = CloseStandaloneAsync(window);
        return window;
    }

    private async Task CloseStandaloneAsync(Window window)
    {
        await Finished;
        if (Error != null && !Silent) MessageBox.Show(window, Error, DesktopIdentity.Current.Name, MessageBoxButton.OK, MessageBoxImage.Information);
        window.Close();
    }

    private void ReturnToBrowser(object sender, RoutedEventArgs e) => Close();
    private void MinimizePlayer(object sender, RoutedEventArgs e) =>
        SystemCommands.MinimizeWindow(Window.GetWindow(this));

    private void MaximizePlayer(object sender, RoutedEventArgs e)
    {
        var host = Window.GetWindow(this);
        if (_fullscreen) { FullScreen(sender, e); return; }
        if (host.WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(host);
        else SystemCommands.MaximizeWindow(host);
    }

    private void FullScreen(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is not { } host) return;
        CancelDrag();
        _singleClick.Stop();
        DismissMenu();
        if (IsFloating) SetFloating(false, restoreScreen: false);
        else if (IsMini) SetMini(false);
        _fullscreen = !_fullscreen;
        if (_fullscreen)
        {
            _previous = host.WindowState;
            _maximizedFrame = _previous == WindowState.Maximized ? MaximizedFrame.Capture(host) : null;
            _chrome = WindowChrome.GetWindowChrome(host);
            _style = host.WindowStyle;
            _resize = host.ResizeMode;
            WindowChrome.SetWindowChrome(host, null);
            host.WindowStyle = WindowStyle.None;
            host.ResizeMode = ResizeMode.NoResize;
            if (_previous == WindowState.Maximized && _maximizedFrame?.Apply(host, true) != true)
                host.WindowState = WindowState.Normal;
            host.WindowState = WindowState.Maximized;
            Screen.Content = "\uE73F";
            _lastMove = Environment.TickCount64;
            EnterOverlay(host);
        }
        else
        {
            ExitOverlay(host);
            host.WindowStyle = _style;
            host.ResizeMode = _resize;
            WindowChrome.SetWindowChrome(host, _chrome);
            if (_previous == WindowState.Maximized && host.WindowState == WindowState.Maximized &&
                _maximizedFrame?.Apply(host, false) != true) host.WindowState = WindowState.Normal;
            _maximizedFrame = null;
            host.WindowState = _previous;
            Screen.Content = "\uE740";
            Controls.Visibility = PlayerBar.Visibility = Visibility.Visible;
            Cursor = null;
            ApplyWindowBars();
        }
        if (host is MainWindow main) main.RefreshWindowFrame();
    }
}
