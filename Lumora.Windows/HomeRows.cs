using System.Windows;
using Lumora.Windows.Server;

namespace Lumora.Windows;

public partial class MainWindow
{
    private PosterShelf? _savedRow;
    private int _savedRevision;
    private int _resumeRevision;

    private void ResizeRows(double width)
    {
        if (_view != Home) return;
        if (ResumeRow.Children.Count > 0)
        {
            // 与海报行左右对齐。列宽只取决于可用空间，少量记录不拉伸成整行横幅。
            int slots = width < 850 ? 2 : width < 1150 ? 3 : 4;
            const double gap = 14, maxWidth = 408;
            double stride = Math.Min(maxWidth + gap, Math.Floor((width - 12 + gap) / slots));
            ResumeRow.Columns = Math.Min(slots, ResumeRow.Children.Count);
            Resuming.Width = stride * ResumeRow.Columns - gap;
            ResumeRow.Height = Math.Round((stride - gap) * 9 / 16);
            for (int i = 0; i < ResumeRow.Children.Count; i++)
                ResumeRow.Children[i].Visibility = i < slots ? Visibility.Visible : Visibility.Collapsed;
        }
        ResizeChannels(width);
        if (_savedRow == null) return;
        int columns = Math.Max(3, (int)Math.Round(width / _viewer.PosterWidth));
        _savedRow.Fit(width, columns);
    }

    private async Task SavedAsync(LibraryClient client, CancellationToken ct)
    {
        int revision = ++_savedRevision;
        try
        {
            var page = await client.BrowseAsync(new View(Shelf.Favorites, "我的收藏"), ct, 10);
            if (ct.IsCancellationRequested || revision != _savedRevision) return;
            ExtraRows.Children.Clear();
            _savedRow = null;
            if (page.Items.Length == 0) { _shelfStarts.Remove(Shelf.Favorites); return; }
            _savedRow = CreateShelf("我的收藏", _browse.Apply(new View(Shelf.Favorites, "我的收藏")));
            ExtraRows.Children.Add(_savedRow.Heading);
            ExtraRows.Children.Add(_savedRow);
            foreach (var item in page.Items) _savedRow.Children.Add(CreateCard(item));
            ResizeCards();
            await LoadPostersAsync(client, _savedRow.Children.OfType<PosterCard>().Where(c => c.Item.ImageTag != null).ToArray(), ct);
        }
        catch (Exception ex)
        {
            if (!ct.IsCancellationRequested && revision == _savedRevision) ShowError(ex);
        }
    }

    private async Task ResumeAsync(LibraryClient client, CancellationToken ct)
    {
        int revision = ++_resumeRevision;
        long play = _playRevision, watch = _watchRevision;
        try
        {
            var page = await client.BrowseAsync(new View(Shelf.Resume, "继续观看"), ct, 4);
            if (ct.IsCancellationRequested || revision != _resumeRevision) return;
            ResumeRow.Children.Clear();
            if (page.Items.Length == 0) { Resuming.Visibility = Visibility.Collapsed; return; }
            foreach (var item in page.Items.Take(4))
            {
                if (play == _playRevision && watch == _watchRevision) SyncHomeProgress(item);
                var button = new HomeResumeCard(item);
                button.Click += async (_, _) => await SelectAsync(item, direct: true);
                BindResumeMenu(button, item, ct);
                ResumeRow.Children.Add(button);
                _ = button.LoadArtAsync(client, ct);
            }
            Resuming.Visibility = Visibility.Visible;
            ResizeCards();
        }
        catch (Exception ex) { if (!ct.IsCancellationRequested) ShowError(ex); }
    }
}
