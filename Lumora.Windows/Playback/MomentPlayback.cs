using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Lumora.Windows.Playback;

internal partial class PlayerView
{
    private sealed record MomentSlot(MomentBook Book, string Key);
    private readonly MomentBook _temporaryMarks = MomentBook.Session();
    private MomentSlot? _momentSlot;
    private Moment[] _marks = [];
    private Task _momentWrite = Task.CompletedTask;
    private bool _momentBusy;
    private int _momentRevision;
    private string _markNote = "";
    internal MomentBook MomentStore { get; set; } = MomentBook.Session();
    internal MomentPane? MarksPane { get; private set; }
    internal IReadOnlyList<Moment> Marks => _marks;
    internal bool MarksReady => !_momentBusy && _momentSlot != null;

    internal bool MomentKey(Key key, ModifierKeys modifiers)
    {
        if (key != Key.B) return false;
        if (modifiers == ModifierKeys.Control) AddMoment("", false);
        else if (modifiers == (ModifierKeys.Control | ModifierKeys.Shift)) ShowMoments();
        else return false;
        return true;
    }

    private void ResetMoments()
    {
        _momentRevision++;
        _momentSlot = null;
        _marks = [];
        _markNote = "";
        _momentBusy = false;
        DrawMarkers();
    }

    internal void ForgetMoments()
    {
        if (MarksPane != null) HideSidePanel(this, new RoutedEventArgs());
        ResetMoments();
        if (_ready && !_switching && !_stopping) ReadMoments();
    }

    private async void ReadMoments()
    {
        if (_momentBusy || Engine is not { } engine) return;
        int revision = ++_momentRevision;
        var store = MomentStore;
        string? file = _file;
        var target = _target;
        _momentBusy = true;
        _markNote = "正在读取书签…";
        RefreshMarks();
        try
        {
            var temporary = _temporaryMarks;
            var (slot, marks) = await Task.Run(() =>
            {
                MomentSlot source;
                if (file != null)
                {
                    // 仅在固定磁盘识别文件版本，不为网络盘、占位文件或目录联接再读一次文件属性。
                    var id = store.Local && LocalFiles.OnFixedDisk(file) ? LocalBookmarks.Identity(file) : null;
                    source = id != null ? new MomentSlot(store, id) :
                        new MomentSlot(temporary, MomentBook.MediaKey("file", file));
                }
                else source = new MomentSlot(store, MomentBook.MediaKey(target!.ItemId, target.SourceId));
                return (source, source.Book.Load(source.Key));
            });
            if (revision != _momentRevision || engine != Engine || _stopping) return;
            _momentSlot = slot;
            _marks = marks;
            _markNote = "";
        }
        catch (Exception ex) when (MomentBook.StorageError(ex))
        {
            if (revision != _momentRevision) return;
            _momentSlot = null;
            _markNote = "无法读取书签，重新打开面板可重试";
        }
        finally
        {
            if (revision == _momentRevision)
            {
                _momentBusy = false;
                DrawMarkers();
                RefreshMarks();
            }
        }
    }

    private void ShowMoments()
    {
        if (!_ready || _switching || _stopping || Engine == null || ControlsLocked) return;
        if (RoomLocked) { ShowAction("进度由房主控制"); return; }
        if (IsMini) SetMini(false);
        if (MarksPane == null)
        {
            _panelRevision++;
            HideOptions();
            EpisodePanel.Visibility = StatsPanel.Visibility = RoomView.Visibility = Visibility.Collapsed;
            EpisodeButton.Foreground = Brushes.White;
            InfoButton.Background = Brushes.Transparent;
            PanelTitle.Text = "时间书签";
            SidePanel.Width = 354;
            SidePanel.Visibility = Visibility.Visible;
            MarksPane = new MomentPane();
            MarksPane.Add += AddMoment;
            MarksPane.Edit += RenameMoment;
            MarksPane.Jump += JumpMoment;
            MarksPane.Remove += RemoveMoment;
            MarksPane.Return += RestoreMoment;
            PanelPages.Children.Add(MarksPane);
            if (_momentSlot == null && !_momentBusy) ReadMoments();
            RefreshMarks();
        }
        Focus();
        WakeControls();
    }

