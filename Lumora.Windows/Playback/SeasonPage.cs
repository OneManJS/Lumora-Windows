using Lumora.Windows.Server;

namespace Lumora.Windows.Playback;

/// <summary>当前季或稍后看的有界页面。只有命中准确的条目 ID 后才能按相邻位置连播。</summary>
internal sealed record SeasonPage(View View, MediaItem[] Items, bool HasMore)
{
    private const int Size = LibraryClient.PageSize;
    internal bool IsLater => View.Shelf == Shelf.Later;

    internal bool Accepts(MediaItem choice, MediaItem item) =>
        item.Id == choice.Id && item.Type == choice.Type && InQueue(item);

    private bool InQueue(MediaItem item)
    {
        if (IsLater)
        {
            int index = IndexOf(item.Id);
            return index >= 0 && Items[index].Type == item.Type && LaterList.Supports(item);
        }
        return View.Shelf == Shelf.Episodes && item.Type == "Episode" &&
            (item.SeriesId == null || item.SeriesId == View.Id) &&
            (item.SeasonId == null || item.SeasonId == View.Season);
    }

    public int IndexOf(string id) => Array.FindIndex(Items, item => item.Id == id);

    public bool CanMove(string id, int delta, bool repeat = false)
    {
        var i = IndexOf(id);
        return i >= 0 && (delta == -1 ? i > 0 || View.Offset > 0 : delta == 1 &&
            (i + 1 < Items.Length || HasMore || repeat && (View.Offset > 0 || Items.Length > 1)));
    }

    public Task<SeasonPage> PageAsync(LibraryClient client, int delta, CancellationToken ct) =>
        ReadPageAsync(client, Math.Max(0, View.Offset + delta * Size), ct);

    private async Task<SeasonPage> ReadPageAsync(LibraryClient client, int offset, CancellationToken ct)
    {
        if (IsLater) throw new LibraryException("稍后看没有其他页。");
        var view = View with { Offset = offset };
        var result = await client.BrowseAsync(view, ct);
        if (result.Items.Length == 0) throw new LibraryException("本季列表已变动，请返回剧集页刷新。");
        return new SeasonPage(view, result.Items.Take(Size).ToArray(), result.Items.Length > Size);
    }

    public async Task<(SeasonPage Page, MediaItem Item)> MoveAsync(
        LibraryClient client, string id, int delta, CancellationToken ct, bool repeat = false)
    {
        if (!CanMove(id, delta, repeat)) throw new LibraryException("没有相邻的单集。");
        int i = IndexOf(id) + delta;
        if (i >= 0 && i < Items.Length) return (this, Items[i]);
        if (repeat && delta == 1 && !HasMore)
        {
            // 本季跨页时只取第一页。稍后看的顺序始终取自开始播放时的有界清单。
            var first = View.Offset == 0 ? this : await ReadPageAsync(client, 0, ct);
            if (first.Items[0].Id == id || !first.InQueue(first.Items[0]))
                throw new LibraryException("列表已变化，请重新选择。");
            return (first, first.Items[0]);
        }
        var page = await PageAsync(client, delta, ct);
        return (page, delta < 0 ? page.Items[^1] : page.Items[0]);
    }

    public static async Task<SeasonPage?> LocateAsync(LibraryClient client, MediaItem item, CancellationToken ct)
    {
        if (item.Type != "Episode" || string.IsNullOrEmpty(item.SeasonId) || string.IsNullOrEmpty(item.SeriesId))
            return null;
        // 从首页续播时先按集号估页。缺集、特别篇或合并版本可能导致偏移，按集号二分后仍须校验 ID。
        var view = new View(Shelf.Episodes, item.SeriesName ?? item.Name, item.SeriesId, item.SeasonId);
        int number = Math.Clamp(item.IndexNumber ?? 1, 1, 100_000);
        int lower = 0, upper = int.MaxValue, page = (number - 1) / Size;
        SeasonPage? fallback = null;
        for (int attempt = 0; attempt < 8 && lower <= upper; attempt++)
        {
            var current = view with { Offset = page * Size };
            var result = await client.BrowseAsync(current, ct);
            var rows = result.Items.Take(Size).ToArray();
            if (rows.Length > 0)
            {
                fallback = new SeasonPage(current, rows, result.Items.Length > Size);
                if (fallback.IndexOf(item.Id) >= 0) return fallback;
            }
            if (result.TotalRecordCount is int total && total > 0) upper = Math.Min(upper, (total - 1) / Size);
            if (rows.Length == 0 || rows[0].IndexNumber > number) upper = Math.Min(upper, page - 1);
            else if (rows[^1].IndexNumber < number && result.Items.Length > Size) lower = page + 1;
            else break;
            if (upper == int.MaxValue) upper = lower;
            page = lower + (upper - lower) / 2;
        }
        // 未命中时只允许手动查看和选择，不能凭集号猜测下一集。
        return fallback;
    }
}
