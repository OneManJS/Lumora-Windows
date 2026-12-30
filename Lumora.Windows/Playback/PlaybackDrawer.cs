using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;

namespace Lumora.Windows.Playback;

internal partial class PlayerView
{
    private readonly List<Action> _optionBindings = [];
    private readonly Dictionary<string, (double Value, long Until)> _adjustments = [];
    private Button? _selectedTab;
    private long _optionsAt;

    private void HideOptions()
    {
        HideDialogue();
        HideMoments();
        OptionsPanel.Visibility = Visibility.Collapsed;
        More.Foreground = Brushes.White;
        _optionBindings.Clear();
        OptionRows.Children.Clear();
        _selectedTab = null;
        _timeEntry = null;
        SkipPanel = null;
    }

    private void ShowOptions(Button tab)
    {
        if (!_ready || _switching || _stopping || Engine == null) return;
        HideDialogue();
        HideMoments();
        if (IsMini) SetMini(false);
        _panelRevision++;
        RoomView.Visibility = StatsPanel.Visibility = EpisodePanel.Visibility = Visibility.Collapsed;
        PanelTitle.Text = "播放设置";
        SidePanel.Width = 348;
        SidePanel.Visibility = OptionsPanel.Visibility = Visibility.Visible;
        EpisodeButton.Foreground = Brushes.White;
        More.Foreground = (Brush)FindResource("Accent");
        InfoButton.Background = Brushes.Transparent;
        Cursor = null;
        Focus();
        SwitchOptions(tab, new RoutedEventArgs());
    }

    private void SwitchOptions(object sender, RoutedEventArgs e)
    {
        if (Engine == null) return;
        _timeEntry = null;
        SkipPanel = null;
        _selectedTab = (Button)sender;
        foreach (var tab in new[] { PictureTab, SoundTab, CaptionTab, DanmakuTab, KeysTab }) HighlightOption(tab, tab == sender);
        _optionBindings.Clear();
        OptionRows.Children.Clear();
        SignalBox.Visibility = sender == KeysTab ? Visibility.Collapsed : Visibility.Visible;
        if (sender == SoundTab) SoundOptions();
        else if (sender == CaptionTab) CaptionOptions();
        else if (sender == DanmakuTab) DanmakuOptions();
        else if (sender == KeysTab) ShortcutOptions();
        else PictureOptions();
        OptionScroll.ScrollToTop();
        _optionsAt = 0;
        RefreshOptions();
    }

    private void RefreshOptions()
    {
        if (_selectedTab == null || Engine is not { } engine || Environment.TickCount64 < _optionsAt) return;
        _optionsAt = Environment.TickCount64 + 240;
        if (_selectedTab == PictureTab)
        {
            LiveSignal.Text = $"{SignalLabels.Video(engine, _target)}   ·   {DescribeVideo(engine)}";
        }
        else if (_selectedTab == SoundTab)
        {
            var codec = SignalLabels.Audio(engine.Get("audio-codec-name"));
            var channels = engine.Get("audio-params/hr-channels") ?? engine.Get("audio-params/channel-count");
            LiveSignal.Text = string.IsNullOrEmpty(codec) ? "尚未检测到音轨" :
                $"{codec}   ·   {channels}\n{SignalLabels.AudioOut(engine)}";
        }
        else if (_selectedTab == CaptionTab)
        {
            var tracks = engine.Tracks("sub");
            var primary = tracks.FirstOrDefault(t => t.Selected);
            var secondary = tracks.FirstOrDefault(t => t.Secondary);
            LiveSignal.Text = primary == null ? "字幕已关闭" : $"主　{primary.Title}" +
                (secondary == null ? "" : $"\n副　{secondary.Title}");
        }
        else if (_selectedTab == DanmakuTab) LiveSignal.Text = CommentStatus;
        foreach (var refresh in _optionBindings) refresh();
    }

    private void HighlightOption(Button target, bool selected)
    {
        bool tab = target == PictureTab || target == SoundTab || target == CaptionTab || target == DanmakuTab || target == KeysTab;
        target.Background = selected ? (Brush)FindResource(tab ? "ActionFill" : "Selected") :
            tab ? Brushes.Transparent : (Brush)FindResource("Panel");
        target.Foreground = selected ? (Brush)FindResource(tab ? "OnAccent" : "Accent") :
            tab ? (Brush)FindResource("Quiet") : Brushes.White;
        target.BorderBrush = selected && !tab ? (Brush)FindResource("DrawerOutline") : Brushes.Transparent;
        target.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
    }

