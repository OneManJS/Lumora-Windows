using System.Windows;
using System.Windows.Controls;
using Lumora.Windows.Playback;

namespace Lumora.Windows;

internal sealed partial class SettingsPane
{
    internal Button Operations { get; } = new();
    internal Button StepChoice { get; private set; } = null!;
    internal Button WheelChoice { get; private set; } = null!;
    internal Button PictureChoice { get; private set; } = null!;
    internal Button MinimizeChoice { get; private set; } = null!;
    internal CheckBox MediaKeys { get; } = new();
    internal CheckBox TaskbarControls { get; } = new();
    internal CheckBox HideWindowBars { get; } = new();

    private void InputPage()
    {
        var page = AddPage(Operations, "操作", "播放操作", "设置键盘、鼠标和窗口行为，保存后对下次打开的视频生效。");
        var seek = Group(page);
        InputProfile current = _edit.Input ?? new();
        void Configure(InputProfile next)
        {
            current = next;
            _edit = _edit with { Input = current == new InputProfile() ? null : current };
        }
        StepChoice = Choice(seek, "前进和后退", "左右方向键与播放栏两侧的跳转按钮", InputProfile.SmallSteps,
            n => $"{n} 秒", current.Jump, n => Configure(current with { Jump = n }), "\uE893");
        Choice(seek, "大步跳转", "按住 Shift 再按左右方向键", InputProfile.LargeSteps,
            n => $"{n} 秒", current.LongJump, n => Configure(current with { LongJump = n }), "\uE8B5");
        Choice(seek, "音量步长", "上下方向键与画面滚轮的每次调整幅度", InputProfile.VolumeSteps,
            n => $"{n}%", current.VolumeStep, n => Configure(current with { VolumeStep = n }), "\uE767");
        WheelChoice = Choice(seek, "画面滚轮", "仅作用于视频区域，设置面板可正常滚动", Enum.GetValues<WheelAction>(),
            w => w switch { WheelAction.Volume => "调节音量", WheelAction.Seek => "前进或后退", _ => "不处理" },
            current.Wheel, w => Configure(current with { Wheel = w }), "\uE962");
        var desktop = Group(page);
        PictureChoice = Choice(desktop, "画面手势", "按住加速，左右拖动定位，上下拖动调音量。松手生效，Esc 取消",
            Enum.GetValues<PictureInput>(), action => action switch
            {
                PictureInput.HoldOnly => "仅长按加速", PictureInput.ClickOnly => "关闭手势",
                _ => "长按和拖动"
            }, current.Picture, action => Configure(current with { Picture = action }), "\uE7C9");
        MinimizeChoice = Choice(desktop, "最小化时", "还原时只会恢复因最小化而暂停的影片，一起看不受影响",
            Enum.GetValues<MinimizeAction>(), action => action switch
            {
                MinimizeAction.Pause => "暂停，手动继续", MinimizeAction.PauseAndResume => "暂停，还原继续",
                _ => "继续播放"
            }, current.Minimize, action => Configure(current with { Minimize = action }), "\uE921");
        MediaKeys.Style = (Style)FindResource("Switch");
        MediaKeys.IsChecked = current.MediaKeys;
        MediaKeys.Checked += (_, _) => Configure(current with { MediaKeys = true });
        MediaKeys.Unchecked += (_, _) => Configure(current with { MediaKeys = false });
        Row(desktop, "媒体键", "可控制播放、暂停、上一个、下一个和停止，仅接收发到本窗口的指令",
            MediaKeys, "\uE768");
        TaskbarControls.Style = (Style)FindResource("Switch");
        TaskbarControls.IsChecked = current.Taskbar;
        TaskbarControls.Checked += (_, _) => Configure(current with { Taskbar = true });
        TaskbarControls.Unchecked += (_, _) => Configure(current with { Taskbar = false });
        Row(desktop, "任务栏播放控制", "显示播放进度，悬停任务栏图标可暂停、定位或切换影片",
            TaskbarControls, "\uE7F4");
        HideWindowBars.Style = (Style)FindResource("Switch");
        HideWindowBars.IsChecked = current.AutoHideBars;
        HideWindowBars.Checked += (_, _) => Configure(current with { AutoHideBars = true });
        HideWindowBars.Unchecked += (_, _) => Configure(current with { AutoHideBars = false });
        Row(desktop, "窗口自动隐藏控制栏", "播放时铺满窗口，移动鼠标唤出。按 W 临时切换",
            HideWindowBars, "\uE740");
        Tip(page, "播放中可按数字键 0 到 9 跳到 0% 至 90% 的位置。按 G 可直接输入时间。");
    }
}
