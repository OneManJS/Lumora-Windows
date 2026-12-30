using System.Windows;
using System.Windows.Controls;
using Lumora.Windows.Playback;
using Lumora.Windows.Server;

namespace Lumora.Windows;

internal partial class WatchPrompt : UserControl
{
    internal MediaItem Item { get; }
    internal bool MarkPlayed { get; }
    internal WatchState Snapshot { get; private set; }
    internal bool Busy => !Dismiss.IsEnabled;

    internal WatchPrompt(MediaItem item, bool played)
    {
        InitializeComponent();
        Item = item;
        MarkPlayed = played;
        Snapshot = item.UserData ?? new WatchState(0, false, false);
        Movie.Text = item.Type == "Episode" && !string.IsNullOrWhiteSpace(item.SeriesName) ?
            $"{item.SeriesName}   S{item.ParentIndexNumber:00} E{item.IndexNumber:00}   {item.Name}" : item.Name;
        Movie.ToolTip = Movie.Text;
        Glyph.Text = played ? "\uE73E" : "\uE72C";
        Describe(Snapshot);
    }

    private void Describe(WatchState state)
    {
        bool clearing = !MarkPlayed && !state.Played;
        string label = MarkPlayed ? "标为已看" : clearing ? "清空进度" : "标为未看";
        Title.Text = MarkPlayed ? "标为已看？" : clearing ? "清空观看进度？" : "标为未看？";
        Confirm.Content = label;
        var time = state.Played ? "已看完" : "未看";
        if (state.PlaybackPositionTicks > 0)
        {
            var seconds = TimeSpan.FromTicks(state.PlaybackPositionTicks).TotalSeconds;
            time = "看到 " + (state.PlaybackPositionTicks % TimeSpan.TicksPerSecond == 0
                ? PlayerView.Clock(seconds) : PlayerView.PreciseClock(seconds));
        }
        // 同组版本共享已看标记，播放次数来自当前条目。
        var count = state.PlayCount > 0 ? $"   ·   本条目播放 {state.PlayCount} 次" : "";
        Progress.Text = $"{time}{count}   ·   {(state.IsFavorite ? "已收藏" : "未收藏")}";
        Impact.Text = MarkPlayed
            ? "会清除续播位置，播放次数加一。同组版本将共享已看状态，收藏保留。"
            : "会清空当前条目及同组可见版本的续播位置和播放次数，并从继续观看中移除。收藏和实际观看历史保留。";
    }

    internal void Update(WatchState? changed, string message, bool busy)
    {
        if (changed != null) Describe(Snapshot = changed);
        Hint.Text = message;
        Hint.Visibility = Visibility.Visible;
        Dismiss.IsEnabled = Confirm.IsEnabled = !busy;
    }
}
