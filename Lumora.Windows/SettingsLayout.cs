using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Lumora.Windows;

internal sealed partial class SettingsPane
{
    private Brush Ink(string key) => (Brush)FindResource(key);

    private TextBlock Caption(string text) => new()
    {
        Text = text, TextWrapping = TextWrapping.Wrap, Foreground = Ink("Quiet"), FontSize = 13, LineHeight = 20
    };

    private TextBlock Icon(string glyph, double size = 18) => new()
    {
        Text = glyph, FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = size, Foreground = Ink("Accent"),
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
    };

    private StackPanel AddPage(Button tab, string label, string title, string description)
    {
        tab.Content = label;
        tab.Style = (Style)FindResource("Channel");
        tab.Cursor = Cursors.Hand;
        tab.Margin = new Thickness(0, 0, 6, 0);
        tab.Padding = new Thickness(9, 8, 9, 8);
        tab.Click += (_, _) => SwitchPage(tab);
        _tabs.Children.Add(tab);
        var page = new StackPanel { Margin = new Thickness(0, 18, 11, 3), Visibility = Visibility.Collapsed };
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 17) };
        string glyph = tab == General ? "\uE713" : tab == Picture ? "\uE714" : tab == Tracks ? "\uE7F0" :
            tab == Operations ? "\uE765" : tab == Cache ? "\uE753" : "\uE77B";
        head.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(15), Width = 52, Height = 52, Child = Icon(glyph, 25),
            Background = new LinearGradientBrush(Color.FromRgb(73, 51, 39), Color.FromRgb(40, 33, 38), 42),
            BorderThickness = new Thickness(1), BorderBrush = new SolidColorBrush(Color.FromArgb(30, 255, 209, 153)),
            Margin = new Thickness(0, 0, 15, 0)
        });
        var copy = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        copy.Children.Add(new TextBlock { Text = title, FontSize = 23, FontWeight = FontWeights.SemiBold });
        var note = Caption(description);
        note.Margin = new Thickness(1, 4, 0, 0);
        note.FontSize = 14;
        copy.Children.Add(note);
        head.Children.Add(copy);
        page.Children.Add(head);
        _body.Children.Add(page);
        _sections.Add(tab, page);
        return page;
    }

    private void SwitchPage(Button tab, double offset = 0)
    {
        ResetSearch(tab);
        foreach (var (button, section) in _sections)
        {
            var active = tab == button;
            button.Foreground = active ? Ink("Accent") : Ink("Quiet");
            button.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
            button.Background = active ? Ink("ActionFill") : Brushes.Transparent;
            section.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        }
        _captionSample.Visibility = tab == Tracks ? Visibility.Visible : Visibility.Collapsed;
        _scroll.ScrollToVerticalOffset(offset);
        if (tab == Cache && _refreshCache != null) _ = _refreshCache();
    }

    private StackPanel Group(StackPanel page)
    {
        var rows = new StackPanel { Tag = _sections.First(pair => pair.Value == page).Key };
        page.Children.Add(new Border
        {
            Background = Ink("Panel"), CornerRadius = new CornerRadius(15), Child = rows,
            BorderBrush = Ink("Line"), BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 0, 12), Padding = new Thickness(20, 1, 20, 1)
        });
        return rows;
    }

    private void Row(StackPanel group, string name, string description, FrameworkElement control, string glyph,
        Action? activate = null, string values = "", FrameworkElement? focus = null)
    {
        if (group.Children.Count > 0)
            group.Children.Add(new Border { Height = 1, Background = Ink("Line"), Margin = new Thickness(38, 0, 0, 0) });
        bool compact = group == _trackRows;
        var line = new DockPanel { Background = Brushes.Transparent, MinHeight = compact ? 64 : 72 };
        AutomationProperties.SetName(control, name);
        control.VerticalAlignment = VerticalAlignment.Center;
        SetDock(control, Dock.Right);
        line.Children.Add(control);
        var icon = Icon(glyph);
        icon.Margin = new Thickness(0, 0, 19, 0);
        line.Children.Add(icon);
        int padding = compact ? 8 : 12;
        var copy = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, padding, 16, padding) };
        var heading = new TextBlock
        {
            Text = name, FontWeight = FontWeights.SemiBold, FontSize = 15,
            TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = name
        };
        copy.Children.Add(heading);
        var note = Caption(description);
        note.Margin = new Thickness(0, 4, 0, 0);
        copy.Children.Add(note);
        line.Children.Add(copy);

        // 文本区也能点选。滑块及退出登录仅由原控件处理，避免误触。
        if (control is CheckBox toggle) activate = () => toggle.IsChecked = toggle.IsChecked != true;
        if (activate != null)
        {
            line.Cursor = Cursors.Hand;
            line.MouseEnter += (_, _) => heading.Foreground = Ink("Accent");
            line.MouseLeave += (_, _) => heading.ClearValue(TextBlock.ForegroundProperty);
            line.MouseLeftButtonUp += (_, e) =>
            {
                if (control.IsMouseOver || !control.IsEnabled) return;
                e.Handled = true;
                control.Focus();
                activate();
            };
        }
        group.Children.Add(line);
        // 不把输入焦点交给清空书签或记录等操作，避免按住回车时误触。
        if (group.Tag is Button tab)
            RegisterSetting(tab, line, focus ?? (control is Button && activate == null ? tab : control),
                name, description, glyph, values);
    }

    private Button Choice<T>(StackPanel group, string name, string note, T[] values, Func<T, string> format, T selected,
        Action<T> select, string glyph, Action<ContextMenu, T, Action<T>>? custom = null)
    {
        var label = new TextBlock { Text = format(selected), VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 9, 0) };
        var face = new DockPanel();
        var arrow = Icon("\uE70D", 11);
        arrow.Foreground = Ink("Quiet");
        SetDock(arrow, Dock.Right);
        face.Children.Add(arrow);
        face.Children.Add(label);
        var picker = new Button
        {
            Background = Ink("Raised"), Content = face, MinWidth = 158, Padding = new Thickness(14, 9, 14, 9),
            HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
        void OpenMenu()
        {
            var menu = new ContextMenu { PlacementTarget = picker, Placement = PlacementMode.Bottom, MinWidth = picker.ActualWidth };
            void Choose(T value)
            {
                selected = value;
                label.Text = format(value);
                AutomationProperties.SetName(picker, $"{name}，{label.Text}");
                select(value);
                MarkEdited();
            }
            if (custom != null) custom(menu, selected, Choose);
            else
            {
                foreach (var value in values)
                {
                    var entry = new MenuItem { Header = format(value), IsChecked = Equals(selected, value) };
                    entry.Click += (_, _) => Choose(value);
                    menu.Items.Add(entry);
                }
            }
            picker.ContextMenu = menu;
            menu.IsOpen = true;
        }
        picker.Click += (_, _) => OpenMenu();
        Row(group, name, note, picker, glyph, OpenMenu, string.Join(" ", values.Select(format)));
        AutomationProperties.SetName(picker, $"{name}，{label.Text}");
        return picker;
    }

    private void Tip(StackPanel page, string text)
    {
        var tip = new DockPanel { Margin = new Thickness(4, 3, 4, 5) };
        var info = Icon("\uE946", 15);
        info.VerticalAlignment = VerticalAlignment.Top;
        info.Foreground = Ink("Quiet");
        info.Margin = new Thickness(0, 3, 10, 0);
        tip.Children.Add(info);
        tip.Children.Add(Caption(text));
        page.Children.Add(tip);
    }
}