    private TextBlock Section(string header, string? note = null)
    {
        var heading = new TextBlock
        {
            Text = header, FontWeight = FontWeights.SemiBold, FontSize = 15, Margin = new Thickness(1, 19, 0, 7)
        };
        OptionRows.Children.Add(heading);
        if (note != null)
            OptionRows.Children.Add(new TextBlock
            {
                Text = note, Foreground = (Brush)FindResource("Quiet"), FontSize = 13, LineHeight = 20,
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(1, 0, 0, 9)
            });
        return heading;
    }

    private void ScrollToOption(FrameworkElement anchor)
    {
        // 先让上方信号摘要完成换行和布局，再按实际视口定位，避免裁掉标题或露出上一行。
        _ = Dispatcher.InvokeAsync(() =>
        {
            if (_stopping || _switching || !anchor.IsVisible || !OptionRows.Children.Contains(anchor)) return;
            double offset = OptionScroll.VerticalOffset + anchor.TranslatePoint(new Point(), OptionScroll).Y;
            OptionScroll.ScrollToVerticalOffset(Math.Max(0, offset - 6));
        }, DispatcherPriority.Loaded);
    }

    private Button DrawerAction(string text, Action run)
    {
        var created = Engine;
        var button = new Button
        {
            Content = text, Tag = text, FontSize = 13, Padding = new Thickness(5, 9, 5, 9),
            Style = (Style)FindResource("PlayerTool"), Background = (Brush)FindResource("Panel"),
            Margin = new Thickness(2, 2, 2, 3), Focusable = false
        };
        button.Click += (_, _) =>
        {
            if (_switching || _stopping || !_ready || Engine != created || !button.IsVisible) return;
            run();
            _optionsAt = 0;
            RefreshOptions();
            Focus();
        };
        return button;
    }

    private UniformGrid Choices(params (string Name, Func<bool> Selected, Action Run)[] choices)
    {
        var row = new UniformGrid { Rows = 1 };
        foreach (var option in choices)
        {
            var button = DrawerAction(option.Name, option.Run);
            _optionBindings.Add(() => HighlightOption(button, option.Selected()));
            row.Children.Add(button);
        }
        OptionRows.Children.Add(row);
        return row;
    }

    private void PictureOptions()
    {
        var links = new UniformGrid { Rows = 1, Margin = new Thickness(0, 6, 0, 0) };
        OptionRows.Children.Add(links);
        AddAnglePicker();
        FramingOptions();
        var decode = DecodeOptions();
        var tone = ToneOptions();
        var window = Section("窗口");
        foreach (var (label, anchor) in new[] { ("解码画质", decode), ("画面调色", tone), ("窗口与截图", window) })
        {
            var link = DrawerAction(label, () => ScrollToOption(anchor));
            link.Foreground = (Brush)FindResource("Accent");
            link.Padding = new Thickness(2, 6, 2, 6);
            links.Children.Add(link);
        }
        var host = Window.GetWindow(this);
        Choices(("常驻控制栏", () => !_input.AutoHideBars, () => SetWindowBars(false)),
            ("自动隐藏（W）", () => _input.AutoHideBars, () => SetWindowBars(true)));
        Choices(("始终置顶", () => host.Topmost, () => host.Topmost = !host.Topmost),
            ("桌面小窗", () => IsFloating, () => SetFloating(true)),
            ("播放信息", () => false, () => ToggleStats(this, new RoutedEventArgs())));
        Section("截图", "PNG 保存在系统图片文件夹下的“拾光截图”中。");
        Choices(("含字幕", () => false, () => SaveFrame(true)),
            ("纯画面", () => false, () => SaveFrame(false)),
            ("打开目录", () => false, OpenPictureFolder));
        if (IsLocal)
        {
            Section("本地悬停预览", "在进度条停留时取一帧。仅限本机固定磁盘，较大画面使用临近关键帧。");
            Choices(("关闭预览", () => !_localPreview, () => SetLocalPreview(false)),
                ("按需取图", () => _localPreview, () => SetLocalPreview(true)));
        }
        Section("回看预览", "在进度条查看最近播过的画面。只存在内存中，切集或关闭即清空。一起看时暂停采集。");
        Choices((IsLocal ? "关闭采集" : "仅章节图", () => !_collectFrames, () => SetFrameMode(false)),
            ("增加已播画面", () => _collectFrames, () => SetFrameMode(true)));
        NetworkOptions();
    }

