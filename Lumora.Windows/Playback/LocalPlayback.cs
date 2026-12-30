using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;

namespace Lumora.Windows.Playback;

internal partial class PlayerView
{
    private sealed class LocalEntry(string path)
    {
        internal string Path { get; } = path;
        internal string? Identity { get; set; }
        internal double Position { get; set; }
        internal double Duration { get; set; }
        internal bool Finished { get; set; }
        internal bool Failed { get; set; }
    }

    private readonly List<LocalEntry> _files = [];
    private LocalEntry? _local;
    private string? _localNotice;
    private bool _adding;
    private string? _file => _local?.Path;
    internal bool IsLocal => _local != null;
    internal int FileCount => _files.Count;
    internal int FileIndex => _local == null ? -1 : _files.IndexOf(_local);

    public PlayerView(string file) : this(new LocalSelection([file])) { }

    internal PlayerView(LocalSelection files) : this()
    {
        if (files.Paths.Length == 0) throw new ArgumentException("请选择本地视频。", nameof(files));
        _localNotice = files.Notice;
        _files.AddRange(files.Paths.Select(path => new LocalEntry(path)));
        _local = _files[0];
        Movie.Text = Path.GetFileName(_file);
        UpdateTitle();
        QueueLabel.Text = "队列";
        PreviousItemButton.ToolTip = "上一个文件（P）";
        NextItemButton.ToolTip = "下一个文件（N）";
        EpisodeButton.ToolTip = "本地播放队列（E）";
        AutoLabel.Text = "连续播放队列";
        AutomationProperties.SetName(AutoPlay, AutoLabel.Text);
        AutoPlay.IsChecked = true;
        AutoPlay.Checked += (_, _) => RefreshNextCard();
        AutoPlay.Unchecked += (_, _) => RefreshNextCard();
        AutoPlay.IsEnabled = true;
        PlayingNow.Content = "当前";
        PlayingNow.ToolTip = "定位到当前视频";
        ShowSeasons.Visibility = Visibility.Collapsed;
        SetupFileSearch();
        AddFiles.Visibility = AddFolder.Visibility = Visibility.Visible;
    }

    private void ShowFileNotice()
    {
        if (_local == null) return;
        bool wasFailed = _local.Failed;
        _local.Failed = false;
        if (wasFailed && EpisodePanel.IsVisible) RenderFiles(FileIndex);
        if (_localNotice != null) Notify(_localNotice);
        else if (_start <= 0 && FileCount > 1) Notify(FileNotice);
        _localNotice = null;
    }

    private string FileNotice => Info.MaxWidth switch
    {
        < 100 => $"队列  {FileIndex + 1}/{FileCount}",
        < 200 => $"本地队列   {FileIndex + 1} / {FileCount}",
        _ => $"本地队列   {FileIndex + 1} / {FileCount}    按 E 查看"
    };

    private void PickMore(object sender, RoutedEventArgs e) => AddMore(sender == AddFolder);

    private void AddMore(bool folder)
    {
        if (!IsLocal || _stopping || _adding || _switching) return;
        var selected = LocalFiles.Pick(Window.GetWindow(this), folder);
        if (selected.Length > 0) _ = AppendLocalAsync(selected);
    }

