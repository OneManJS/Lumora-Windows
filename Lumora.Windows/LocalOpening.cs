using System.Windows;
using Lumora.Windows.Playback;

namespace Lumora.Windows;

public partial class MainWindow
{
    private CancellationTokenSource? _localOpening;

    private void OpenFile(object sender, RoutedEventArgs e) => PickLocal(false);

    private void PickLocal(bool folder)
    {
        if (_quitting) return;
        var paths = LocalFiles.Pick(this, folder);
        if (paths.Length > 0) _ = OpenLocalAsync(paths);
    }

    private void DropFile(object sender, DragEventArgs e)
    {
        Welcome.DragHint(false);
        if (LocalFiles.Drop(e, ActivePlayer?.ControlsLocked == true) is not { } files) return;
        if (files.Length == 1 && ActivePlayer?.AddCompanionFile(files[0], e.KeyStates) == true) return;
        _ = OpenLocalAsync(files);
    }

    internal async Task OpenLocalAsync(string[] paths)
    {
        if (_quitting || paths.Length == 0) return;
        if (ActivePlayer is { IsLocal: true } queue) { await queue.AppendLocalAsync(paths); return; }
        if (ActivePlayer is { IsDocked: false }) return;
        if (Client == null) Welcome.LocalNotice(null);
        _localOpening?.Cancel();
        using var request = _localOpening = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        var revision = _playRevision;
        try
        {
            var selection = await LocalFiles.ResolveAsync(paths, request.Token);
            if (request.IsCancellationRequested || revision != _playRevision || _quitting) return;
            if (selection.Paths.Length == 0)
            {
                if (Client != null) ShowNotice(selection.Notice!);
                else Welcome.LocalNotice(selection.Notice);
                return;
            }
            if (!CanStartPlayback()) return;
            var player = new PlayerView(selection)
            {
                LocalSettingsPath = ViewerPath,
                MomentStore = MomentBook.Files(ViewerPath)
            };
            player.ApplySettings(_viewer);
            _ = PresentAsync(player);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        finally { if (request == _localOpening) _localOpening = null; }
    }
}
