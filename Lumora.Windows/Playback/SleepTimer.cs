using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Lumora.Windows.Playback;

internal partial class PlayerView
{
    internal TimeProvider SleepClock { get; init; } = TimeProvider.System;
    private DateTimeOffset? _sleepUntil;
    private bool _afterItem, _pausedByTimer, _checkBeforePlay;
    private string SleepMode => _sleepUntil != null ? "AtTime" : _afterItem ? "AfterItem" : "None";
    private bool StopAfterItem => _afterItem || _pausedByTimer || _sleepUntil is DateTimeOffset end && end <= SleepClock.GetUtcNow();
    private string EndOfItem => IsLocal ? "播完当前文件" : _target?.Item.Type == "Episode" ? "播完本集" : "播完本片";
    private string? SleepStatus => _sleepUntil is DateTimeOffset end ?
        $"{Clock(Math.Max(0, Math.Ceiling((end - SleepClock.GetUtcNow()).TotalSeconds)))} 后暂停" :
        _afterItem ? EndOfItem + "就停" : null;

    // 到时只发暂停，不能切换播放状态。即使缓冲、暂停、倍速或机器休眠，截止时刻也不变。
    private void CheckSleepTimer(MpvEngine mpv)
    {
        if (_sleepUntil is not DateTimeOffset end || end > SleepClock.GetUtcNow()) return;
        _singleClick.Stop();
        ReleaseSpeed();
        if (!SetPaused(mpv, true)) return;
        _pausedByTimer = true;
        _minimizedPlayback = false;
        _sleepUntil = null;
        _prebufferSeconds = 0;
        _checkBeforePlay = false;
        ClearUpcoming();
        if (_ready) ShowAction("定时已到，已暂停");
    }

    private void CancelSleep()
    {
        _sleepUntil = null;
        _afterItem = false;
    }

    private void NewItemTimer()
    {
        // 手动打开其他文件或单集后不继承“播完本集”。换版本及失败重试仍属于同一条目。
        _afterItem = _pausedByTimer = false;
    }

    private bool CanSetTimer => Room == null && !_openingRoom && _ready && !_stopping && !_switching;

    private void EditSleepTimer()
    {
        if (!CanSetTimer)
        {
            if (Room != null || _openingRoom) ShowAction("一起看时不能定时暂停");
            return;
        }
        ShowOptions(KeysTab);
        var title = OptionRows.Children.OfType<TextBlock>().FirstOrDefault(t => t.Text == "定时暂停");
        if (title == null) return;
        _ = Dispatcher.InvokeAsync(() =>
        {
            if (!title.IsVisible || _selectedTab != KeysTab) return;
            OptionScroll.ScrollToVerticalOffset(Math.Max(0, title.TranslatePoint(new Point(), OptionRows).Y - 10));
        }, DispatcherPriority.Loaded);
    }

    private void SleepOptions()
    {
        Section("定时暂停", "可设 1 到 240 分钟。倒计时可跨集，暂停时继续计时。播完就停只对当前视频生效。");
        var status = new TextBlock
        {
            FontSize = 14, Margin = new Thickness(2, 0, 0, 9), Foreground = (Brush)FindResource("Accent"),
            TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold
        };
        OptionRows.Children.Add(status);
        var entry = new TextBox
        {
            MaxLength = 3, Width = 77, Padding = new Thickness(9, 5, 9, 5), FontSize = 14,
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
            Margin = new Thickness(2, 3, 0, 3), ToolTip = "输入 1 到 240 分钟"
        };
        AutomationProperties.SetName(entry, "自定义暂停分钟数");
        void Set(int minutes)
        {
            if (!CanSetTimer || !status.IsVisible) return;
            if (minutes is < 1 or > 240)
            {
                entry.Focus();
                entry.SelectAll();
                ShowAction("请输入 1 到 240 分钟");
                return;
            }
            _sleepUntil = SleepClock.GetUtcNow().AddMinutes(minutes);
            _afterItem = false;
            entry.Clear();
            ShowAction($"{minutes} 分钟后暂停");
        }
        void Submit()
        {
            Set(int.TryParse(entry.Text, NumberStyles.None, CultureInfo.InvariantCulture, out int m) ? m : 0);
        }
        Choices(("15 分钟", () => false, () => Set(15)), ("30 分钟", () => false, () => Set(30)),
            ("60 分钟", () => false, () => Set(60)));
        var custom = new DockPanel();
        custom.Children.Add(entry);
        custom.Children.Add(new TextBlock
        {
            Text = "分钟", FontSize = 13, Margin = new Thickness(9, 0, 15, 0), VerticalAlignment = VerticalAlignment.Center
        });
        custom.Children.Add(DrawerAction("设定时间", Submit));
        OptionRows.Children.Add(custom);
        entry.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || e.IsRepeat) return;
            e.Handled = true;
            Submit();
            if (entry.Text.Length == 0) Focus();
        };
        Choices((EndOfItem + "就停", () => _afterItem, () =>
        {
            if (!CanSetTimer || !status.IsVisible) return;
            CancelRepeats();
            _sleepUntil = null;
            _afterItem = true;
            ClearUpcoming();
            ShowAction(EndOfItem + "就停");
        }), ("取消定时", () => false, () =>
        {
            if (!CanSetTimer || !status.IsVisible) return;
            CancelSleep();
            ShowAction("已取消定时");
        }));
        var buttons = (Panel)OptionRows.Children[^1];
        _optionBindings.Add(() =>
        {
            buttons.Children[1].IsEnabled = _sleepUntil != null || _afterItem;
            status.Text = _sleepUntil is DateTimeOffset end
                ? $"{SleepStatus}    ·    {end.ToLocalTime():HH:mm:ss}" :
                _afterItem && Looping ? "取消片段循环后，" + SleepStatus : SleepStatus ?? "未设置定时";
        });
    }
}
