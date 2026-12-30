using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Lumora.Windows.Playback;

// 只为可见行高亮关键词，容器复用时清掉上一句的样式。
internal sealed class DialogueWords : TextBlock
{
    public DialogueWords() => DataContextChanged += (_, e) =>
    {
        Inlines.Clear();
        if (e.NewValue is not DialoguePane.Row row) return;
        var text = row.Cue.Text;
        var phrase = row.Phrase;
        int from = 0;
        for (int count = 0; phrase.Length > 0 && count < 16; count++)
        {
            int at = text.IndexOf(phrase, from, StringComparison.OrdinalIgnoreCase);
            if (at < 0) break;
            if (at > from) Inlines.Add(new Run(text[from..at]));
            Inlines.Add(new Run(text.Substring(at, phrase.Length))
            {
                Background = (Brush)FindResource("Accent"), Foreground = (Brush)FindResource("OnAccent")
            });
            from = at + phrase.Length;
        }
        if (from < text.Length) Inlines.Add(new Run(text[from..]));
    };
}

internal partial class DialoguePane : UserControl
{
    internal sealed record Row(DialogueCue Cue, string Time, string Phrase);
    private readonly DispatcherTimer _search = new() { Interval = TimeSpan.FromMilliseconds(125) };
    private readonly List<DialogueCue> _cues = [];
    private ObservableCollection<Row> _rows = [];
    private string _phrase = "";
    private bool _live, _following, _ready;
    private bool _allowSeek, _allowLoop, _loopActive;
    private double _delay, _position;
    private int _index = -1;
    internal event Action<DialogueCue>? Jump;
    internal event Action<DialogueCue?>? RepeatRequested;
    internal event Action<int>? NativeStep;
    internal int Total => _cues.Count;
    internal bool Live => _live;
    internal bool Following => _following;
    internal DialogueCue? Current => (Lines.SelectedItem as Row)?.Cue;

    internal DialoguePane()
    {
        InitializeComponent();
        _search.Tick += (_, _) => Search();
    }

    internal void Reset(string title, string note)
    {
        _ready = _live = false;
        _search.Stop();
        _cues.Clear();
        _rows = [];
        Lines.ItemsSource = null;
        _phrase = Filter.Text = "";
        _index = -1;
        _loopActive = false;
        Summary.Text = "主字幕";
        Previous.IsEnabled = Next.IsEnabled = Repeat.IsEnabled = Follow.IsEnabled = false;
        EmptyMessage(title, note);
    }

