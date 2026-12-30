using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Lumora.Windows;

internal sealed partial class SettingsPane
{
    private sealed record Destination(Button Tab, FrameworkElement Line, FrameworkElement Control,
        string Title, string Hint, string Glyph, string Extra);
    private readonly List<Destination> _destinations = [];
    private readonly StackPanel _matches = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 19, 11, 0) };
    private readonly List<Button> _matchButtons = [];
    private Button? _currentTab;
    private int _activeMatch, _findRevision;
    private Panel? _located;
    private Brush? _original;
    private double _savedOffset;
    private bool _resetting;
    internal TextBox FindSetting { get; } = new() { MaxLength = 80, FontSize = 14 };
    internal IReadOnlyList<Button> Matches => _matchButtons;

    private Border SearchHeader()
    {
        var top = new DockPanel();
        var field = new Border
        {
            Height = 35, Width = 210, CornerRadius = new CornerRadius(18), Background = Ink("Panel"),
            BorderBrush = Ink("Line"), BorderThickness = new Thickness(1), Margin = new Thickness(8, 0, 0, 4),
            VerticalAlignment = VerticalAlignment.Center
        };
        var line = new DockPanel { Margin = new Thickness(11, 0, 6, 0) };
        field.Child = line;
        var magnify = Icon("\uE721", 14);
        magnify.Foreground = Ink("Quiet");
        magnify.Margin = new Thickness(0, 0, 8, 0);
        line.Children.Add(magnify);
        var hint = Caption("Ctrl+F");
        hint.FontSize = 11;
        hint.Margin = new Thickness(3, 0, 5, 0);
        hint.VerticalAlignment = VerticalAlignment.Center;
        SetDock(hint, Dock.Right);
        line.Children.Add(hint);
        var clear = new Button
        {
            Style = (Style)FindResource("IconButton"), Content = "\uE711", FontSize = 12,
            Padding = new Thickness(5), ToolTip = "清空搜索（Esc）", Visibility = Visibility.Collapsed
        };
        AutomationProperties.SetName(clear, "清空设置搜索");
        clear.Click += (_, _) => { FindSetting.Clear(); FindSetting.Focus(); };
        SetDock(clear, Dock.Right);
        line.Children.Add(clear);
        var area = new Grid();
        var placeholder = Caption("查找设置");
        placeholder.VerticalAlignment = VerticalAlignment.Center;
        placeholder.IsHitTestVisible = false;
        area.Children.Add(placeholder);
        FindSetting.Style = (Style)FindResource("FilmSearch");
        AutomationProperties.SetName(FindSetting, "查找设置");
        FindSetting.ToolTip = "按名称或选项查找，支持多个关键词";
        area.Children.Add(FindSetting);
        line.Children.Add(area);
        SetDock(field, Dock.Right);
        top.Children.Add(field);
        top.Children.Add(_tabs);
        _body.Children.Add(_matches);

        void Adapt()
        {
            double width = top.ActualWidth;
            bool tight = width < 710;
            field.Width = Math.Clamp(width * .26, 158, 244);
            hint.Visibility = !tight && FindSetting.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            foreach (var tab in _sections.Keys)
            {
                tab.Padding = new Thickness(tight ? 5 : 10, 8, tight ? 5 : 10, 8);
                tab.FontSize = tight ? 14 : 16;
                tab.Margin = new Thickness(0, 0, tight ? 3 : 6, 0);
            }
        }
        top.SizeChanged += (_, _) => Adapt();
        field.MouseLeftButtonDown += (_, e) =>
        {
            if (clear.IsMouseOver || FindSetting.IsMouseOver) return;
            FindSetting.Focus();
            e.Handled = true;
        };
        FindSetting.IsKeyboardFocusWithinChanged += (_, _) =>
            field.BorderBrush = Ink(FindSetting.IsKeyboardFocusWithin ? "Accent" : "Line");
        FindSetting.TextChanged += (_, _) =>
        {
            bool empty = FindSetting.Text.Length == 0;
            placeholder.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            clear.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
            hint.Visibility = empty && top.ActualWidth >= 710 ? Visibility.Visible : Visibility.Collapsed;
            if (!_resetting) FindMatches();
        };
        FindSetting.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Down or Key.Up or Key.Enter) || _matchButtons.Count == 0 ||
                Keyboard.Modifiers != ModifierKeys.None) return;
            e.Handled = true;
            if (e.Key == Key.Enter)
            {
                if (!e.IsRepeat) ChooseDestination(_matchButtons[_activeMatch]);
                return;
            }
            HighlightMatch(_activeMatch + (e.Key == Key.Up ? -1 : 1));
        };
        return new Border
        {
            Child = top, BorderBrush = Ink("Line"), BorderThickness = new Thickness(0, 0, 0, 1),
            Margin = new Thickness(0, 0, 11, 0)
        };
    }

    internal bool FindShortcut(Key key, ModifierKeys modifiers)
    {
        if (key == Key.F && modifiers == ModifierKeys.Control)
        {
            FindSetting.Focus();
            FindSetting.SelectAll();
            return true;
        }
        if (key != Key.Escape || modifiers != ModifierKeys.None || FindSetting.Text.Length == 0) return false;
        FindSetting.Clear();
        FindSetting.Focus();
        return true;
    }

    // 仅索引当前可用的设置项和固定选项文字，不从可视树读取账号、地址、路径或清单内容。
    private void RegisterSetting(Button tab, FrameworkElement line, FrameworkElement control, string name,
        string note, string glyph, string values = "")
    {
        string aliases = name switch
        {
            "视频解码" => "GPU CPU D3D11VA DXVA2 NVDEC 回拷 硬件加速 软解 显卡",
            "软解线程" => "软件解码 省内存 CPU 线程数 多核 4K 8K AV1 HEVC threads",
            "HDR 转 SDR" => "色调映射 高亮 曲线 BT.2390 Hable Mobius",
            "缩放画质" => "流畅 4K 超高清 插值",
            "去隔行" => "50i 60i 1080i 电视",
            "音频输出" => "杜比 Atmos TrueHD DTS HDMI AC-3 直通",
            "声音效果" => "夜间 人声 对白 增强",
            "副字幕" => "双语 双字幕 第二字幕",
            "前进和后退" => "快进 快退 快捷键",
            "默认倍速" => "速度 变速",
            _ => ""
        };
        _destinations.Add(new Destination(tab, line, control, name, note, glyph, $"{values} {aliases}"));
    }

    private void FindMatches()
    {
        if (_currentTab == null) return;
        var terms = FindSetting.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (terms.Length == 0)
        {
            if (_matches.Visibility == Visibility.Visible) SwitchPage(_currentTab, _savedOffset);
            return;
        }
        CancelHighlight();
        if (_matches.Visibility != Visibility.Visible) _savedOffset = _scroll.VerticalOffset;
        foreach (var page in _sections.Values) page.Visibility = Visibility.Collapsed;
        _captionSample.Visibility = Visibility.Collapsed;
        _matches.Visibility = Visibility.Visible;
        _matches.Children.Clear();
        _matchButtons.Clear();
        var matches = _destinations.Select(d => (Target: d, Score: Score(d)))
            .Where(r => r.Score >= 0).OrderBy(r => r.Score).ToArray();
        var summary = matches.Length == 0 ? "没有找到相关设置" : $"找到 {matches.Length} 项设置";
        _matches.Children.Add(new TextBlock { Text = summary, FontSize = 22, FontWeight = FontWeights.SemiBold });
        var note = Caption(matches.Length == 0 ? "可以换个关键词，例如“字幕”“倍速”或“硬解”。" :
            "↑ ↓ 选择    Enter 定位到设置    Esc 返回");
        note.Margin = new Thickness(0, 5, 0, 15);
        _matches.Children.Add(note);
        foreach (var (target, _) in matches)
        {
            var button = MakeMatch(target);
            _matchButtons.Add(button);
            _matches.Children.Add(button);
        }
        _scroll.ScrollToTop();
        if (_matchButtons.Count > 0) HighlightMatch(0, false);

        int Score(Destination d)
        {
            int score = 0;
            foreach (var part in terms)
            {
                if (d.Title.Equals(part, StringComparison.OrdinalIgnoreCase)) continue;
                if (d.Title.Contains(part, StringComparison.OrdinalIgnoreCase)) score += 1;
                else if (d.Extra.Contains(part, StringComparison.OrdinalIgnoreCase)) score += 2;
                else if (d.Hint.Contains(part, StringComparison.OrdinalIgnoreCase)) score += 3;
                else if (d.Tab.Content?.ToString()?.Contains(part, StringComparison.OrdinalIgnoreCase) == true) score += 4;
                else return -1;
            }
            return score;
        }
    }

    private Button MakeMatch(Destination target)
    {
        var line = new DockPanel();
        var badge = Icon(target.Glyph, 20);
        badge.Margin = new Thickness(0, 0, 16, 0);
        line.Children.Add(badge);
        var path = Caption($"{target.Tab.Content}   ›");
        path.VerticalAlignment = VerticalAlignment.Center;
        path.Margin = new Thickness(16, 0, 1, 0);
        SetDock(path, Dock.Right);
        line.Children.Add(path);
        var title = new StackPanel();
        title.Children.Add(new TextBlock { Text = target.Title, FontWeight = FontWeights.SemiBold, FontSize = 16 });
        title.Children.Add(new TextBlock
        {
            Text = target.Hint, Foreground = Ink("NavText"), FontSize = 13, Margin = new Thickness(0, 4, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        line.Children.Add(title);
        var button = new Button
        {
            Content = line, HorizontalContentAlignment = HorizontalAlignment.Stretch, Tag = target,
            ToolTip = target.Hint, Margin = new Thickness(0, 0, 0, 8), Padding = new Thickness(17, 13, 17, 13)
        };
        AutomationProperties.SetName(button, $"定位到{target.Tab.Content}中的{target.Title}");
        button.Click += (_, _) => ChooseDestination(button);
        return button;
    }

    private void HighlightMatch(int index, bool bring = true)
    {
        _activeMatch = Math.Clamp(index, 0, _matchButtons.Count - 1);
        foreach (var (i, button) in _matchButtons.Index())
        {
            button.Background = Ink(i == _activeMatch ? "Selected" : "Panel");
            button.BorderBrush = i == _activeMatch ? Ink("Accent") : Brushes.Transparent;
        }
        if (bring) _matchButtons[_activeMatch].BringIntoView();
    }

    private void ChooseDestination(Button button)
    {
        if (!button.IsVisible || !_matchButtons.Contains(button) || button.Tag is not Destination target) return;
        SwitchPage(target.Tab);
        int revision = _findRevision;
        _ = Dispatcher.InvokeAsync(async () =>
        {
            if (revision != _findRevision || !target.Line.IsVisible) return;
            if (target.Control != target.Tab && target.Control.IsEnabled && target.Control.Focusable)
                target.Control.Focus();
            else FindSetting.Focus();
            double y = _scroll.VerticalOffset + target.Line.TranslatePoint(new Point(), _scroll).Y;
            _scroll.ScrollToVerticalOffset(Math.Max(0, y - (_scroll.ViewportHeight - target.Line.ActualHeight) * .38));
            if (target.Line is not Panel panel) return;
            _located = panel;
            _original = panel.Background;
            panel.Background = Ink("Selected");
            await Task.Delay(1100);
            if (revision == _findRevision) CancelHighlight();
        }, DispatcherPriority.Loaded);
    }

    private void CancelHighlight()
    {
        _findRevision++;
        if (_located != null) _located.Background = _original;
        _located = null;
        _original = null;
    }

    private void ResetSearch(Button tab)
    {
        _currentTab = tab;
        CancelHighlight();
        _matches.Visibility = Visibility.Collapsed;
        _matchButtons.Clear();
        _matches.Children.Clear();
        if (FindSetting.Text.Length == 0) return;
        _resetting = true;
        try { FindSetting.Clear(); }
        finally { _resetting = false; }
    }
}