    private void SoundOptions()
    {
        Section("音轨");
        var tracks = DrawerAction("选择音轨", () => Audio(AudioButton, new RoutedEventArgs()));
        var name = new TextBlock { MaxWidth = 267, TextTrimming = TextTrimming.CharacterEllipsis };
        tracks.Content = name;
        _optionBindings.Add(() =>
        {
            var audio = Engine!.Tracks("audio");
            var current = audio.FirstOrDefault(t => t.Selected);
            bool available = audio.Count > 0;
            tracks.IsEnabled = available;
            name.Text = current != null ? current.Title + "  ﹀" : available ? "选择音轨" : "没有可选音轨";
            tracks.ToolTip = current?.Title;
        });
        OptionRows.Children.Add(tracks);
        EffectOptions();
        Section("本机解码");
        Choices(("自动 PCM", () => Output.Audio == AudioMode.Automatic, () => ChangeOutput(AudioMode.Automatic)),
            ("双声道", () => Output.Audio == AudioMode.Stereo, () => ChangeOutput(AudioMode.Stereo)),
            ("多声道", () => Output.Audio == AudioMode.Multichannel, () => ChangeOutput(AudioMode.Multichannel)));
        Section("功放直通", "请先调低功放音量。直通时请用功放调节音量，一起看和变速播放使用 PCM。");
        Choices(("光纤直通", () => Output.Audio == AudioMode.Optical, () => ChangeOutput(AudioMode.Optical)),
            ("HDMI 直通", () => Output.Audio == AudioMode.Hdmi, () => ChangeOutput(AudioMode.Hdmi)));
        var encoded = (UniformGrid)OptionRows.Children[^1];
        _optionBindings.Add(() => encoded.IsEnabled = Room == null && Math.Abs(Engine!.Number("speed", 1) - 1) <= .001);
        Section("声音同步");
        AdjustmentRow("audio-delay", "提前", "延后", .1, 0, -30, 30);
    }

    private void CaptionOptions()
    {
        Section("主字幕", "拖入字幕文件可切换主字幕。按住 Shift 拖入可添加副字幕。");
        Choices(("打开台词本　Ctrl+F", () => false, ShowDialogue));
        Choices(("切换字幕", () => false, () => Subtitles(SubtitleButton, new RoutedEventArgs())),
            ("载入文件", () => false, () => PickLocalSubtitle(false)),
            ("关闭字幕", () => Engine!.Get("sid") == "no", DisableSubtitles));
        Section("副字幕", "默认显示在画面上方。图片字幕或自带定位的字幕可能重叠。");
        Choices(("选择副字幕", () => false, () => ShowCaptionMenu(true)),
            ("主副互换", () => false, SwapCaptions),
            ("关闭副字幕", () => Engine!.Get("secondary-sid") == "no", DisableSecondary));
        Section("主字幕同步", "每次调整 0.1 秒，点击中间的数值重置。");
        AdjustmentRow("sub-delay", "提前", "延后", .1, 0, -30, 30);
        Section("副字幕同步");
        AdjustmentRow("secondary-sub-delay", "提前 0.1 秒", "延后 0.1 秒", .1, 0, -30, 30);
        Section("文字大小", "图片字幕和部分带样式的字幕可能不受影响。");
        AdjustmentRow("sub-scale", "缩小", "放大", .1, 1, .5, 3);
        Section("主字幕位置", "浮动控制栏显示时，普通文字会临时避让。收起后恢复设定位置。");
        AdjustmentRow("sub-pos", "上移", "下移", 2, 100, 20, 110);
        Section("副字幕位置");
        AdjustmentRow("secondary-sub-pos", "上移 2%", "下移 2%", 2, 0, 0, 100);
        CaptionStyleOptions();
    }

    private double Adjusted(string key, double fallback)
    {
        var value = Engine!.Setting(key, fallback);
        if (!_adjustments.TryGetValue(key, out var edit)) return value;
        if (edit.Until > Environment.TickCount64 && Math.Abs(edit.Value - value) > .001) return edit.Value;
        _adjustments.Remove(key);
        return value;
    }

    private void AdjustmentRow(string key, string minus, string plus, double step, double reset, double min, double max)
    {
        void Adjust(int direction)
        {
            var value = direction == 0 ? reset : Math.Clamp(Adjusted(key, reset) + direction * step, min, max);
            _adjustments[key] = (value, Environment.TickCount64 + 600);
            Engine!.SetNumber(key, value);
        }
        var row = new UniformGrid { Rows = 1 };
        var restore = DrawerAction("", () => Adjust(0));
        restore.Tag = key;
        restore.ToolTip = "点击重置";
        restore.Foreground = (Brush)FindResource("Accent");
        _optionBindings.Add(() =>
        {
            var value = Adjusted(key, reset);
            restore.Content = key switch
            {
                "sub-scale" => $"{value:0%}", "sub-pos" or "secondary-sub-pos" => $"{value:0}%",
                _ => $"{value:+0.0;-0.0;0.0} 秒"
            };
        });
        row.Children.Add(DrawerAction(minus, () => Adjust(-1)));
        row.Children.Add(restore);
        row.Children.Add(DrawerAction(plus, () => Adjust(1)));
        OptionRows.Children.Add(row);
    }