    private void EmptyMessage(string title, string note)
    {
        Message.Text = title;
        Detail.Text = note;
        Empty.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    internal void ShowLines(DialogueCue[] cues, double delay)
    {
        _ready = true;
        _live = cues.Length == 0;
        _delay = delay;
        _cues.Clear();
        _cues.AddRange(cues);
        Search();
    }

    private Row MakeRow(DialogueCue cue) => new(cue, PlayerView.Clock(Math.Max(0, cue.Start + _delay)), _phrase);

    private bool Matches(DialogueCue cue) => _phrase.Length == 0 ||
        cue.Text.Contains(_phrase, StringComparison.OrdinalIgnoreCase);

    internal void Receive(DialogueCue cue)
    {
        if (!_live || _cues.Count >= 2000) return;
        int at = DialogueScript.At(_cues, cue.Start);
        if (at >= 0 && _cues[at].Start == cue.Start) return;
        _cues.Insert(at + 1, cue);
        if (Matches(cue)) _rows.Insert(RowAt(cue.Start) + 1, MakeRow(cue));
        _index = -1;
        SummaryText();
    }

    private void FilterChanged(object sender, TextChangedEventArgs e)
    {
        Placeholder.Visibility = Filter.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Clear.Visibility = Filter.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        _search.Stop();
        if (_ready) _search.Start();
    }

    private void ClearFilter(object sender, RoutedEventArgs e)
    {
        Filter.Clear();
        Search();
        Filter.Focus();
    }

    private void FilterKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && !e.IsRepeat)
        {
            Search();
            if (_rows.Count > 0) Jump?.Invoke(_rows[0].Cue);
            e.Handled = true;
        }
        else if (e.Key is Key.Up or Key.Down && Keyboard.Modifiers == ModifierKeys.Control)
        {
            if (!e.IsRepeat) Navigate(e.Key == Key.Up ? -1 : 1);
            e.Handled = true;
        }
    }

    private void Search()
    {
        _search.Stop();
        if (!_ready) return;
        _phrase = Filter.Text.Trim();
        _rows = new ObservableCollection<Row>(_cues.Where(Matches).Select(MakeRow));
        Lines.ItemsSource = _rows;
        _index = -1;
        SetFollowing(_phrase.Length == 0);
        SummaryText();
        if (_rows.Count > 0 && !_following) Lines.ScrollIntoView(_rows[0]);
        Refresh();
    }

    private void SummaryText()
    {
        string scope = _live ? "已收录" : _cues.Count == DialogueScript.Capacity ? "前" : "共";
        Summary.Text = _phrase.Length == 0 ? $"{scope} {_cues.Count} 句" : $"找到 {_rows.Count} 句 · {scope} {_cues.Count} 句";
        if (_live && _cues.Count == 0)
            EmptyMessage("等下一句台词", "此字幕无法预读全文。面板打开时会收录播放中出现的文字，最多 2000 句。");
        else EmptyMessage("没找到这句台词", _live ? "仅搜索面板打开时收录的内容。" : "试试更短的词，或检查主字幕语言。");
        Follow.IsEnabled = _cues.Count > 0;
    }

    private int RowAt(double position)
    {
        int low = 0, high = _rows.Count;
        while (low < high)
        {
            int mid = low + (high - low) / 2;
            if (_rows[mid].Cue.Start <= position) low = mid + 1;
            else high = mid;
        }
        return low - 1;
    }

    internal void Update(double position, double delay, bool canSeek, bool canLoop, bool looping)
    {
        if (!_ready) return;
        _position = position - delay;
        if (_allowSeek != canSeek || Lines.Tag == null)
        {
            _allowSeek = canSeek;
            Lines.Tag = canSeek;
            Lines.ToolTip = canSeek ? null : "当前仅可浏览，不能调整播放进度";
        }
        _allowLoop = canLoop;
        _loopActive = looping;
        if (_delay != delay) { _delay = delay; Search(); }
        else Refresh();
    }

    private void Refresh()
    {
        int at = RowAt(_position + .005);
        int selected = at >= 0 && _rows[at].Cue.End > _position ? at : -1;
        if (selected != _index)
        {
            _index = Lines.SelectedIndex = selected;
            if (_following && selected >= 0) Lines.ScrollIntoView(_rows[selected]);
        }
        bool native = _live && _phrase.Length == 0;
        Previous.IsEnabled = _allowSeek && (native || at > 0 || at == 0 && selected < 0);
        Next.IsEnabled = _allowSeek && (native || at + 1 < _rows.Count);
        Repeat.IsEnabled = _allowLoop && (_loopActive || Current != null);
        string title = _loopActive ? "停止复读" : "复读本句";
        if (Equals(Repeat.Content, title)) return;
        Repeat.Content = title;
        Repeat.Foreground = _loopActive ? (Brush)FindResource("Accent") : Brushes.White;
    }

    private void SetFollowing(bool active)
    {
        _following = active;
        Follow.Content = active ? "跟随中" : "定位当前";
        Follow.Foreground = active ? (Brush)FindResource("Accent") : Brushes.White;
        Follow.ToolTip = active ? "点击暂停自动跟随，也可滚动列表" : "清除筛选并跟随播放位置";
    }

    private void Locate(object sender, RoutedEventArgs e)
    {
        if (_following) { SetFollowing(false); return; }
        Filter.Clear();
        Search();
        int at = Math.Max(0, RowAt(_position));
        if (_rows.Count > 0) Lines.ScrollIntoView(_rows[at]);
    }

    private void StopFollow(object sender, MouseWheelEventArgs e) => SetFollowing(false);

    private void CheckScroll(object sender, MouseButtonEventArgs e)
    {
        for (var item = e.OriginalSource as DependencyObject; item != null && item != Lines;
             item = item is Visual ? VisualTreeHelper.GetParent(item) : null)
            if (item is ScrollBar) { SetFollowing(false); break; }
    }

    private void Play(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: Row row } && _allowSeek) Jump?.Invoke(row.Cue);
    }

    private void Step(object sender, RoutedEventArgs e) => Navigate(sender == Previous ? -1 : 1);

    internal void Navigate(int step)
    {
        if (!_ready || !_allowSeek) return;
        if (_search.IsEnabled) Search();
        if (_live && _phrase.Length == 0) { NativeStep?.Invoke(step); return; }
        int at = RowAt(_position + .005);
        int target = step > 0 ? at + 1 : at >= 0 && _position >= _rows[at].Cue.End ? at : at - 1;
        if (target >= 0 && target < _rows.Count)
        {
            Lines.ScrollIntoView(_rows[target]);
            Jump?.Invoke(_rows[target].Cue);
        }
    }

    private void Loop(object sender, RoutedEventArgs e)
    {
        if (_allowLoop && (_loopActive || Current != null)) RepeatRequested?.Invoke(_loopActive ? null : Current);
    }
}
