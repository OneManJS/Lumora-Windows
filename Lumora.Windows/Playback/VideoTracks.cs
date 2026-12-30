using Lumora.Windows.Server;

namespace Lumora.Windows.Playback;

internal sealed record VideoAngle(int Id, int? Index, string Name, string? Codec, int Width, int Height,
    bool Selected, bool Default)
{
    internal string Label
    {
        get
        {
            string format = Codec == null ? "" : "  ·  " + SignalOverview.CodecName(Codec);
            if (Width > 0 && Height > 0) format += $"  {Width} × {Height}";
            return (Name.Length == 0 ? $"视频轨 {Id}" : $"{Id}　{Name}") + format;
        }
    }
}

internal sealed partial class MpvEngine
{
    private int _anglesRevision = -1;
    private VideoAngle[] _angles = [];
    internal long SeekSerial { get; private set; }
    internal long RestartedSeek { get; private set; }

    internal static VideoAngle? ReadAngle(Dictionary<string, string> row)
    {
        string? Value(string key) => row.GetValueOrDefault(key);
        // 音乐封面、缩略图、附属增强层与挂入的外部封面都不能作为独立画面。
        if (Value("type") != "video" || Value("albumart") == "yes" || Value("image") == "yes" ||
            Value("external") == "yes" || Value("dependent") == "yes" || Field(row, "id") is not int id || id < 1)
            return null;
        var title = (Value("title") ?? "").Replace('\n', ' ').Replace('\r', ' ').Trim();
        if (title.Length > 42) title = title[..(char.IsHighSurrogate(title[41]) ? 41 : 42)] + "…";
        return new VideoAngle(id, Field(row, "ff-index"), title, Value("codec"),
            Field(row, "demux-w") ?? 0, Field(row, "demux-h") ?? 0, Value("selected") == "yes", Value("default") == "yes");
    }

    // 轨道列表只在内核发来新快照时解析。切换必须同时收到选中标志和 vid，不能用顺序猜选中的画面。
    internal IReadOnlyList<VideoAngle> VideoAngles
    {
        get
        {
            if (_anglesRevision == TrackRevision) return _angles;
            _angles = TrackData.Select(ReadAngle).OfType<VideoAngle>().ToArray();
            _anglesRevision = TrackRevision;
            return _angles;
        }
    }

    internal VideoAngle? CurrentAngle => VideoAngles.FirstOrDefault(t => t.Selected);

    internal MediaTrack? VideoMetadata(PlaybackTarget? target)
    {
        if (target == null) return null;
        int? source = Field(VideoTrack, "ff-index");
        var match = target.Streams.FirstOrDefault(t => t.Type == "Video" && t.Index == source);
        // 只给单视频轨、服务端也只标了一条的文件容忍索引缺失。多机位不能沿用首轨的 HDR 或杜比标记。
        if (match != null || VideoAngles.Count > 1) return match;
        var candidates = target.Streams.Where(t => t.Type == "Video").Take(2).ToArray();
        return candidates.Length == 1 ? candidates[0] : null;
    }
}
