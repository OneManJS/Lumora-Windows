using System.Diagnostics;

namespace Lumora.Windows.Server;

/// <summary>绑定当前登录会话。仅在停止上报尚未完成或请求与写入交叠时，修正服务端返回的旧进度。</summary>
internal sealed class PlaybackPositions
{
    internal sealed record Stop(PlaybackTarget Target, long Ticks, bool Completed, long Time)
    {
        internal long Confirmed { get; set; } = long.MaxValue;

        internal WatchState Merge(WatchState? previous)
        {
            var state = previous ?? new WatchState(0, false, false);
            return state with { PlaybackPositionTicks = Ticks, Played = Completed || state.Played };
        }
    }

    private readonly List<Stop> _recent = [];
    private readonly object _gate = new();

    internal Stop Remember(PlaybackTarget target, Sample sample, bool completed)
    {
        var ticks = completed ? 0 : TimeSpan.FromSeconds(Math.Clamp(sample.Position, 0, 604800)).Ticks;
        var stop = new Stop(target, ticks, completed, Stopwatch.GetTimestamp());
        lock (_gate)
        {
            _recent.RemoveAll(s => s.Target.Item.Id == target.Item.Id);
            if (_recent.Count == 24) _recent.RemoveAt(0);
            _recent.Add(stop);
        }
        return stop;
    }

    internal void Discard(MediaItem item)
    {
        // 手动清除后，即使早先有未能上报的停止事件，也不能再复用旧断点。
        lock (_gate)
        {
            _recent.RemoveAll(s => s.Target.Item.Id == item.Id || s.Target.ItemId == item.Id ||
                s.Target.Item.MediaSources?.Any(v => v.ItemId == item.Id) == true ||
                item.MediaSources?.Any(v => v.ItemId == s.Target.ItemId) == true);
        }
    }

    internal void Confirm(Stop stop)
    {
        lock (_gate) stop.Confirmed = Stopwatch.GetTimestamp();
    }

    private static bool Active(Stop s, long since) =>
        s.Confirmed >= since && Stopwatch.GetElapsedTime(s.Time) < TimeSpan.FromMinutes(5);

    internal MediaItem Merge(MediaItem item, long since)
    {
        lock (_gate)
        {
            // 只有服务器明确列出的同组文件才共享进度。文件被替换或移出版本组后，旧位置不再覆盖详情。
            var stop = _recent.LastOrDefault(s => Active(s, since) && (item.MediaSources is { Length: > 0 } sources
                ? sources.Any(v => v.Identity(item.Id) == (s.Target.ItemId, s.Target.SourceId))
                : s.Target.Item.Id == item.Id || s.Target.ItemId == item.Id));
            if (stop == null) return item;
            return item with { UserData = stop.Merge(item.UserData) };
        }
    }

    internal MediaItem? PendingEpisode(string seriesId)
    {
        lock (_gate)
        {
            var now = Stopwatch.GetTimestamp();
            var last = _recent.LastOrDefault(s => s.Target.Item.SeriesId == seriesId &&
                s.Target.Item.Type == "Episode");
            return last is { Ticks: > 0 } && Active(last, now) ? last.Target.Item : null;
        }
    }

    internal string? LastEpisode(string? seriesId, string? seasonId)
    {
        if (string.IsNullOrEmpty(seriesId) || string.IsNullOrEmpty(seasonId)) return null;
        lock (_gate)
        {
            var last = _recent.LastOrDefault(s => s.Target.Item.SeriesId == seriesId &&
                s.Target.Item.SeasonId == seasonId);
            return last is { Ticks: > 0 } && Stopwatch.GetElapsedTime(last.Time) < TimeSpan.FromMinutes(5)
                ? last.Target.Item.Id : null;
        }
    }
}
