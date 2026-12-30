using Lumora.Windows.Server;

namespace Lumora.Windows.Playback;

/// <summary>按账号会话保留最近 64 部作品的手选偏好。所有访问均由 WPF 线程发起。</summary>
internal sealed partial class TrackMemory
{
    private const int Capacity = 64;
    internal bool Changed { get; set; }
    internal sealed record Choices(TrackHint? Audio = null, TrackHint? Main = null, TrackHint? Secondary = null);
    private readonly Dictionary<(string Type, string Id), (Choices Value, long Time)> _recent = [];
    private long _sequence;

    internal static (string Type, string Id) Key(MediaItem item) =>
        item.Type == "Episode" && !string.IsNullOrWhiteSpace(item.SeriesId)
            ? ("Series", item.SeriesId) : (item.Type, item.Id);

    internal Choices? Recall(MediaItem item)
    {
        var key = Key(item);
        if (!_recent.TryGetValue(key, out var saved)) return null;
        _recent[key] = (saved.Value, ++_sequence);
        return saved.Value;
    }

    internal void Remember(MediaItem item, Func<Choices, Choices> update)
    {
        var key = Key(item);
        if (!_recent.ContainsKey(key) && _recent.Count >= Capacity)
            _recent.Remove(_recent.MinBy(entry => entry.Value.Time).Key);
        _recent[key] = (update(Recall(item) ?? new Choices()), ++_sequence);
        Changed = true;
    }
}

internal partial class PlayerView
{
    internal TrackMemory? Memory { private get; set; }
    private (string Type, string Id)? _lastWork;
    private ViewerSettings? _defaults;
    private bool _explicitOff;

    private PlaybackTuning? RecallTracks(MediaItem item, PlaybackTuning? tuning)
    {
        var key = TrackMemory.Key(item);
        if (_defaults == null || _lastWork == key) return tuning;
        _lastWork = key;
        var saved = _defaults.RememberTracks ? Memory?.Recall(item) : null;
        _audioChoice = saved?.Audio ?? new(_defaults.AudioLanguage);
        _mainChoice = saved?.Main ?? new(_defaults.SubtitleLanguage);
        _secondChoice = saved?.Secondary ?? new(_defaults.SecondaryLanguage);
        _subtitlesOff = _explicitOff || _initialSubtitle == null && _mainChoice.Language == "off";
        if (_explicitOff)
        {
            _secondChoice = new("off");
            RememberTracks(previous => previous with { Main = new("off"), Secondary = _secondChoice });
        }
        _explicitOff = false;
        return tuning == null ? null : tuning with
        {
            AudioLanguage = _audioLanguage, SubtitleLanguage = _subtitleLanguage, SubtitlesOff = _subtitlesOff
        };
    }

    private void RememberTracks(Func<TrackMemory.Choices, TrackMemory.Choices> update)
    {
        if (Memory != null && _target != null && _defaults?.RememberTracks == true)
            Memory.Remember(_target.Item, update);
    }

    private void RememberCaption(Caption caption, bool secondary)
    {
        bool local = caption.Remote == null && caption.Track?.ExternalFile != null;
        var choice = local ? new TrackHint(caption.Hint.Language) : caption.Hint;
        if (secondary) _secondChoice = choice;
        else _mainChoice = choice;
        // 本地文件只授权给当前影片，不把文件名、路径或内容写入其他播放的记录。
        if (local) return;
        RememberTracks(saved => secondary ? saved with { Secondary = choice } : saved with { Main = choice });
    }
}
