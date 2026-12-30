using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace Lumora.Windows.Playback;

internal partial class PlayerView
{
    private CancellationTokenSource? _dialogueRead;
    private (MpvEngine Engine, int Revision, string? Id)? _dialogueTrack;
    private string? _dialogueId;
    private string? _dialogueLoop;
    private double _loopDelay;
    internal DialoguePane? Dialogue { get; private set; }

    private void ShowDialogue()
    {
        if (_stopping || _switching || !_ready || Engine is not { } mpv || ControlsLocked) return;
        if (IsMini) SetMini(false);
        if (Dialogue == null)
        {
            _panelRevision++;
            HideOptions();
            EpisodePanel.Visibility = StatsPanel.Visibility = RoomView.Visibility = Visibility.Collapsed;
            EpisodeButton.Foreground = Brushes.White;
            InfoButton.Background = Brushes.Transparent;
            PanelTitle.Text = "台词本";
            SidePanel.Width = 354;
            SidePanel.Visibility = Visibility.Visible;
            Dialogue = new DialoguePane();
            Dialogue.Jump += JumpToCue;
            Dialogue.RepeatRequested += RepeatCue;
            Dialogue.NativeStep += SeekDialogue;
            PanelPages.Children.Add(Dialogue);
            UpdateDialogue(mpv);
        }
        WakeControls();
        var pane = Dialogue;
        _ = Dispatcher.InvokeAsync(() =>
        {
            if (pane != Dialogue || !pane.IsVisible || _stopping || _switching) return;
            pane.Filter.Focus();
            pane.Filter.SelectAll();
        }, DispatcherPriority.Loaded);
    }

    private void HideDialogue()
    {
        if (Dialogue is not { } pane) return;
        _dialogueRead?.Cancel();
        _dialogueRead = null;
        _dialogueTrack = null;
        _dialogueId = null;
        Engine?.WatchDialogue(false);
        if (pane.IsKeyboardFocusWithin && !_stopping) Focus();
        pane.Reset("", "");
        pane.Jump -= JumpToCue;
        pane.RepeatRequested -= RepeatCue;
        pane.NativeStep -= SeekDialogue;
        PanelPages.Children.Remove(pane);
        Dialogue = null;
    }

    private void UpdateDialogue(MpvEngine mpv)
    {
        if (_dialogueLoop != null && (_dialogueLoop != mpv.Get("sid") || _loopDelay != mpv.Number("sub-delay")))
            ClearLoop(false);
        if (Dialogue is not { } pane || _switching || _stopping) return;
        var id = mpv.Get("sid");
        if (_dialogueTrack != (mpv, mpv.TrackRevision, id))
        {
            var track = mpv.Tracks("sub").FirstOrDefault(t => t.Selected);
            bool changed = _dialogueTrack?.Engine != mpv || _dialogueId != track?.Id || _dialogueTrack?.Id != id;
            _dialogueId = track?.Id;
            _dialogueTrack = (mpv, mpv.TrackRevision, id);
            if (changed) LoadDialogue(mpv, pane, id, track);
        }
        var delay = mpv.Number("sub-delay");
        double position = PlaybackPosition;
        if (pane.Live && !_seekPending && mpv.TakeDialogue(position - delay) is { } cue) pane.Receive(cue);
        pane.Update(position, delay, CanEditTime, CanEditTime && Room == null && !_openingRoom, _dialogueLoop != null);
    }

    private async void LoadDialogue(MpvEngine mpv, DialoguePane pane, string? id, Track? track)
    {
        _dialogueRead?.Cancel();
        mpv.WatchDialogue(false);
        if (track == null)
        {
            pane.Reset("还没有开启主字幕", "按 S 选择字幕，或把本地字幕文件拖到视频上。");
            return;
        }
        string? codec = mpv.TrackData.FirstOrDefault(t => t.GetValueOrDefault("type") == "sub" &&
            t.GetValueOrDefault("id") == track.Id)?.GetValueOrDefault("codec");
        if (codec is "hdmv_pgs_subtitle" or "dvd_subtitle" or "dvb_subtitle" or "xsub")
        {
            pane.Reset("图片字幕不能搜索", "按 S 换成文字字幕后即可查看台词。");
            return;
        }
        string? file = null;
        byte[]? data = null;
        if (track.ExternalFile is { } path)
        {
            if (_external.TryGetValue(path, out int index)) data = _relay?.Captions.Get(index);
            else if (_localFiles.Contains(path) || IsSidecar(path)) file = path;
        }
        pane.Reset("正在整理台词…", "");
        using var read = _dialogueRead = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        try
        {
            var cues = file == null && data == null ? [] :
                await Task.Run(() => DialogueScript.Read(file, data, read.Token), read.Token);
            if (_dialogueRead != read || read.IsCancellationRequested || Dialogue != pane || mpv != Engine ||
                mpv.Get("sid") != id || _stopping || _switching) return;
            pane.ShowLines(cues, mpv.Number("sub-delay"));
            if (cues.Length == 0) mpv.WatchDialogue(true);
        }
        catch (OperationCanceledException) when (read.IsCancellationRequested) { }
        finally { if (_dialogueRead == read) _dialogueRead = null; }
    }

