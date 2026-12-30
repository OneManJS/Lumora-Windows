using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;

namespace Lumora.Windows.Playback;

internal partial class PlayerView
{
    private MpvEngine? _capturing;
    internal string? ScreenshotFolder { get; set; }
    internal string? LastScreenshot { get; private set; }

    private string EnsurePictureFolder()
    {
        var path = ScreenshotFolder;
        if (path == null)
        {
            var pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures,
                Environment.SpecialFolderOption.DoNotVerify);
            if (string.IsNullOrWhiteSpace(pictures)) throw new DirectoryNotFoundException();
            path = Path.Combine(pictures, "拾光截图");
        }
        return Directory.CreateDirectory(path).FullName;
    }

    private async void OpenPictureFolder()
    {
        try
        {
            var folder = await Task.Run(EnsurePictureFolder);
            if (!_stopping) Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true, Verb = "open" });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or ArgumentException)
        {
            Notify("无法打开截图目录，请检查图片文件夹权限");
        }
    }

    private void TakeSnapshot(object sender, RoutedEventArgs e) =>
        SaveFrame((Keyboard.Modifiers & ModifierKeys.Shift) == 0);

    internal async void SaveFrame(bool subtitles)
    {
        if (Engine is not { } mpv || _capturing == mpv || !_ready || _switching || _stopping) return;
        if (SwitchingAngle || _seekPending || mpv.Get("seeking") == "yes" || mpv.Number("width") <= 0)
        {
            ShowAction("请等视频画面就绪后再截图");
            return;
        }
        _capturing = mpv;
        SnapshotButton.IsEnabled = false;
        LastScreenshot = null;
        try
        {
            // 文件名不含影片名、服务器地址或用户输入。Windows 的图片库可能重定向到较慢的磁盘。
            var position = Clock(mpv.Number("time-pos")).Replace(':', '-');
            var name = $"拾光 {DateTime.Now:yyyyMMdd-HHmmss-fff} {position} {(subtitles ? "含字幕" : "纯画面")} " +
                Guid.NewGuid().ToString("N")[..8] + ".png";
            var directory = await Task.Run(EnsurePictureFolder);
            if (!_ready || _switching || _stopping || Engine != mpv) { Complete(false); return; }
            var file = Path.Combine(directory, name);
            mpv.CommandWithReply(ok => Complete(ok, file), "screenshot-to-file", file, subtitles ? "subtitles" : "video");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Complete(false);
        }

        void Complete(bool saved, string? file = null)
        {
            if (_capturing != mpv) return;
            _capturing = null;
            if (Engine != mpv || _stopping || _switching || !_ready) return;
            SnapshotButton.IsEnabled = true;
            if (saved) LastScreenshot = file;
            var message = saved ? "已保存到“图片”中的“拾光截图”" : "截图失败，请检查图片文件夹权限或磁盘空间";
            Notify(message);
            ShowAction(message);
        }
    }
}
