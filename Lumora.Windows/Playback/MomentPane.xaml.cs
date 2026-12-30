using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace Lumora.Windows.Playback;

internal partial class MomentPane : UserControl
{
    private Moment? _editing;
    private Moment? _removed;
    private string _clock = "";
    private bool _canSave, _canSegment;

    internal event Action<string, bool>? Add;
    internal event Action<Moment, string>? Edit;
    internal event Action<Moment>? Remove;
    internal event Action<Moment>? Return;
    internal event Action<Moment>? Jump;
    internal bool Editing => _editing != null;

    internal MomentPane() => InitializeComponent();

    internal void Display(Moment[] marks, string location, string note, bool busy)
    {
        Privacy.Text = location;
        Summary.Text = note.Length > 0 ? note : $"共 {marks.Length} 项，按时间排序";
        Editor.IsEnabled = Rows.IsEnabled = !busy;
        if (!ReferenceEquals(Rows.ItemsSource, marks))
        {
            Rows.ItemsSource = marks;
            Empty.Visibility = marks.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        Undo.Visibility = _removed == null ? Visibility.Collapsed : Visibility.Visible;
    }

    internal void Reset()
    {
        _removed = null;
        ClearEditor();
    }

    internal void Saved(Moment? removed, Moment? added)
    {
        if (removed != null || _removed?.Id == added?.Id) _removed = removed;
        ClearEditor();
        if (added == null) return;
        _ = Dispatcher.InvokeAsync(() =>
        {
            if (!IsVisible) return;
            if (Rows.ItemContainerGenerator.ContainerFromItem(added) is FrameworkElement row)
                row.BringIntoView();
        }, DispatcherPriority.Loaded);
    }

    internal void Tick(string clock, bool canSave, bool canSegment)
    {
        if (_clock == clock && _canSave == canSave && _canSegment == canSegment) return;
        (_clock, _canSave, _canSegment) = (clock, canSave, canSegment);
        Refresh();
    }

    private void Refresh()
    {
        Save.IsEnabled = Editing || _canSave;
        Segment.IsEnabled = Editing || _canSegment;
        Save.Content = Editing ? "保存名称" : "＋  " + _clock;
        Save.ToolTip = Editing ? "保存名称（回车）" : "添加当前位置（Ctrl+B）";
        Segment.Content = Editing ? "取消" : "保存片段";
        Segment.ToolTip = Editing ? "取消重命名" : "先按 A、B 设置循环区间";
    }

    private void NameChanged(object sender, TextChangedEventArgs e) =>
        Placeholder.Visibility = NameEntry.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

    private void EditKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        if (!e.IsRepeat && Save.IsEnabled) SavePosition(sender, e);
        e.Handled = true;
    }

    private string Caption() => new string(NameEntry.Text.Where(c => !char.IsControl(c)).Take(48).ToArray()).Trim();

    private void SavePosition(object sender, RoutedEventArgs e)
    {
        if (_editing != null) Edit?.Invoke(_editing, Caption());
        else Add?.Invoke(Caption(), false);
    }

    private void SaveSegment(object sender, RoutedEventArgs e)
    {
        if (Editing) ClearEditor();
        else if (_canSegment) Add?.Invoke(Caption(), true);
    }

    internal void ClearEditor()
    {
        _editing = null;
        NameEntry.Clear();
        Refresh();
    }

    private void Rename(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: Moment mark }) return;
        _editing = mark;
        NameEntry.Text = mark.Name;
        NameEntry.Focus();
        NameEntry.SelectAll();
        Refresh();
    }

    private void Restore(object sender, RoutedEventArgs e)
    {
        if (_removed != null) Return?.Invoke(_removed);
    }

    private void Delete(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: Moment mark }) Remove?.Invoke(mark);
    }

    private void Open(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: Moment mark }) Jump?.Invoke(mark);
    }
}