    private void HideMoments()
    {
        if (MarksPane is not { } pane) return;
        if (pane.IsKeyboardFocusWithin && !_stopping) Focus();
        pane.Add -= AddMoment;
        pane.Edit -= RenameMoment;
        pane.Jump -= JumpMoment;
        pane.Remove -= RemoveMoment;
        pane.Return -= RestoreMoment;
        PanelPages.Children.Remove(pane);
        MarksPane = null;
    }

    private void RefreshMarks()
    {
        if (MarksPane is not { } pane) return;
        pane.Display(_marks, (_momentSlot?.Book ?? MomentStore).Location, _markNote, !MarksReady);
        TickMoments();
    }

    private bool MomentAllowed => CanEditTime && !ControlsLocked && !_seekPending && !_seeks.Waiting &&
        Engine?.Get("seeking") != "yes" && Engine?.Number("time-pos", -1) >= 0;

    private void TickMoments()
    {
        if (MarksPane == null) return;
        double position = PlaybackPosition;
        bool ready = MarksReady && MomentAllowed;
        MarksPane.Tick(Clock(position), ready && position <= SeekCadence.LastTarget(Timeline.Maximum),
            ready && Looping && Room == null && !_afterItem);
    }

    private void AddMoment(string name, bool segment)
    {
        if (_stopping || _switching || !_ready || ControlsLocked) return;
        if (!MarksReady) { ShowAction(_momentBusy ? "正在更新书签，请稍后" : "书签暂不可用"); return; }
        if (!MomentAllowed) { ShowAction(RoomLocked ? "进度由房主控制" : "请等定位完成后再保存"); return; }
        if (segment && (!Looping || Room != null || _afterItem)) { ShowAction("请先设置 A–B 循环"); return; }
        double start = Math.Round(segment ? _loopA!.Value : PlaybackPosition, 3);
        double? end = segment ? Math.Round(_loopB!.Value, 3) : null;
        if (start > SeekCadence.LastTarget(Timeline.Maximum)) { ShowAction("此处离片尾太近"); return; }
        if (_marks.Any(m => Math.Abs(start - m.Start) < .025 && end == m.End))
        {
            ShowAction("此处已有书签");
            return;
        }
        InsertMoment(new Moment(Guid.NewGuid(), start, end, name), segment ? "已保存循环片段" : $"已添加书签   {Clock(start)}");
    }

    private void InsertMoment(Moment mark, string note)
    {
        if (_marks.Length >= MomentBook.PerTitle) { ShowAction($"本片已存满 {MomentBook.PerTitle} 项"); return; }
        if (!mark.Valid) { ShowAction("书签内容或时间无效"); return; }
        SaveMoments(_marks.Append(mark).OrderBy(m => m.Start).ThenBy(m => m.End).ToArray(), note, added: mark);
    }

    private void RenameMoment(Moment mark, string name)
    {
        if (!_marks.Contains(mark)) return;
        var renamed = mark with { Name = name };
        SaveMoments(_marks.Select(m => m == mark ? renamed : m).ToArray(), "已保存名称", added: renamed);
    }

    private void RemoveMoment(Moment mark)
    {
        if (_marks.Contains(mark))
            SaveMoments(_marks.Where(m => m != mark).ToArray(), "已移除书签", removed: mark);
    }

    private void RestoreMoment(Moment mark)
    {
        if (_marks.Any(m => m.Id == mark.Id || m.Start == mark.Start && m.End == mark.End))
        {
            ShowAction("此处已有书签");
            return;
        }
        InsertMoment(mark, "已恢复书签");
    }

