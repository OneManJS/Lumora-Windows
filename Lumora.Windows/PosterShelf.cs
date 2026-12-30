using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Lumora.Windows;

/// <summary>首页已加载的横排。最后一屏向前补齐，缩放时尽量保留原来查看的海报和键盘焦点。</summary>
internal sealed class PosterShelf : WrapPanel
{
    private readonly TextBlock _range;
    private readonly Button _previous, _next;
    private readonly string _name;
    private readonly Action<int> _remember;
    private int _first, _columns, _wheel;
    private double _width;
    private long _lastWheel;

    internal DockPanel Heading { get; }
    internal int First => _first;
    internal int Columns => _columns;
    internal Button Previous => _previous;
    internal Button Next => _next;
    internal Button More { get; }

    internal PosterShelf(Window owner, string name, int first, Action<int> remember)
    {
        _name = name;
        _remember = remember;
        _first = Math.Max(0, first);
        Button Arrow(string glyph, string hint)
        {
            var button = new Button { Content = glyph, Style = (Style)owner.FindResource("ShelfArrow"),
                Margin = new Thickness(7, 0, 0, 0), ToolTip = hint + "（Shift + 滚轮）" };
            AutomationProperties.SetName(button, $"{name}，{hint}");
            return button;
        }

        Heading = new DockPanel { Margin = new Thickness(6, 12, 6, 8) };
        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        DockPanel.SetDock(actions, Dock.Right);
        Heading.Children.Add(actions);
        Heading.Children.Add(new TextBlock { Text = name, Style = (Style)owner.FindResource("SectionTitle") });
        _range = new TextBlock { Margin = new Thickness(0, 0, 10, 0), FontSize = 13, FontFamily = new FontFamily("Segoe UI"),
            VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)owner.FindResource("Quiet") };
        More = new Button { Content = "查看全部", Background = Brushes.Transparent, Padding = new Thickness(9, 5, 9, 5),
            Foreground = (Brush)owner.FindResource("Quiet") };
        AutomationProperties.SetName(More, $"查看全部{name}");
        _previous = Arrow("\uE76B", "上一组");
        _next = Arrow("\uE76C", "下一组");
        actions.Children.Add(_range);
        actions.Children.Add(More);
        actions.Children.Add(_previous);
        actions.Children.Add(_next);
        _previous.Click += (_, _) => Move(-1);
        _next.Click += (_, _) => Move(1);
        PreviewKeyDown += OnShelfKey;
        PreviewMouseWheel += OnShelfWheel;
        Heading.PreviewMouseWheel += OnShelfWheel;
    }

    internal void FitSeries(double width)
    {
        if (Children.Count > 0) Fit(width, Math.Clamp((int)(width / 415), 1, Children.Count));
    }

    internal void Fit(double width, int columns)
    {
        if (width < 200 || columns < 1 || Children.Count == 0) return;
        var size = Math.Floor(width / columns);
        if (_columns == columns && _width == size) return;
        _columns = columns;
        _width = size;
        foreach (PosterCard card in Children) card.Resize(size);
        int focus = FocusIndex();
        ShowGroup(focus >= 0 ? Reveal(focus) : _first, false);
    }

    private int FocusIndex()
    {
        if (IsKeyboardFocusWithin)
            for (int i = 0; i < Children.Count; i++)
                if (Children[i].IsKeyboardFocusWithin) return i;
        return -1;
    }

    private int Reveal(int index) => index < _first ? index : index >= _first + _columns ? index - _columns + 1 : _first;

    private void ShowGroup(int first, bool animate)
    {
        int total = Children.Count;
        int limit = Math.Max(0, total - _columns);
        int old = _first;
        _first = Math.Clamp(first, 0, limit);
        for (int i = 0; i < total; i++)
            Children[i].Visibility = i >= _first && i < _first + _columns ? Visibility.Visible : Visibility.Collapsed;
        _previous.IsEnabled = _first > 0;
        _next.IsEnabled = _first < limit;
        _range.Text = $"{_first + 1} – {Math.Min(_first + _columns, total)}  /  {total}";
        _range.ToolTip = $"{_name}，第 {_first + 1} 至 {Math.Min(_first + _columns, total)} 项，共 {total} 项";
        _range.Visibility = _previous.Visibility = _next.Visibility = limit > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (old != _first) _remember(_first);
        if (animate && old != _first && SystemParameters.ClientAreaAnimation)
            BeginAnimation(OpacityProperty, new DoubleAnimation(.74, 1, TimeSpan.FromMilliseconds(125))
                { FillBehavior = FillBehavior.Stop });
    }

    private void Move(int direction)
    {
        if (_columns == 0) return;
        int selected = FocusIndex();
        int offset = selected - _first;
        int first = Math.Clamp(_first + direction * _columns, 0, Math.Max(0, Children.Count - _columns));
        if (first == _first) return;
        bool previous = _previous.IsKeyboardFocused, next = _next.IsKeyboardFocused;
        ShowGroup(first, true);
        if (selected >= 0) Children[first + offset].Focus();
        else if (next && !_next.IsEnabled) _previous.Focus();
        else if (previous && !_previous.IsEnabled) _next.Focus();
    }

    private void OnShelfWheel(object sender, MouseWheelEventArgs e) =>
        e.Handled = Scroll(e.Delta, Keyboard.Modifiers, Environment.TickCount64);

    internal bool Scroll(int delta, ModifierKeys modifiers, long now)
    {
        if (modifiers != ModifierKeys.Shift || _columns <= 0 || Children.Count <= _columns || delta == 0)
        {
            _wheel = 0;
            return false;
        }
        if (now - _lastWheel > 450 || Math.Sign(_wheel) != Math.Sign(delta)) _wheel = 0;
        _lastWheel = now;
        _wheel += Math.Clamp(delta, -120, 120);
        if (Math.Abs(_wheel) < 120) return true;
        Move(-Math.Sign(_wheel));
        _wheel %= 120;
        return true;
    }

    private void OnShelfKey(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is not PosterCard card || _columns <= 0 || Keyboard.Modifiers != ModifierKeys.None) return;
        int index = Children.IndexOf(card);
        if (index < 0) return;
        int target = e.Key switch
        {
            Key.Home => 0, Key.End => Children.Count - 1,
            Key.Left => index - 1, Key.Right => index + 1, _ => -1
        };
        if (target < 0 || target >= Children.Count) return;
        e.Handled = true;
        if (target < _first || target >= _first + _columns) ShowGroup(Reveal(target), false);
        Children[target].Focus();
    }
}
