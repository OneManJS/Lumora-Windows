using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace Lumora.Windows.Playback;

internal partial class PlayerView
{
    private sealed class AngleRequest(int target, double position, int? previous, bool returning)
    {
        public int Target { get; } = target;
        public int? Previous { get; } = previous;
        public bool Returning { get; } = returning;
        public double Position { get; } = position;
        public long Started { get; } = Environment.TickCount64;
        public long Seek { get; set; }
        public long RestartedAt { get; set; }
        public bool Accepted { get; set; }
        public bool Rejected { get; set; }
    }

    private AngleRequest? _angle;
    private bool _triedBackup;
    internal bool SwitchingAngle => _angle != null;

    private bool HasAngles(MpvEngine engine) => Room == null && !_openingRoom && _relay?.ExternalPlaylist != true &&
        engine.Get("file-format") is not ("hls" or "dash") && engine.Get("seekable") == "yes" &&
        engine.VideoAngles.Count > 1;

    private void AddAnglePicker()
    {
        if (Engine is not { } engine || !HasAngles(engine)) return;
        Section("视频轨", "同一文件中的不同画面，按原进度切换。音轨和字幕可单独选择。");
        Button? picker = null;
        picker = DrawerAction("选择视频轨", Pick);
        var text = new TextBlock
        {
            FontSize = 13, TextWrapping = TextWrapping.Wrap, MaxHeight = 48,
            TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
            Foreground = (Brush)FindResource("Accent")
        };
        var row = new DockPanel();
        var arrow = new TextBlock
        {
            FontFamily = new FontFamily("Segoe MDL2 Assets"), Text = "\uE70D", FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0)
        };
        DockPanel.SetDock(arrow, Dock.Right);
        row.Children.Add(arrow);
        row.Children.Add(text);
        picker.Content = row;
        picker.Padding = new Thickness(12, 10, 12, 10);
        picker.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        OptionRows.Children.Add(picker);
        _optionBindings.Add(() =>
        {
            picker.IsEnabled = !SwitchingAngle && HasAngles(engine) && !ControlsLocked;
            string label = _angle != null ? "正在切换视频轨…" : engine.CurrentAngle?.Label ?? "选择视频轨";
            if (text.Text == label) return;
            text.Text = label;
            picker.ToolTip = label;
            AutomationProperties.SetName(picker, $"选择视频轨，{label}");
        });

        void Pick()
        {
            if (Engine != engine || SwitchingAngle || !HasAngles(engine) || picker == null) return;
            var menu = new ContextMenu();
            foreach (var angle in engine.VideoAngles)
                AddChoice(menu, angle.Label + (angle.Default ? "　默认" : ""), angle.Selected, () => SelectAngle(angle.Id));
            ShowMenu(picker, menu, true);
        }
    }

    internal void SelectAngle(int id)
    {
        if (!HasPicture || ControlsLocked || SwitchingAngle || Engine is not { } engine || !HasAngles(engine) ||
            engine.CurrentAngle is not { } current || current.Id == id || !engine.VideoAngles.Any(t => t.Id == id)) return;
        if (_dragging || _seekPending || _seeks.Waiting || engine.Get("seeking") == "yes")
        {
            ShowAction("请等待定位完成后再切换视频轨");
            return;
        }
        ReleaseSpeed();
        BeginAngle(engine, new AngleRequest(id, PlaybackPosition, current.Id, false));
    }

    // 仅在可定位的独立文件里自动尝试一次。多节目电视流可能含有互不相关的频道，不自动换台。
    private bool TryBackupAngle(MpvEngine engine)
    {
        if (_triedBackup || !HasAngles(engine) || engine.Get("file-format")?.Contains("mpegts") == true ||
            PathIsTransportStream() ||
            _relay?.VideoError is not (null or 0) || engine.CurrentAngle == null) return false;
        var next = engine.VideoAngles.Where(a => !a.Selected && a.Width > 0 && a.Height > 0)
            .OrderByDescending(a => a.Default).ThenByDescending(a => (long)a.Width * a.Height).FirstOrDefault();
        if (next == null) return false;
        _triedBackup = true;
        if (engine.Get("pause") == "no" && engine.Command("set", "pause", "yes")) _checkBeforePlay = true;
        BeginAngle(engine, new AngleRequest(next.Id, _start, null, false));
        return true;

        bool PathIsTransportStream() => (IsLocal ? System.IO.Path.GetExtension(_file)?.TrimStart('.') :
            _target?.Version?.Container)?.ToLowerInvariant() is "ts" or "mts" or "m2ts" or "mpegts";
    }

    private void BeginAngle(MpvEngine engine, AngleRequest change)
    {
        Flow.Reset(FlowState.Seeking);
        _angle = change;
        _waitingVideoAt = 0;
        ClearLocalStills();
        ResetFrames();
        Listen(engine);
        string title = change.Returning ? "未解出画面，正在恢复原视频轨" : $"正在切换至视频轨 {change.Target}";
        if (_ready) ShowAction(title);
        else LoadingText.Text = title;
        engine.CommandWithReply(ok =>
        {
            if (!Current()) return;
            if (!ok) { change.Rejected = true; return; }
            // 切轨本身不一定触发 PLAYBACK_RESTART。明确定位到原时间，等这一轮 seek 的出画事件。
            change.Seek = engine.SeekSerial + 1;
            engine.CommandWithReply(accepted =>
            {
                if (!Current()) return;
                change.Rejected = !accepted;
                change.Accepted = accepted;
            }, "seek", change.Position.ToString("0.###", CultureInfo.InvariantCulture), "absolute+exact");
        }, "set", "vid", change.Target.ToString(CultureInfo.InvariantCulture));

        bool Current() => !_stopping && !_switching && !_failed && Engine == engine && _angle == change;
    }

    // 即使 vid 切换成功，坏轨也可能继续推进音频时钟，甚至保留上个视角的帧时码。
    // 过渡期间不采集预览、不上报进度。只在新轨道、定位重启及像素格式都确认后恢复采样。
    private bool FinishAngle(MpvEngine engine)
    {
        if (_angle is not { } change) return true;
        long now = Environment.TickCount64;
        bool restarted = change.Accepted && engine.RestartedSeek >= change.Seek && engine.Get("seeking") != "yes";
        if (restarted && engine.CurrentAngle?.Id == change.Target && engine.Number("vid") == change.Target &&
            engine.Get("video-params/pixelformat") is { Length: > 0 } && !MissingVideoFrame(engine))
        {
            _angle = null;
            _statsAt = _optionsAt = _nextCodecCheck = 0;
            if (_ready)
                ShowAction(change.Returning ? "已恢复原视频轨" : $"已切换至视频轨 {change.Target}");
            return true;
        }
        bool waiting = engine.Get("paused-for-cache") == "yes";
        if (!restarted || waiting) change.RestartedAt = 0;
        else if (change.RestartedAt == 0) change.RestartedAt = now;
        if (!change.Rejected && now - change.Started < 25000 &&
            (change.RestartedAt == 0 || now - change.RestartedAt < 1250)) return false;

        if (change.Previous is int previous)
            BeginAngle(engine, new AngleRequest(previous, change.Position, null, true));
        else
        {
            _angle = null;
            Fail(VideoFailure(engine), true);
        }
        return false;
    }
}
