using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Lumora.Windows.Server;

namespace Lumora.Windows;

public partial class MainWindow
{
    private readonly DispatcherTimer _resumeUndoTimer = new() { Interval = TimeSpan.FromSeconds(10) };
    private LibraryClient? _resumeWrite;
    private (LibraryClient Client, string Id)? _hiddenResume;

    private async void RestartResumeCard(PosterCard card)
    {
        if (_view.Shelf != Shelf.Resume || !card.IsVisible || !card.IsEnabled || !Cards.Children.Contains(card) ||
            card.Item.ResumeTicks <= 0 || SubPage.Content != null || _catalogBusy || _page is not { IsCancellationRequested: false }) return;
        await SelectAsync(card.Item, card, direct: true, restart: true);
    }

    private void BindResumeMenu(Button button, MediaItem item, CancellationToken ct)
    {
        var menu = new ContextMenu();
        void Add(string text, Func<Task> action)
        {
            var entry = new MenuItem { Header = text };
            entry.Click += async (_, _) => { if (!ct.IsCancellationRequested && button.IsVisible) await action(); };
            menu.Items.Add(entry);
        }
        Add(item.ResumeTicks > 0 ? "继续播放" : "播放", () => SelectAsync(item, direct: true));
        if (item.ResumeTicks > 0) Add("从头播放", () => SelectAsync(item, direct: true, restart: true));
        Add("查看详情", () => SelectAsync(item));
        AddWatchActions(menu, button, item, ct);
        AddHideResume(menu, button, item, ct);
        menu.Opened += (_, _) => _cardMenu = menu;
        menu.Closed += (_, _) => { if (_cardMenu == menu) _cardMenu = null; };
        button.ContextMenu = menu;
    }

    private void AddHideResume(ContextMenu menu, Button origin, MediaItem item, CancellationToken ct)
    {
        var hide = new MenuItem { Header = "从继续观看中隐藏" };
        menu.Items.Add(new Separator());
        menu.Items.Add(hide);
        menu.Opened += (_, _) =>
        {
            hide.IsEnabled = _resumeWrite == null && !PlayingResume(item.Id);
            hide.ToolTip = PlayingResume(item.Id) ? "请先结束当前播放" : "保留进度、已看与收藏状态";
        };
        hide.Click += async (_, _) =>
        {
            if (ct.IsCancellationRequested || !origin.IsVisible || Client is not { } client) return;
            var label = item.Type == "Episode" && item.SeriesName != null
                ? $"{item.SeriesName}　S{item.ParentIndexNumber:00} E{item.IndexNumber:00}　{item.Name}" : item.Name;
            await ChangeResumeAsync(client, item.Id, label);
        };
    }

    private bool PlayingResume(string id) => ActivePlayer?.Target is { } target && (target.Item.Id == id || target.ItemId == id);

    private void ClearResumeUndo()
    {
        _resumeUndoTimer.Stop();
        _hiddenResume = null;
        ResumeNotice.Visibility = Visibility.Collapsed;
        ResumeMessage.Text = "";
    }

    private async void RestoreResume(object sender, RoutedEventArgs e)
    {
        if (_hiddenResume is { } undo) await ChangeResumeAsync(undo.Client, undo.Id, null);
    }

    private async Task ChangeResumeAsync(LibraryClient client, string id, string? hideTitle)
    {
        if (client != Client || _resumeWrite != null || _page == null || _quitting) return;
        bool hide = hideTitle != null;
        _resumeWrite = client;
        _resumeUndoTimer.Stop();
        UndoResume.IsEnabled = false;
        try
        {
            // 先等刚结束的播放保存，防止较晚到达的停止事件又把项目放回列表。
            if (hide)
            {
                await Task.WhenAll(_players.Where(p => p.IsStopping).Select(p => p.Finished));
                if (client != Client || _page == null || _quitting) return;
                if (PlayingResume(id)) { ShowNotice("请先结束当前播放"); return; }
            }
            await client.SetResumeHiddenAsync(id, hide, _lifetime.Token);
            if (client != Client || _page == null || _quitting) return;
            ClearResumeUndo();
            if (hide)
            {
                _hiddenResume = (client, id);
                ResumeMessage.Text = hideTitle;
                ResumeNotice.Visibility = Visibility.Visible;
            }
            // 按服务端给出的顺序补位，避免隐藏最后一张卡片后显示旧集或空白页。
            if (_view == Home) await ResumeAsync(client, _page.Token);
            else if (_view.Shelf == Shelf.Resume)
            {
                if (SubPage.Content != null) { _libraryChanged = true; return; }
                var view = hide && _view.Offset > 0 && Cards.Children.Count == 1 && !Next.IsEnabled
                    ? _view with { Offset = Math.Max(0, _view.Offset - LibraryClient.PageSize) } : _view;
                await NavigateAsync(view, false, ListScroll.VerticalOffset, 0, _visiblePages);
            }
        }
        catch (Exception ex)
        {
            if (client == Client && _page != null && !_quitting) ShowError(ex);
        }
        finally
        {
            if (client == _resumeWrite)
            {
                _resumeWrite = null;
                UndoResume.IsEnabled = true;
                if (_hiddenResume != null) _resumeUndoTimer.Start();
            }
        }
    }
}
