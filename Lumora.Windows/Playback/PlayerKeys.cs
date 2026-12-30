using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Lumora.Windows.Playback;

internal partial class PlayerView
{
    private void PlayerKey(object sender, KeyEventArgs e)
    {
        if (_stopping) return;
        if (ScreenLockKey(e.Key, Keyboard.Modifiers, e.IsRepeat)) { e.Handled = true; return; }
        if (_scrub is { } drag && e.Key != Key.System)
        {
            if (e.Key == Key.Escape) CancelDrag();
            else if (e.Key is Key.LeftCtrl or Key.RightCtrl) MoveScrub(drag.Pointer, true);
            e.Handled = true;
            return;
        }
        if (_picturePress != null)
        {
            CancelPicture();
            if (e.Key == Key.Escape) { e.Handled = true; return; }
        }
        if (!e.IsRepeat && e.OriginalSource is not System.Windows.Controls.Primitives.TextBoxBase &&
            LocalCommand(e.Key, Keyboard.Modifiers)) { e.Handled = true; return; }
        if (LocalFinder is { IsVisible: true } finder)
        {
            if (e.Key == Key.Escape && finder.Filter.Text.Length != 0)
            {
                finder.Filter.Clear();
                e.Handled = true;
                return;
            }
            if (e.OriginalSource == finder.Filter && e.Key != Key.Escape) return;
        }
        if (Recovery.Visibility == Visibility.Visible)
        {
            if (e.Key == Key.Escape && SidePanel.IsVisible) HideSidePanel(sender, e);
            else if (e.Key == Key.Escape) Close();
            else if (e.Key == Key.V && !e.IsRepeat && Keyboard.Modifiers == ModifierKeys.None &&
                     RetryVersion.IsVisible) ChooseVersion(RetryVersion, e);
            else if (e.Key == Key.Enter && e.OriginalSource is not Button && !e.IsRepeat)
                TryAgain(RetryPlayback, e);
            else return;
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape && Dialogue?.Filter is { Text.Length: > 0 } filter)
        {
            filter.Clear();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape && MarksPane is { Editing: true } marks)
        {
            marks.ClearEditor();
            Focus();
            e.Handled = true;
            return;
        }
        if ((e.OriginalSource is System.Windows.Controls.Primitives.TextBoxBase || RoomView.Draft.IsKeyboardFocused)
            && e.Key != Key.Escape) return;
        if (_switching && e.Key != Key.Escape) { e.Handled = true; return; }
        if (e.OriginalSource is Button button && StatsPanel.IsVisible &&
            (StatsLinks.IsAncestorOf(button) || StatsPanel.IsAncestorOf(button)) &&
            e.Key is Key.Space or Key.Enter && Keyboard.Modifiers == ModifierKeys.None) return;
        if (e.IsRepeat && e.Key is not (Key.Left or Key.Right or Key.Up or Key.Down)) return;
        if (SeekKey(e.Key, Keyboard.Modifiers) || MomentKey(e.Key, Keyboard.Modifiers) || SpeedKey(e.Key, Keyboard.Modifiers) ||
            DecoderKey(e.Key, Keyboard.Modifiers) || Keyboard.Modifiers == ModifierKeys.None && MediaKey(e.Key))
        {
            e.Handled = true;
            return;
        }
        switch (e.Key)
        {
            case Key.Escape when _dragging: CancelDrag(); break;
            case Key.Home: Seek(0); break;
            case Key.F when Keyboard.Modifiers == ModifierKeys.Control: ShowDialogue(); break;
            case Key.Up when Keyboard.Modifiers == ModifierKeys.Control: if (!e.IsRepeat) StepDialogue(-1); break;
            case Key.Down when Keyboard.Modifiers == ModifierKeys.Control: if (!e.IsRepeat) StepDialogue(1); break;
            case Key.W when Keyboard.Modifiers == ModifierKeys.None: SetWindowBars(!_input.AutoHideBars); break;
            case Key.R when Keyboard.Modifiers == ModifierKeys.None: RotateVideo(); break;
            case Key.R when Keyboard.Modifiers == ModifierKeys.Control:
                SetRepeat(RepeatCurrent ? RepeatMode.None : RepeatMode.Item);
                break;
            case Key.D0 or Key.NumPad0 when Keyboard.Modifiers == ModifierKeys.Control: ResetFraming(); break;
            case Key.OemPlus or Key.Add when Keyboard.Modifiers == ModifierKeys.Control: ZoomVideo(1); break;
            case Key.OemMinus or Key.Subtract when Keyboard.Modifiers == ModifierKeys.Control: ZoomVideo(-1); break;
            case Key.L when Keyboard.Modifiers == ModifierKeys.None: HoldSpeed(true); break;
            case Key.G when Keyboard.Modifiers == ModifierKeys.None: EditTime(); break;
            case Key.Z when Keyboard.Modifiers == ModifierKeys.Control: UseReturnPoint(true); break;
            case Key.Z when Keyboard.Modifiers == ModifierKeys.None: EditSleepTimer(); break;
            case Key.D when Keyboard.Modifiers == ModifierKeys.None: ToggleComments(); break;
            case Key.D when Keyboard.Modifiers == ModifierKeys.Shift: ShowOptions(DanmakuTab); break;
            case Key.OemComma when Keyboard.Modifiers == ModifierKeys.None: FrameStep(false); break;
            case Key.OemPeriod when Keyboard.Modifiers == ModifierKeys.None: FrameStep(true); break;
            case Key.A when Keyboard.Modifiers == ModifierKeys.None: MarkLoop(false); break;
            case Key.B when Keyboard.Modifiers == ModifierKeys.None: MarkLoop(true); break;
            case Key.C when Keyboard.Modifiers == ModifierKeys.None: ClearLoop(true); break;
            case Key.K when Keyboard.Modifiers == ModifierKeys.Shift: OpenSkipEditor(); break;
            case Key.K when Keyboard.Modifiers == ModifierKeys.None && _active != null: SkipCurrent(); break;
            case Key.Space when !_ready && _firstFrameAvailable: SkipPrebuffer(sender, e); break;
            case Key.Space: PlayPause(sender, e); break;
            case Key.Up when Volume.IsEnabled: Volume.Value += _input.VolumeStep; break;
            case Key.Down when Volume.IsEnabled: Volume.Value -= _input.VolumeStep; break;
            case Key.M when Keyboard.Modifiers == ModifierKeys.Control: ToggleMini(sender, e); break;
            case Key.M when Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift): FloatPlayer(sender, e); break;
            case Key.M: ToggleMute(sender, e); break;
            case Key.P when CanMove(-1): PreviousEpisode(sender, e); break;
            case Key.N when CanMove(1): NextEpisode(sender, e); break;
            case Key.E when PlayingPage != null: ToggleEpisodes(sender, e); break;
            case Key.I: ToggleStats(sender, e); break;
            case Key.S when Keyboard.Modifiers == ModifierKeys.Control: SaveFrame(true); break;
            case Key.S when Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift): SaveFrame(false); break;
            case Key.V when _ready && Keyboard.Modifiers == ModifierKeys.None &&
                VersionButton.Visibility == Visibility.Visible: ChooseVersion(VersionButton, e); break;
            case Key.S when _ready && !IsMini && Keyboard.Modifiers is ModifierKeys.None or ModifierKeys.Shift:
                ShowCaptionMenu(Keyboard.Modifiers == ModifierKeys.Shift);
                break;
            case Key.OemComma when Keyboard.Modifiers == ModifierKeys.Control: PlaybackOptions(sender, e); break;
            case Key.T when _client != null: ToggleRoom(sender, e); break;
            case Key.Escape when SidePanel.IsVisible: HideSidePanel(sender, e); break;
            case Key.Escape when IsMini: SetMini(false); break;
            case Key.F:
            case Key.F11:
            case Key.Escape when _fullscreen: FullScreen(sender, e); break;
            case Key.Escape when _input.AutoHideBars && _ready: SetWindowBars(false); break;
            case Key.Escape: Close(); break;
            default: return;
        }
        e.Handled = true;
    }
}
