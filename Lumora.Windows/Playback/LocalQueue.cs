using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace Lumora.Windows.Playback;

internal partial class PlayerView
{
    private const int FilePageSize = 30;
    private int _filePage;
    private int _filesRevision;
    private bool _compactFiles;

    private void FitFileList()
    {
        bool compact = EpisodePanel.ActualHeight is > 0 and < 340;
        if (_compactFiles == compact) return;
        _compactFiles = compact;
        SeasonTitle.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        QueueActions.Margin = compact ? new Thickness(0, 0, 0, 4) : new Thickness(0, 12, 0, 10);
        QueueHeader.Margin = new Thickness(3, 0, 4, compact ? 5 : 12);
        EpisodePager.Margin = new Thickness(0, compact ? 4 : 9, 0, 0);
        if (EpisodePanel.IsVisible && !_stopping && !_typingFile) RenderFiles();
    }

    private void ToggleFileList()
    {
        if (!IsLocal || _switching || _stopping || (!_ready && !_failed)) return;
        if (EpisodePanel.IsVisible) { HideSidePanel(this, new RoutedEventArgs()); return; }
        ShowSidePanel(true);
        PanelTitle.Text = "本地队列";
        if (FileCount > FilePageSize) EnableFileFinder(false);
        RenderFiles(FileIndex);
    }

    private void RenderFiles(int? position = null, int? offset = null)
    {
        _fileQueryRevision++;
        _typingFile = false;
        EpisodeScroller.IsEnabled = EpisodePager.IsEnabled = true;
        int revision = ++_filesRevision;
        var query = LocalFinder?.Query ?? "";
        _fileResults = FileFinder.Find(query, FileCount, i => _files[i].Path);
        int count = _fileResults.Length;
        int selected = position is int item ? Array.IndexOf(_fileResults, item) : -1;
        int wanted = selected >= 0 ? selected : offset ?? _filePage;
        _filePage = Math.Clamp(wanted, 0, Math.Max(0, count - 1)) / FilePageSize * FilePageSize;
        SeasonTitle.Text = $"当前文件   {FileIndex + 1} / {FileCount}";
        if (_failed) SeasonTitle.Text = $"播放中断   {FileIndex + 1} / {FileCount}";
        if (query.Length != 0) SeasonTitle.Text += $"   ·   找到 {count} 项";
        PanelTitle.Text = !_compactFiles ? "本地队列" :
            (_failed ? "播放中断" : "本地队列") + $"   {FileIndex + 1}/{FileCount}" +
            (query.Length == 0 ? "" : $"   ·   {count} 项");
        EpisodeHint.Visibility = count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (count == 0) EpisodeHint.Text = "没有匹配的视频，按 Esc 清空搜索";
        EpisodePager.Visibility = count > FilePageSize ? Visibility.Visible : Visibility.Collapsed;
        Earlier.IsEnabled = _filePage > 0;
        Later.IsEnabled = _filePage + FilePageSize < count;
        PageLabel.Text = $"{_filePage / FilePageSize + 1} / {(count + FilePageSize - 1) / FilePageSize}  ▾";
        EpisodeRows.Children.Clear();
        _currentCard = null;
        _fileCards.Clear();
        _nextEntry = null;
        EpisodeScroller.ScrollToTop();
        for (int rowIndex = _filePage; rowIndex < Math.Min(count, _filePage + FilePageSize); rowIndex++)
        {
            int i = _fileResults[rowIndex];
            var file = _files[i];
            bool current = file == _local;
            var title = Path.GetFileNameWithoutExtension(file.Path);
            var extension = Path.GetExtension(file.Path).TrimStart('.').ToUpperInvariant();
            if (title.Length == 0) title = Path.GetFileName(file.Path);
            var row = new DockPanel();
            var more = new Button
            {
                Style = (Style)FindResource("IconTool"), Content = "\uE712", Width = 34, FontSize = 14,
                ToolTip = "调整顺序或从队列移除", Foreground = (Brush)FindResource("Quiet")
            };
            DockPanel.SetDock(more, Dock.Right);
            row.Children.Add(more);
            var play = new Button
            {
                Tag = file.Path, ToolTip = file.Path,
                Padding = _compactFiles ? new Thickness(5, 4, 5, 4) : new Thickness(8, 8, 9, 8),
                Background = current ? (Brush)FindResource("Selected") : Brushes.Transparent,
                BorderBrush = current ? (Brush)FindResource("DrawerOutline") : Brushes.Transparent,
                HorizontalContentAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 2, 0, 2)
            };
            AutomationProperties.SetName(more, $"第 {i + 1} 项，调整顺序或移除");
            var card = new QueueFileCard(play, i + 1, title, query, extension, current, _compactFiles,
                file.Failed, file.Finished);
            play.Content = card;
            _fileCards.Add(file, card);
            card.Show(file.Position, file.Duration, false);
            if (current) _currentCard = card;
            if (current && selected >= 0) play.Loaded += (_, _) => play.BringIntoView();
            bool Valid() => revision == _filesRevision && !_stopping && !_switching && EpisodePanel.IsVisible;
            play.Click += (_, _) =>
            {
                if (!Valid()) return;
                if (!current) RequestFile(file);
                else if (_failed) TryAgain(RetryPlayback, new RoutedEventArgs());
                else HideSidePanel(this, new RoutedEventArgs());
            };
            void Options()
            {
                if (!Valid()) return;
                var menu = new ContextMenu();
                int index = _files.IndexOf(file);
                void Add(string text, bool enabled, Action run)
                {
                    var choice = new MenuItem { Header = text, IsEnabled = enabled };
                    choice.Click += (_, _) =>
                    {
                        if (!enabled || !Valid()) return;
                        run();
                        UpdateQueue();
                        if (_failed) ShowFailureFile();
                        RenderFiles(_files.IndexOf(file));
                    };
                    menu.Items.Add(choice);
                }
                void Move(int to)
                {
                    _files.RemoveAt(index);
                    _files.Insert(to, file);
                }
                Add("下一个播放", !current && index != FileIndex + 1, () => Move(FileIndex + (index < FileIndex ? 0 : 1)));
                Add("上移", index > 0, () => Move(index - 1));
                Add("下移", index + 1 < FileCount, () => Move(index + 1));
                menu.Items.Add(new Separator());
                Add("从队列移除", !current, () => _files.Remove(file));
                ShowMenu(more, menu, true);
            }
            more.Click += (_, _) => Options();
            play.MouseRightButtonUp += (_, e) => { e.Handled = true; Options(); };
            row.Children.Add(play);
            EpisodeRows.Children.Add(row);
        }
        // 当前项可能排在下一项之前，先建完本页全部卡片再同步连播标记。
        RefreshNextCard();
        if (_last != null) RefreshPlayingCard(_last, Engine?.Get("paused-for-cache") == "yes");
    }
}
