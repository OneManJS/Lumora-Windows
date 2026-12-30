using System.Net.Http;
using System.Text.Json.Serialization;

namespace Lumora.Windows.Server;

internal sealed record PlayedState(
    [property: JsonRequired] string ItemId,
    [property: JsonRequired] bool Played,
    [property: JsonRequired] long PlaybackPositionTicks,
    [property: JsonRequired] int PlayCount,
    [property: JsonRequired] bool IsFavorite)
{
    internal WatchState Watch => new(PlaybackPositionTicks, IsFavorite, Played, PlayCount);
}

internal sealed partial class LibraryClient
{
    // 不在列表遍历时读取。只有用户主动确认后才核对一项，避免重复标记增加播放计数。
    internal Task<PlayedState> ReadWatchAsync(string id, CancellationToken ct) =>
        WatchRequestAsync(id, HttpMethod.Get, ct);

    internal async Task<PlayedState> ChangeWatchAsync(MediaItem item, bool played, CancellationToken ct)
    {
        if (item.Type is not ("Movie" or "Episode" or "Video")) throw new LibraryException("请选择电影或单集。");
        var state = await WatchRequestAsync(item.Id, played ? HttpMethod.Post : HttpMethod.Delete, ct)
            .ConfigureAwait(false);
        if (state.Played != played || state.PlaybackPositionTicks != 0 || (state.PlayCount > 0) != played)
            throw new LibraryException("服务器未确认更改，请稍后刷新查看。");
        return state;
    }

    private async Task<PlayedState> WatchRequestAsync(string id, HttpMethod method, CancellationToken ct)
    {
        var state = await ReadAsync<PlayedState>(method, $"{UserPath}/PlayedItems/{Id(id)}", ct).ConfigureAwait(false);
        if (state.ItemId != id || state.PlaybackPositionTicks < 0 || state.PlayCount < 0)
            throw new LibraryException("服务器返回的观看状态与影片不符，请刷新后重试。");
        return state;
    }
}
