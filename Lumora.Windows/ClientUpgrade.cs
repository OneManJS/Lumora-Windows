using System.Diagnostics;
using System.IO;
using System.Windows;
using Lumora.Windows.Server;

namespace Lumora.Windows;

public partial class MainWindow
{
    private CancellationTokenSource? _download;

    private void ResetUpgrade()
    {
        _download?.Cancel();
        Upgrade.Visibility = Visibility.Collapsed;
    }

    private async Task DiscoverUpgradeAsync(LibraryClient client, CancellationToken ct)
    {
        try
        {
            var release = await client.ReleaseAsync(ct);
            if (client == Client && !ct.IsCancellationRequested && release.IsNewer(LibraryClient.ClientVersion))
            {
                Upgrade.ToolTip = $"可更新至 {release.Version}";
                Upgrade.Visibility = Visibility.Visible;
            }
        }
        catch (Exception) { /* 老版服务端没有此接口，后台检查失败不干扰观影。 */ }
    }

    internal async void StartUpgrade(object sender, RoutedEventArgs e)
    {
        if (_download != null)
        {
            if (MessageBox.Show(this, "是否取消当前更新请求？", Identity.Name, MessageBoxButton.YesNo) == MessageBoxResult.Yes)
                _download?.Cancel();
            return;
        }
        var client = Client;
        if (client == null) return;
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _download = cancel;
        cancel.CancelAfter(TimeSpan.FromMinutes(10));
        try
        {
            Upgrade.Content = "检查中";
            var info = await client.ReleaseAsync(cancel.Token);
            cancel.Token.ThrowIfCancellationRequested();
            if (!info.IsNewer(LibraryClient.ClientVersion))
            {
                Upgrade.Visibility = Visibility.Collapsed;
                MessageBox.Show(this, "当前版本 " + LibraryClient.ClientVersion + "，暂无可用更新。", Identity.Name);
                return;
            }
            var url = WindowsRelease.SecureUrl(info.DownloadUrl);
            var verified = info.VerifiedDownload && (client.Address.Scheme == "https" || client.Address.IsLoopback);
            var action = verified ? "下载并校验文件？" : "在默认浏览器打开下载页？请自行核对发布者和安装包。";
            var source = Identity.Pinned && url.Host == client.Address.Host ? Identity.Label : url.IdnHost;
            var notes = info.Notes is { Length: > 1000 } longText ? longText[..1000] : info.Notes;
            if (MessageBox.Show(this, $"当前 {LibraryClient.ClientVersion}  →  最新 {info.Version}\n\n{notes}\n\n来源 {source}\n{action}",
                Identity.Name, MessageBoxButton.YesNo, MessageBoxImage.Information, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            cancel.Token.ThrowIfCancellationRequested();
            if (!verified)
            {
                Process.Start(new ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true });
                return;
            }
            var zip = url.AbsolutePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                FileName = $"Lumora-Windows-{info.Version}" + (zip ? ".zip" : "-Setup.exe"),
                Filter = zip ? "便携包|*.zip" : "安装包|*.exe",
                Title = "选择保存位置（请使用新文件名）", AddExtension = true, OverwritePrompt = false
            };
            if (dialog.ShowDialog(this) != true) return;
            if (File.Exists(dialog.FileName)) throw new LibraryException("该位置已有同名文件，请更换文件名后重试。");
            Upgrade.Visibility = Visibility.Visible;
            Upgrade.Content = "下载中";
            Upgrade.ToolTip = "点击取消下载";
            var progress = new Progress<int>(percent => { if (_download == cancel) Upgrade.Content = $"{percent}%"; });
            await info.DownloadAsync(dialog.FileName, progress, cancel.Token);
            if (!cancel.IsCancellationRequested)
                MessageBox.Show(this, $"文件校验通过，已保存至\n{dialog.FileName}\n\n请退出播放器后" +
                    (zip ? "完整解压便携包。" : "运行安装包完成升级。"), Identity.Name);
        }
        catch (OperationCanceledException) { if (Client == client && IsVisible) ShowNotice("已取消更新或请求超时。"); }
        catch (Exception ex)
        {
            if (!cancel.IsCancellationRequested)
                MessageBox.Show(this, ex is LibraryException { Status: System.Net.HttpStatusCode.NotFound }
                    ? "此服务端尚未支持 Windows 更新。" : LibraryClient.Error(ex), Identity.Name);
        }
        finally
        {
            _download = null;
            Upgrade.Content = "更新";
            Upgrade.ToolTip = "查看更新";
        }
    }
}
