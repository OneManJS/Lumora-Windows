using System.Windows;
using System.Windows.Controls;

namespace Lumora.Windows.Playback;

internal partial class PlayerView
{
    private ContextMenu? _openMenu;
    internal ContextMenu? ActiveMenu => _openMenu;

    private void DismissMenu()
    {
        if (_openMenu != null) _openMenu.IsOpen = false;
        _openMenu = null;
    }

    private void AddChoice(ContextMenu menu, string label, bool selected, Action run)
    {
        var source = Engine;
        var entry = new MenuItem { Header = label, IsChecked = selected };
        // 浮动菜单的点击可能排在切集或重试之后，旧轨道编号和章节位置只属于创建菜单时的内核。
        entry.Click += (_, _) =>
        {
            if (_ready && !_switching && !_stopping && source != null && Engine == source) run();
        };
        menu.Items.Add(entry);
    }

    private void ShowMenu(object sender, ContextMenu menu, bool below = false)
    {
        DismissMenu();
        _openMenu = menu;
        menu.Closed += (_, _) => { if (_openMenu == menu) _openMenu = null; };
        menu.PlacementTarget = (UIElement)sender;
        if (menu.CustomPopupPlacementCallback != null)
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Custom;
        else menu.Placement = below ? System.Windows.Controls.Primitives.PlacementMode.Bottom :
            System.Windows.Controls.Primitives.PlacementMode.Top;
        menu.IsOpen = true;
    }

    private void Speed(object sender, RoutedEventArgs e)
    {
        if (Engine is not { } engine || RoomLocked || !_ready || _switching || _stopping || ControlsLocked) return;
        var menu = new ContextMenu { CustomPopupPlacementCallback = SpeedPad.AboveRate };
        SpeedPad.Install(menu, "播放倍速", NormalSpeed(engine), rate =>
        {
            if (Engine == engine && _openMenu == menu) SetSpeed(rate);
        }, () => Engine == engine && !Looping && !RepeatCurrent && Timeline.IsEnabled
            ? Timeline.Maximum - PlaybackPosition : null);
        if (Room == null)
        {
            menu.Items.Add(new Separator { Style = (Style)FindResource("SpeedDivider") });
            AddChoice(menu, "单集循环　Ctrl+R", RepeatCurrent,
                () => SetRepeat(RepeatCurrent ? RepeatMode.None : RepeatMode.Item));
            if (MultiItem) AddChoice(menu, "列表循环", RepeatList,
                () => SetRepeat(RepeatList ? RepeatMode.None : RepeatMode.List));
            AddChoice(menu, SleepStatus ?? "定时暂停…  Z", SleepStatus != null, EditSleepTimer);
        }
        ShowMenu(sender, menu);
    }

    private void Audio(object sender, RoutedEventArgs e)
    {
        if (Engine == null) return;
        var menu = new ContextMenu();
        foreach (var track in Engine.Tracks("audio"))
            AddChoice(menu, track.Title, track.Selected, () => SelectAudio(track));
        if (Output.Passthrough)
        {
            menu.Items.Add(new Separator());
            AddChoice(menu, "改用 PCM 解码", false, () => RestorePcm("已改用 PCM 解码"));
        }
        if (menu.Items.Count > 0) menu.Items.Add(new Separator());
        AddChoice(menu, "声音设置…", false, () => ShowOptions(SoundTab));
        ShowMenu(sender, menu);
    }

}