    private void SaveMoments(Moment[] next, string note, Moment? removed = null, Moment? added = null)
    {
        if (!MarksReady || _momentSlot is not { } slot || !_ready || _stopping || _switching || RoomLocked || ControlsLocked) return;
        _momentWrite = CommitAsync(slot, _marks, next, note, removed, added);
    }

    private async Task CommitAsync(MomentSlot slot, Moment[] before, Moment[] next, string note, Moment? removed, Moment? added)
    {
        var revision = _momentRevision;
        var pane = MarksPane;
        _momentBusy = true;
        _markNote = "正在保存…";
        RefreshMarks();
        try
        {
            var (result, current) = await Task.Run(() =>
            {
                var change = slot.Book.Replace(slot.Key, before, next);
                return (change, change == MomentBook.Change.Conflict ? slot.Book.Load(slot.Key) : next);
            });
            if (revision != _momentRevision || _stopping || _switching) return;
            switch (result)
            {
                case MomentBook.Change.Saved:
                    _marks = current;
                    if (pane == MarksPane) pane?.Saved(removed, added);
                    _markNote = "";
                    ShowAction(note);
                    break;
                case MomentBook.Change.Conflict:
                    _marks = current;
                    MarksPane?.Reset();
                    ShowAction(_markNote = "其他窗口已修改书签，已刷新，请重试");
                    break;
                default:
                    ShowAction(_markNote = $"已存满 {MomentBook.Capacity} 项，请先移除部分书签");
                    break;
            }
        }
        catch (Exception ex) when (MomentBook.StorageError(ex))
        {
            if (revision == _momentRevision && !_stopping) ShowAction(_markNote = "无法保存书签，请检查目录或登录状态");
        }
        finally
        {
            if (revision == _momentRevision)
            {
                _momentBusy = false;
                RefreshMarks();
                DrawMarkers();
            }
        }
    }

    private void JumpMoment(Moment mark)
    {
        if (!MarksReady || !_marks.Contains(mark) || !MomentAllowed || Engine is not { } engine) return;
        if (mark.Start > SeekCadence.LastTarget(Timeline.Maximum) || mark.End > Timeline.Maximum)
        {
            ShowAction("书签超出当前片源时长");
            return;
        }
        if (mark.End is double end)
        {
            if (Room != null || _openingRoom) { ShowAction("一起看时不能循环片段"); return; }
            if (_afterItem) { ShowAction("已设为播完就停，请先取消定时"); return; }
            ClearLoop(false);
            _skipTimer.ClearCountdown();
            BeginLoop(engine, mark.Start, end);
            if (Looping && (_pauseTarget ?? engine.Get("pause") == "yes")) PlayPause(this, new RoutedEventArgs());
        }
        else
        {
            ClearLoop(false);
            Seek(mark.Start);
        }
        Focus();
    }

    private void DrawMoments(double length)
    {
        foreach (var mark in _marks)
        {
            if (mark.Start > Timeline.Maximum) break;
            double x = mark.Start * length / Timeline.Maximum;
            var tick = new Border
            {
                Width = 6, Height = 10, CornerRadius = new CornerRadius(2), Background = Brushes.Gold,
                BorderThickness = new Thickness(1), BorderBrush = Brushes.Black, SnapsToDevicePixels = true
            };
            Canvas.SetLeft(tick, Math.Clamp(x - 3, 0, length - 6));
            Canvas.SetTop(tick, -3);
            TimelineMarks.Children.Add(tick);
        }
    }

    private Moment? NearbyMoment(double time)
    {
        if (_marks.Length == 0) return null;
        double tolerance = Math.Clamp(5 * Timeline.Maximum / Math.Max(1, TimelineMarks.ActualWidth), .05, 12);
        Moment? found = null;
        foreach (var mark in _marks)
        {
            if (mark.Start > time + tolerance) break;
            var distance = Math.Abs(mark.Start - time);
            if (distance > tolerance) continue;
            found = mark;
            tolerance = distance;
        }
        return found;
    }
}
