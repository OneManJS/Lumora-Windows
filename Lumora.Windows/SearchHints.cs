using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Lumora.Windows.Server;

namespace Lumora.Windows;

public partial class MainWindow
{
    private CancellationTokenSource? _hintsRequest;
    private int _hintIndex = -1, _hintRevision;

    private void CloseHints()
    {
        _hintRevision++;
        _hintsRequest?.Cancel();
        _hintsRequest = null;
        _hintIndex = -1;
        SearchPanel.Visibility = Visibility.Collapsed;
        HintKinds.Children.Clear();
        HintMoreLabel.Text = "";
        Hints.Children.Clear();
    }

    private void SearchChanged(object sender, TextChangedEventArgs e) => RequestHints();

    private void RefreshSearchAction() =>
        SearchAction.Content = SearchBox.Text.Length > 0 ? "清空" : SubPage.Content is SettingsPane ? "搜片" : "Ctrl F";

    private async void RequestHints()
    {
        CloseHints();
        var term = SearchBox.Text.Trim();
        RefreshSearchAction();
        if (term.Length < 2 || Client is not { } client || _page == null) return;
        int revision = _hintRevision;
        var query = SearchView(term);
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_page.Token);
        _hintsRequest = request;
        var ct = request.Token;
        try
        {
            // 等输入停顿后仅取前五条，旧词的响应不能覆盖当前搜索。
            await Task.Delay(240, ct);
            ShowHintKinds(revision, term);
            HintLabel.Text = "正在查找…";
            SearchPanel.Visibility = Visibility.Visible;
            var result = await client.BrowseAsync(query, ct, 5);
            if (ct.IsCancellationRequested) return;
            var items = result.Items.Take(5).ToArray();
            HintLabel.Text = items.Length == 0 ? "没有匹配的影片，试试其他类型或换个关键词" :
                "↑ ↓ 选择      Enter 详情      Ctrl + Enter 直接播放";
            var images = new List<Task>();
            foreach (var item in items)
            {
                var (entry, cover) = MakeHint(item, revision);
                Hints.Children.Add(entry);
                if (item.ImageTag != null) images.Add(LoadHintImageAsync(cover, item));
            }
            await Task.WhenAll(images);
        }
        catch (Exception) when (ct.IsCancellationRequested) { }
        catch (Exception) { HintLabel.Text = "暂时无法预览，可按回车重试"; }
        finally { if (_hintsRequest == request) _hintsRequest = null; }

        async Task LoadHintImageAsync(Image image, MediaItem item)
        {
            var poster = await PosterCard.LoadImageAsync(client, item, ct);
            if (!ct.IsCancellationRequested && poster != null) image.Source = poster;
        }
    }

    private async Task OpenHintAsync(MediaItem item, bool play = false)
    {
        CloseHints();
        SearchBox.Clear();
        CancelSelection();
        await SelectAsync(item, direct: play);
    }

    private void SearchActionClick(object sender, RoutedEventArgs e)
    {
        if (SearchBox.Text.Length > 0)
        {
            SearchBox.Clear();
            if (_view.Shelf == Shelf.Search) Search(sender, e);
        }
        SearchBox.Focus();
    }

    private async void Search(object sender, RoutedEventArgs e)
    {
        var term = SearchBox.Text.Trim();
        if (term == "" && _view.Shelf != Shelf.Search) { SearchBox.Focus(); return; }
        await NavigateAsync(term == "" ? Home : SearchView(term));
    }

    private async void SearchKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.System && e.SystemKey == Key.Down)
        {
            e.Handled = true;
            if (!e.IsRepeat) ChooseScope(sender, e);
            return;
        }
        if (e.Key == Key.Tab) { CloseHints(); return; }
        int count = Hints.Children.Count;
        if (count > 0 && e.Key is Key.Up or Key.Down)
        {
            e.Handled = true;
            _hintIndex = _hintIndex == -1 && e.Key == Key.Up ? count - 1 :
                (_hintIndex + (e.Key == Key.Down ? 1 : -1) + count) % count;
            for (int i = 0; i < count; i++)
            {
                var row = (Button)Hints.Children[i];
                row.Background = i == _hintIndex ? (Brush)FindResource("Selected") : Brushes.Transparent;
                row.BorderBrush = i == _hintIndex ? (Brush)FindResource("Accent") : Brushes.Transparent;
            }
            ((Button)Hints.Children[_hintIndex]).BringIntoView();
        }
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        if (e.IsRepeat) return;
        bool play = Keyboard.Modifiers == ModifierKeys.Control;
        int index = play && _hintIndex == -1 ? 0 : _hintIndex;
        if (index >= 0 && index < count && Hints.Children[index] is Button { Tag: MediaItem item })
            await OpenHintAsync(item, play);
        else Search(sender, e);
    }
}
