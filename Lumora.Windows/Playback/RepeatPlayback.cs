using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Lumora.Windows.Playback;

internal enum RepeatMode { None, Item, List }

internal partial class PlayerView
{
    private int _repeatRevision;
    internal RepeatMode Repeat { get; private set; }
    private bool RepeatCurrent => Repeat == RepeatMode.Item;
    private bool RepeatList => Repeat == RepeatMode.List;
    private string RepeatLabel => Repeat switch
    {
        RepeatMode.Item => "单集循环",
        RepeatMode.List => "列表循环",
        _ => "不循环"
    };
    private bool MultiItem => IsLocal ? FileCount > 1 : PlayingPage is { } page && CurrentId != null &&
        page.IndexOf(CurrentId) >= 0 && (page.Items.Length > 1 || page.HasMore || page.View.Offset > 0);
    private int NextFileIndex => RepeatList && FileCount > 1 && FileIndex == FileCount - 1 ? 0 : FileIndex + 1;

    private void SetupRepeat()
    {
        AutoPlay.Unchecked += (_, _) =>
        {
            if (!RepeatList) return;
            Repeat = RepeatMode.None;
            ClearUpcoming();
            UpdateQueue();
        };
    }

    private void RepeatMenu(object sender, RoutedEventArgs e)
    {
        if (_stopping || _switching || !_ready || Room != null || _openingRoom) return;
        var menu = new ContextMenu();
        AddChoice(menu, "不循环", Repeat == RepeatMode.None, () => SetRepeat(RepeatMode.None));
        AddChoice(menu, "单集循环　Ctrl+R", RepeatCurrent, () => SetRepeat(RepeatMode.Item));
        if (MultiItem) AddChoice(menu, "列表循环", RepeatList, () => SetRepeat(RepeatMode.List));
        ShowMenu(sender, menu, true);
    }

    private void RenderRepeat()
    {
        if (RepeatList && !MultiItem) Repeat = RepeatMode.None;
        if (IsLocal && EpisodePanel.IsVisible) RefreshNextCard();
        RepeatButton.Content = RepeatLabel + "  ▾";
        RepeatButton.Foreground = Repeat == RepeatMode.None ? Brushes.White : (Brush)FindResource("Accent");
        RepeatButton.Visibility = Room == null && !_openingRoom ? Visibility.Visible : Visibility.Collapsed;
        RepeatButton.IsEnabled = _ready && !_failed;
        AutoPlay.IsEnabled = !RepeatCurrent && (IsLocal || CanMove(1));
        AutoLabel.Opacity = AutoPlay.IsEnabled ? 1 : .58;
    }

    private void RepeatOptions()
    {
        if (Room != null || _openingRoom) return;
        Section("循环播放", MultiItem ?
            "单集循环只对当前视频生效。列表循环会开启连播，播到末项后回到第一项。" :
            "本次播放结束后从开头重播。切换视频后自动取消。");
        if (MultiItem)
            Choices(("不循环", () => Repeat == RepeatMode.None, () => SetRepeat(RepeatMode.None)),
                ("单集循环", () => RepeatCurrent, () => SetRepeat(RepeatMode.Item)),
                ("列表循环", () => RepeatList, () => SetRepeat(RepeatMode.List)));
        else
            Choices(("不循环", () => !RepeatCurrent, () => SetRepeat(RepeatMode.None)),
                ("单集循环", () => RepeatCurrent, () => SetRepeat(RepeatMode.Item)));
    }

    internal void SetRepeat(RepeatMode mode)
    {
        if (!_ready || _stopping || _switching || Engine is not { } mpv || ControlsLocked) return;
        if (Room != null || _openingRoom) { ShowAction("一起看时不能循环播放"); return; }
        if (mode == Repeat) return;
        if (mode != RepeatMode.None && _afterItem) { ShowAction("已设为播完就停，请先取消定时"); return; }
        if (mode == RepeatMode.Item && !Timeline.IsEnabled) { ShowAction("当前片源不支持循环"); return; }
        if (mode == RepeatMode.List && !MultiItem) { ShowAction("列表中至少需要两个视频"); return; }

        if (mode != RepeatMode.None) ClearLoop(false);
        ApplyRepeat(mpv, mode);
        ShowAction(Repeat == RepeatMode.None ? "已取消循环" : $"已开启{RepeatLabel}");
    }

    private void ApplyRepeat(MpvEngine mpv, RepeatMode mode)
    {
        bool native = RepeatCurrent || mode == RepeatMode.Item;
        Repeat = mode;
        if (mode == RepeatMode.List) AutoPlay.IsChecked = true;
        ClearUpcoming();
        StopAuto.Visibility = Visibility.Collapsed;
        UpdateQueue();
        int revision = ++_repeatRevision;
        if (!native) return;
        // 同一视频的重播只回绕时间轴。避免反复创建播放会话或把用户的续播点当作循环起点。
        mpv.CommandWithReply(ok =>
        {
            if (ok || revision != _repeatRevision || _stopping || _switching || mpv != Engine) return;
            Repeat = RepeatMode.None;
            UpdateQueue();
            ShowAction("当前片源未能应用循环设置");
        }, "set", "loop-file", RepeatCurrent ? "inf" : "no");
    }

    private void CancelRepeats()
    {
        ClearLoop(false);
        if (Repeat != RepeatMode.None && Engine is { } mpv) ApplyRepeat(mpv, RepeatMode.None);
    }
}
