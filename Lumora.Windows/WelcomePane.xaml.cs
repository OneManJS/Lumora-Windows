using System.Windows;
using System.Windows.Controls;

namespace Lumora.Windows;

internal partial class WelcomePane : UserControl
{
    private readonly string _instruction;

    public WelcomePane()
    {
        InitializeComponent();
        _instruction = LocalHint.Text;
        SizeChanged += (_, _) => ArrangeWelcome();
        Password.IsKeyboardFocusWithinChanged += (_, _) => ShowCapsLock();
        Password.PreviewKeyUp += (_, _) => ShowCapsLock();
        IsVisibleChanged += (_, _) => { if (!IsVisible) DragHint(false); };
    }

    private void ShowCapsLock() => CapsWarning.Visibility =
        Password.IsKeyboardFocusWithin && System.Windows.Input.Keyboard.IsKeyToggled(System.Windows.Input.Key.CapsLock)
            ? Visibility.Visible : Visibility.Collapsed;

    internal void LocalNotice(string? notice)
    {
        bool error = !string.IsNullOrWhiteSpace(notice);
        LocalHint.Text = error ? notice : _instruction;
        LocalHint.Foreground = error ? System.Windows.Media.Brushes.LightPink : (System.Windows.Media.Brush)FindResource("NavText");
        LocalHint.ToolTip = error ? notice : null;
    }

    internal void DragHint(bool active, bool append = false)
    {
        var next = active && IsVisible ? Visibility.Visible : Visibility.Collapsed;
        if (next == FileCue.Visibility) return;
        if (active) DropLabel.Text = append ? "松开以加入播放队列" : "松开即可播放";
        FileCue.Visibility = next;
    }

    private void ArrangeWelcome()
    {
        bool low = ActualHeight < 670, compact = ActualWidth < 1020;
        Scene.Width = ActualWidth * (compact ? .76 : .83);
        var scale = Math.Max(Scene.Width / Artwork.Width, ActualHeight / Artwork.Height);
        ArtScale.ScaleX = ArtScale.ScaleY = scale;
        Canvas.SetLeft(Artwork, (Scene.Width - Artwork.Width * scale) / 2);
        Canvas.SetTop(Artwork, (ActualHeight - Artwork.Height * scale) / 2);
        Form.Margin = new Thickness(42, low ? 35 : 54, 28, low ? 18 : 42);
        Mark.Width = Mark.Height = low ? 44 : 53;
        Wordmark.Margin = new Thickness(-4, 0, 0, low ? 27 : 43);
        Headline.FontSize = low ? 28 : 32;
        Headline.Margin = new Thickness(0, 0, 0, low ? 20 : 27);
        AddressRow.Margin = UserRow.Margin = new Thickness(0, 0, 0, low ? 13 : 19);
        ServerBox.Height = NameBox.Height = Password.Height = low ? 42 : 48;
        Remember.Margin = new Thickness(1, low ? 14 : 19, 0, 0);
        LocalActions.Width = Math.Clamp(ActualWidth * .405, 340, 502);
        LocalActions.Margin = new Thickness(0, 0, 0, Math.Clamp(ActualHeight * .078, 32, 100));
        LocalActions.Padding = compact ? new Thickness(17, 15, 17, 17) : new Thickness(23, 20, 23, 23);
        OpenHint.Visibility = FolderHint.Visibility = LocalActions.Width >= 463 ? Visibility.Visible : Visibility.Collapsed;
    }
}

public partial class MainWindow
{
    internal TextBox ServerBox => Welcome.ServerBox;
    internal TextBox NameBox => Welcome.NameBox;
    internal PasswordBox Password => Welcome.Password;
    internal CheckBox Remember => Welcome.Remember;
    internal Button LoginButton => Welcome.LoginButton;
    internal TextBlock LoginError => Welcome.LoginError;
    private StackPanel Fields => Welcome.Fields;

    private void ConfigureWelcome()
    {
        Welcome.LoginButton.Click += Login;
        Welcome.OpenLocal.Click += OpenFile;
        Welcome.OpenFolder.Click += (_, _) => PickLocal(true);
        void PreviewFiles(object sender, DragEventArgs e)
        {
            bool locked = ActivePlayer?.ControlsLocked == true;
            Playback.LocalFiles.DragFiles(e, locked);
            if (Welcome.IsVisible && Welcome.IsHitTestVisible)
                Welcome.DragHint(e.Handled && e.Effects != DragDropEffects.None, ActivePlayer?.IsLocal == true);
        }
        PreviewDragEnter += PreviewFiles;
        PreviewDragOver += PreviewFiles;
        // 子控件间切换目标会紧接着触发 DragEnter。按 Esc 取消时，即使指针仍在窗口内也要收起。
        PreviewDragLeave += (_, _) => Welcome.DragHint(false);
        Deactivated += (_, _) => Welcome.DragHint(false);
        Welcome.LocalSettings.Click += (_, _) =>
        {
            if (Client != null || !Fields.IsEnabled || ActivePlayer != null) return;
            Welcome.Visibility = Visibility.Collapsed;
            GuestPanel.Content = new SettingsPane(_viewer, null, next =>
            {
                next.Write(ViewerPath);
                _viewer = next;
                CloseGuestSettings(this, new RoutedEventArgs());
            }, null, clearMarks: ClearMoments);
            GuestSettings.Visibility = Visibility.Visible;
            GuestBack.Focus();
        };
    }

    private void CloseGuestSettings(object sender, RoutedEventArgs e)
    {
        GuestSettings.Visibility = Visibility.Collapsed;
        GuestPanel.Content = null;
        Welcome.Visibility = Visibility.Visible;
        Welcome.LocalSettings.Focus();
    }
}
