using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Lumora.Windows.Playback;

namespace Lumora.Windows;

public partial class App : Application
{
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int key, ref int value, int size);

    internal static void DarkTitle(Window window)
    {
        int enabled = 1;
        DwmSetWindowAttribute(new WindowInteropHelper(window).Handle, 20, ref enabled, 4);
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (MainWindow != null) return;
        if (e.Args.FirstOrDefault() == "--authorize")
        {
            new MainWindow(Lumora.Windows.MainWindow.DefaultSettingsPath, e.Args.Length == 2 ? e.Args[1] : "").Show();
            return;
        }
        if (e.Args.Length == 0) { new MainWindow().Show(); return; }
        var selection = await LocalFiles.ResolveAsync(e.Args, CancellationToken.None);
        if (selection.Paths.Length == 0)
        {
            var browser = new MainWindow();
            browser.LoginError.Text = selection.Notice;
            browser.Show();
            return;
        }
        var player = new PlayerView(selection) { MomentStore = MomentBook.Files(ViewerSettings.DefaultPath) };
        player.ApplySettings(ViewerSettings.Read(ViewerSettings.DefaultPath));
        player.Standalone().Show();
    }
}