    private void ShortcutOptions()
    {
        TimeOptions();
        RepeatOptions();
        if (Room == null && !_openingRoom) SleepOptions();
        CustomSkipOptions();
        Section("播放操作", "单击画面暂停或继续，双击全屏。" + _input.PictureText + _input.WheelText + "右键打开播放设置。");
        foreach (var (key, note) in new (string, string)[]
        {
            ("空格", "播放或暂停"), ("← / →", $"后退或前进 {_input.Jump} 秒"),
            ("Ctrl + ← / →", "后退或前进 1 秒"), ("上拖或按 Ctrl", "拖动进度条时精调"),
            ("Ctrl + F", "在台词本里搜索主字幕"), ("Ctrl + ↑ / ↓", "上一句或下一句台词"),
            ("Ctrl + B", "记住当前画面"), ("Ctrl + Shift + B", "查看时间书签"),
            ("Ctrl + R", "切换单集循环"),
            ("Ctrl + H", "切换硬解与软件解码"),
            ("Shift + ← / →", $"后退或前进 {_input.LongJump} 秒"), ("0 – 9", "跳转到 0% – 90%"),
            ("Ctrl + Z", "撤销大幅跳转或跳过片头"),
            ("↑ / ↓", $"音量增减 {_input.VolumeStep}%"), ("M", "静音"), ("[ / ]", "减速或加速"), ("F / F11", "全屏"),
            ("Shift + [ / ]", "微调倍速，每次 0.05 倍"), ("退格键", "恢复正常速度"),
            ("Ctrl + L", "锁定全屏操作，按 Esc 解锁"),
            ("W", "切换窗口控制栏自动隐藏"),
            ("按住 L", "临时加速，松开恢复"), ("G", "跳转到时间"), ("英文 , / .", "上一帧或下一帧"),
            ("A / B / C", "起点、终点、取消循环"), ("Z", "定时暂停"),
            ("Ctrl + M", "边看边选"), ("P / N", "上一项或下一项"), ("E", "选集或清单"), ("T", "一起看"),
            ("Ctrl + E", "搜索本地播放队列"),
            ("Ctrl + Shift + M", "桌面小窗"),
            ("R", "顺时针旋转 90°"), ("Ctrl + 加 / 减", "缩放画面"), ("Ctrl + 0", "还原画面比例和方向"),
            ("S / Shift + S", "主字幕或副字幕"), ("D / Shift + D", "切换弹幕或打开设置"),
            ("K", "跳过当前片头或片尾"),
            ("Shift + K", "自定片头片尾时长"),
            ("Ctrl + S", "截图（含字幕）"), ("Ctrl + Shift + S", "截图（纯画面）"),
            ("V", "切换播放版本"), ("I", "播放信息"), ("Ctrl + ,", "播放设置"), ("Esc", "收起面板或返回")
        })
        {
            if (key == "Z" && Room != null || key == "V" && VersionButton.Visibility != Visibility.Visible ||
                key == "K" && _segments.Length == 0 || key == "Ctrl + M" && MiniButton.Visibility != Visibility.Visible ||
                key is "P / N" or "E" && PlayingPage == null && !IsLocal || key == "T" && _client == null ||
                key == "Ctrl + E" && !IsLocal || key == "Shift + K" && SkipPanel == null) continue;
            var row = new DockPanel { Margin = new Thickness(1, 7, 1, 7) };
            var hint = IsLocal ? key switch { "E" => "本地队列", "P / N" => "上个或下个文件", _ => note } : note;
            row.Children.Add(new TextBlock { Text = hint, FontSize = 13, VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(new Border
            {
                Padding = new Thickness(9, 4, 9, 4), HorizontalAlignment = HorizontalAlignment.Right,
                CornerRadius = new CornerRadius(6), Background = (Brush)FindResource("Panel"),
                Child = new TextBlock { Text = key, FontSize = 13, Foreground = (Brush)FindResource("Accent") }
            });
            OptionRows.Children.Add(row);
        }
    }
}