    internal async Task AppendLocalAsync(string[] paths)
    {
        if (_stopping || !IsLocal || paths.Length == 0) return;
        if (_adding) { Notify("请等上一批文件添加完成"); return; }
        _adding = true;
        var ct = _lifetime.Token;
        try
        {
            var selection = await LocalFiles.ResolveAsync(paths, ct);
            if (_stopping || ct.IsCancellationRequested) return;
            var set = _files.Select(e => e.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            int added = 0;
            bool full = false;
            foreach (var path in selection.Paths)
            {
                if (!set.Add(path)) continue;
                if (_files.Count >= LocalFiles.Capacity) { full = true; break; }
                _files.Add(new LocalEntry(path));
                added++;
            }
            var message = full ? $"队列最多 {LocalFiles.Capacity} 项" : selection.Notice ??
                (added > 0 ? $"已添加 {added} 个视频，按 E 查看" : "这些文件已在队列中");
            Notify(message);
            UpdateQueue();
            if (EpisodePanel.IsVisible) RenderFiles();
            if (_failed) ShowFailureFile();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        finally { _adding = false; }
    }

    private bool LocalCommand(Key key, ModifierKeys modifiers)
    {
        if (!IsLocal || _switching || _stopping) return false;
        if (key == Key.E && modifiers == ModifierKeys.Control) { FocusFileSearch(); return true; }
        if (key == Key.O && (modifiers == ModifierKeys.Control || modifiers == (ModifierKeys.Control | ModifierKeys.Shift)))
        {
            AddMore(modifiers.HasFlag(ModifierKeys.Shift));
            return true;
        }
        if (modifiers != ModifierKeys.None) return false;
        if (key == Key.E && (_ready || _failed)) { ToggleFileList(); return true; }
        if (!_failed || key is not (Key.N or Key.P)) return false;
        RequestRelativeFile(key == Key.N ? 1 : -1);
        return true;
    }

    private void ShowFailureFile()
    {
        if (!IsLocal) return;
        _local!.Failed = true;
        RetryFile.Visibility = FileCount > 1 ? Visibility.Visible : Visibility.Collapsed;
        RetryFile.Content = CanMove(1) ? "下一个" : "上一个";
        RetryFile.ToolTip = CanMove(1) ? "跳到下一个文件（N）" : "返回上一个文件（P）";
    }

    private void AnotherFile(object sender, RoutedEventArgs e) => RequestRelativeFile(CanMove(1) ? 1 : -1);

    private void RequestRelativeFile(int delta)
    {
        if (CanMove(delta)) RequestFile(_files[delta == 1 ? NextFileIndex : FileIndex - 1]);
    }

    private void RequestFile(LocalEntry file, bool playNow = false)
    {
        if (_stopping || _switching || _local == null || _local == file || !_files.Contains(file) ||
            !_ready && !(_failed && Recovery.IsVisible)) return;
        _operation = SwitchFileAsync(file, playNow);
    }

    private async Task SwitchFileAsync(LocalEntry file, bool playNow)
    {
        _switching = true;
        _timer.Stop();
        DismissMenu();
        ReleaseSpeed();
        _panelRevision++;
        bool recovering = _failed;
        var tuning = _latestTuning;
        var paused = !playNow && !_completed && (_pauseTarget ?? _last?.Paused ?? false);
        if (!recovering && Engine is { } engine)
        {
            tuning = CurrentTuning(engine);
            if (!_completed) engine.Command("set", "pause", "yes");
        }
        SidePanel.IsEnabled = Controls.IsEnabled = PlayerLinks.IsEnabled = false;
        Recovery.Visibility = Video.Visibility = Visibility.Hidden;
        Loading.Visibility = Visibility.Visible;
        LoadingText.Text = PlaybackStatus.Text = "正在切换文件…";
        WaitTime.Text = "";
        Error = null;
        try
        {
            if (recovering) await _releaseOnFailure;
            else await StopSessionAsync(keepVideo: true);
            if (_stopping) return;
            ResetMedia();
            NewItemTimer();
            _local = file;
            _skipTimer.Reset();
            _retryTracks = null;
            _keepPaused = paused;
            RestartRequested = false;
            _start = file.Position;
            Movie.Text = Path.GetFileName(file.Path);
            UpdateTitle();
            UpdateQueue();
            if (EpisodePanel.IsVisible) RenderFiles(FileIndex);
            await StartPlaybackAsync(tuning);
        }
        catch (Exception)
        {
            if (!_stopping) Fail("切换本地视频失败，请检查文件或返回重新选择。");
        }
        finally
        {
            _switching = false;
            if (!_stopping)
            {
                SidePanel.IsEnabled = true;
                Controls.IsEnabled = _ready;
                _lastMove = Environment.TickCount64;
            }
        }
    }

    private void RememberLocal()
    {
        if (_local == null || _last == null) return;
        _local.Finished = _completed && !_failed;
        _local.Duration = _last.Duration;
        _local.Position = !_local.Finished && _last.Position > 0 &&
            (_last.Duration <= 0 || _last.Position < _last.Duration - 1) ? _last.Position : 0;
    }
}
