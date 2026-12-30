using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace Lumora.Windows.Playback;

internal partial class FileFinder : UserControl
{
    internal event Action? Changed;
    internal string Query => Filter.Text.Trim();
    private bool _ignore;

    internal FileFinder()
    {
        InitializeComponent();
        Clear.Click += (_, _) =>
        {
            Filter.Clear();
            Filter.Focus();
        };
        Filter.TextChanged += (_, _) =>
        {
            Hint.Visibility = Filter.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            Clear.Visibility = Filter.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (!_ignore) Changed?.Invoke();
        };
    }

    internal void Reset()
    {
        _ignore = true;
        try { Filter.Clear(); }
        finally { _ignore = false; }
    }

    internal static int[] Find(string query, int count, Func<int, string> path)
    {
        if (query.Length == 0) return Enumerable.Range(0, count).ToArray();
        if (query[0] is '#' or '＃' && query.Length > 1 &&
            int.TryParse(query.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out int number))
            return number > 0 && number <= count ? [number - 1] : [];
        var words = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var hits = new List<int>();
        for (int i = 0; i < count; i++)
        {
            // 只在已经加入队列的文件名内匹配，不读取目录或文件。
            string name = Path.GetFileName(path(i));
            if (words.All(word => name.Contains(word, StringComparison.OrdinalIgnoreCase))) hits.Add(i);
        }
        return hits.ToArray();
    }
}

internal partial class PlayerView
{
    private int _fileQueryRevision;
    private int[] _fileResults = [];
    private bool _typingFile;
    internal FileFinder? LocalFinder { get; private set; }

    private void SetupFileSearch()
    {
        EpisodePanel.SizeChanged += (_, _) => FitFileList();
        CompactQueue.Content = "\uE721";
        CompactQueue.ToolTip = "搜索队列（Ctrl+E）";
        System.Windows.Automation.AutomationProperties.SetName(CompactQueue, "搜索本地队列");
        PageJump.IsHitTestVisible = true;
        PageJump.Focusable = true;
        PageJump.ToolTip = "选择页码";
        PageJump.Cursor = Cursors.Hand;
        PageLabel.Foreground = (System.Windows.Media.Brush)FindResource("Accent");
    }

    private void EnableFileFinder(bool focus)
    {
        if (LocalFinder == null)
        {
            LocalFinder = new FileFinder();
            QueueHeader.Children.Add(LocalFinder);
            LocalFinder.Changed += FilterChanged;
            LocalFinder.Filter.PreviewKeyDown += FilterKey;
        }
        LocalFinder.Visibility = Visibility.Visible;
        if (!focus) return;
        _ = Dispatcher.InvokeAsync(() =>
        {
            if (_stopping || _switching || !LocalFinder.IsVisible) return;
            LocalFinder.Filter.Focus();
            LocalFinder.Filter.SelectAll();
        }, DispatcherPriority.Loaded);
    }

    private void CloseFileSearch()
    {
        _fileQueryRevision++;
        _filesRevision++;
        _typingFile = false;
        if (LocalFinder == null) return;
        if (LocalFinder.IsKeyboardFocusWithin && !_stopping) Focus();
        LocalFinder.Reset();
        LocalFinder.Visibility = Visibility.Collapsed;
    }

    private void FocusFileSearch()
    {
        if (!IsLocal || _stopping || _switching || !(_ready || _failed)) return;
        if (!EpisodePanel.IsVisible) ToggleFileList();
        EnableFileFinder(true);
    }

    private void ToggleFileSearch()
    {
        if (LocalFinder?.IsVisible != true) { FocusFileSearch(); return; }
        CloseFileSearch();
        RenderFiles(FileIndex);
        Focus();
    }

    private async void FilterChanged()
    {
        if (_stopping || _switching || LocalFinder is not { IsVisible: true } finder) return;
        int revision = ++_fileQueryRevision;
        _filesRevision++;
        DismissMenu();
        _typingFile = true;
        EpisodeScroller.IsEnabled = EpisodePager.IsEnabled = false;
        if (finder.Query.Length > 0) await Task.Delay(110);
        if (revision != _fileQueryRevision || _stopping || _switching || !finder.IsVisible) return;
        RenderFiles(finder.Query.Length == 0 ? FileIndex : null, 0);
    }

    private void FilterKey(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.PageUp or Key.PageDown) || Keyboard.Modifiers != ModifierKeys.None) return;
        e.Handled = true;
        if (e.IsRepeat || _stopping || _switching || LocalFinder?.IsVisible != true) return;
        if (_typingFile) RenderFiles(null, 0);
        if (e.Key != Key.Enter)
        {
            TurnFilePage(e.Key == Key.PageUp ? -1 : 1);
            return;
        }
        if (LocalFinder.Query.Length == 0 || _fileResults.Length == 0) return;
        var file = _files[_fileResults[_filePage]];
        if (file == _local)
        {
            if (_failed) TryAgain(RetryPlayback, new RoutedEventArgs());
            else HideSidePanel(this, e);
            return;
        }
        Focus();
        RequestFile(file, playNow: true);
    }

    private void TurnFilePage(int step)
    {
        int offset = _filePage + step * FilePageSize;
        if (_stopping || _switching || _typingFile || offset < 0 || offset >= _fileResults.Length) return;
        RenderFiles(null, offset);
    }

    private void JumpToQueuePage(object sender, RoutedEventArgs e)
    {
        if (!IsLocal || _stopping || _switching || _typingFile || !EpisodePanel.IsVisible) return;
        int revision = _filesRevision;
        var menu = new ContextMenu { MaxHeight = Math.Max(150, ActualHeight - 160) };
        for (int index = 0; index < _fileResults.Length; index += FilePageSize)
        {
            int first = index;
            int end = Math.Min(_fileResults.Length, index + FilePageSize);
            var row = new MenuItem
            {
                Header = $"第 {index / FilePageSize + 1} 页　{index + 1} – {end}",
                IsChecked = _filePage == index
            };
            row.Click += (_, _) =>
            {
                if (_stopping || _switching || revision != _filesRevision || !EpisodePanel.IsVisible) return;
                RenderFiles(null, first);
            };
            menu.Items.Add(row);
        }
        ShowMenu(sender, menu);
    }
}