    private bool IsSidecar(string path)
    {
        if (_file == null || !Path.IsPathFullyQualified(path) || !LocalFiles.IsSubtitle(path)) return false;
        try
        {
            string? root = Path.GetDirectoryName(Path.GetFullPath(_file));
            string? directory = Path.GetDirectoryName(Path.GetFullPath(path));
            if (root == null || directory == null) return false;
            if (!SameFile(root, directory) && !(SameFile(root, Path.GetDirectoryName(directory)) &&
                LocalFiles.IsSubtitleFolder(Path.GetFileName(directory)))) return false;
            return Path.GetFileName(path).StartsWith(Path.GetFileNameWithoutExtension(_file) + ".", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException) { return false; }
    }

    private bool CanUseDialogue() => CanEditTime && !ControlsLocked && Dialogue is { IsVisible: true } &&
        Engine == _dialogueTrack?.Engine && Engine?.Get("sid") == _dialogueTrack?.Id && HasPrimary();

    private void JumpToCue(DialogueCue cue)
    {
        if (!CanUseDialogue()) return;
        double start = cue.Start + Engine!.Number("sub-delay");
        if (start > SeekCadence.LastTarget(Timeline.Maximum) || start + cue.End - cue.Start <= 0)
        {
            ShowAction("此句超出可定位范围");
            return;
        }
        if (_dialogueLoop != null) ClearLoop(false);
        Seek(Math.Max(0, start + Math.Min(.02, (cue.End - cue.Start) / 3)));
        Focus();
    }

    private void RepeatCue(DialogueCue? cue)
    {
        if (!CanUseDialogue() || Engine is not { } engine || Room != null || _openingRoom) return;
        if (cue == null) { ClearLoop(true); Focus(); return; }
        if (_afterItem) { ShowAction("已设为播完就停，请先取消定时"); return; }
        var delay = engine.Number("sub-delay");
        double start = Math.Max(0, cue.Start + delay);
        double end = Math.Min(cue.End + delay, Timeline.Maximum - .1);
        if (end - start < .5 || start > SeekCadence.LastTarget(Timeline.Maximum) || _seekPending)
        {
            ShowAction(_seekPending ? "请等定位完成后再复读" : "此句过短或离片尾太近");
            return;
        }
        ClearLoop(false);
        _dialogueLoop = engine.Get("sid");
        _loopDelay = delay;
        _skipTimer.ClearCountdown();
        BeginLoop(engine, start, end);
        if (Looping && (_pauseTarget ?? engine.Get("pause") == "yes")) PlayPause(this, new RoutedEventArgs());
        Focus();
    }

    internal void StepDialogue(int step)
    {
        if (Dialogue != null) Dialogue.Navigate(step);
        else SeekDialogue(step);
    }

    private void SeekDialogue(int step)
    {
        if (!CanEditTime || Engine is not { } mpv || ControlsLocked || _seekPending || _seeks.Waiting) return;
        if (!HasPrimary()) { ShowAction("按 S 先选择主字幕"); return; }
        if (Room != null || _openingRoom) { ShowAction("一起看时请用进度条定位"); return; }
        CancelWaiting();
        ClearLoop(false);
        _frameRevision++;
        _seekTarget = null;
        _skipTimer.ClearCountdown();
        if (_comments != null) ClearCommentOverlay();
        NextNotice?.Hide();
        double before = PlaybackPosition;
        int revision = _frameRevision;
        // 内嵌轨只交给内核查找已有时间戳，不扫描视频或另开网络请求。
        mpv.CommandWithReply(ok =>
        {
            if (mpv != Engine || revision != _frameRevision || _switching || _stopping) return;
            if (!ok) ShowAction("当前字幕无法定位到相邻台词");
            else _ = FinishDialogueStep(mpv, before, revision);
        }, "sub-seek", step < 0 ? "-1" : "1");
        ShowAction(step < 0 ? "上一句" : "下一句");
    }

    private async Task FinishDialogueStep(MpvEngine mpv, double before, int revision)
    {
        await Task.Delay(280);
        if (mpv != Engine || revision != _frameRevision || _switching || _stopping || !_ready) return;
        if (mpv.Get("seeking") == "yes") return;
        double target = PlaybackPosition;
        if (Math.Abs(target - before) < .005 && mpv.Get("pause") == "yes") ShowAction("没有可定位的相邻台词");
        else
        {
            _skipTimer.ManualSeek(target, _segments);
            RememberJump(before, target, false);
        }
    }
}
