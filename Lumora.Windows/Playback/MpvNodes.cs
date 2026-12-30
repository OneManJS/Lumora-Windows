using System.Runtime.InteropServices;

namespace Lumora.Windows.Playback;

internal sealed partial class MpvEngine
{
    // 项目固定 win-x64，mpv_node 的前 8 字节为联合体，随后是 mpv_format。
    [StructLayout(LayoutKind.Explicit, Size = 16)]
    private struct Node
    {
        [FieldOffset(0)] public nint Pointer;
        [FieldOffset(0)] public long Integer;
        [FieldOffset(0)] public int Flag;
        [FieldOffset(0)] public double Number;
        [FieldOffset(8)] public int Format;

        public string? Text => Format switch
        {
            1 when Pointer != 0 => Marshal.PtrToStringUTF8(Pointer),
            3 => Flag == 0 ? "no" : "yes",
            4 => Integer.ToString(Invariant),
            5 => Number.ToString(Invariant),
            _ => null
        };
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NodeList
    {
        public int Count;
        public nint Values;
        public nint Keys;
        public Node Entry(int index) => Marshal.PtrToStructure<Node>(Values + index * 16);
    }

    private const int NodeFormat = 6, ArrayFormat = 7, MapFormat = 8;
    private const ulong TrackRequest = 10, ChapterRequest = 11, InitialTracks = 13;
    private List<Dictionary<string, string>>? _tracks, _chapters;
    internal int TrackRevision { get; private set; }

    private void ObserveLists()
    {
        mpv_observe_property(_handle, TrackRequest, "track-list", NodeFormat);
        mpv_observe_property(_handle, ChapterRequest, "chapter-list", NodeFormat);
    }

    private void UpdateList(NativeEvent evt)
    {
        if (evt.Data == 0) return;
        var change = Marshal.PtrToStructure<PropertyChange>(evt.Data);
        var rows = change.Format == NodeFormat && change.Data != 0 ?
            ReadRows(Marshal.PtrToStructure<Node>(change.Data)) : null;
        if (evt.Request == ChapterRequest) _chapters = rows;
        else if (evt.Request != InitialTracks || rows is { Count: > 0 }) { _tracks = rows; TrackRevision++; }
    }

    private static List<Dictionary<string, string>> ReadRows(Node root)
    {
        List<Dictionary<string, string>> rows = [];
        if (root.Format != ArrayFormat || root.Pointer == 0) return rows;
        var list = Marshal.PtrToStructure<NodeList>(root.Pointer);
        if (list.Values == 0) return rows;
        for (int i = 0; i < Math.Min(512, list.Count); i++)
        {
            var node = list.Entry(i);
            if (node.Format != MapFormat || node.Pointer == 0) continue;
            var map = Marshal.PtrToStructure<NodeList>(node.Pointer);
            if (map.Keys == 0 || map.Values == 0) continue;
            Dictionary<string, string> row = new(StringComparer.Ordinal);
            for (int j = 0; j < Math.Min(128, map.Count); j++)
            {
                var key = Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(map.Keys, j * IntPtr.Size));
                if (key != null && map.Entry(j).Text is { } value) row[key] = value;
            }
            rows.Add(row);
        }
        return rows;
    }

    // FILE_LOADED 前的订阅可能只有视频轨，后续才加入同名字幕。文件加载完毕后再异步取一次完整列表。
    // 请求失败时沿用订阅数据。选轨只做一次，之后的更新不能覆盖用户的手选。
    private bool _waitingForTracks;
    internal bool ReadingTracks { get; private set; }

    private void ReadInitialTracks()
    {
        _waitingForTracks = true;
        ReadingTracks = mpv_get_property_async(_handle, InitialTracks, "track-list", NodeFormat) >= 0;
    }

    private bool HaveInitialTracks()
    {
        if (ReadingTracks || !_waitingForTracks || _tracks is not { Count: > 0 }) return false;
        _waitingForTracks = false;
        return true;
    }

    internal IEnumerable<(double Position, string Title)> Chapters()
    {
        foreach (var row in _chapters ?? [])
            if (double.TryParse(row.GetValueOrDefault("time"), System.Globalization.NumberStyles.Float,
                Invariant, out var position) && position is >= 0 and < 1e10)
                yield return (position, row.GetValueOrDefault("title") ?? "");
    }

    internal IReadOnlyList<Dictionary<string, string>> TrackData => _tracks ?? [];
    internal Dictionary<string, string>? VideoTrack =>
        _tracks?.FirstOrDefault(t => t.GetValueOrDefault("type") == "video" && t.GetValueOrDefault("selected") == "yes");

    internal static int? Field(IReadOnlyDictionary<string, string>? track, string key) =>
        int.TryParse(track?.GetValueOrDefault(key), out var n) ? n : null;

    public List<Track> Tracks(string type)
    {
        var result = new List<Track>();
        var selection = type switch { "audio" => Get("aid"), "sub" => Get("sid"), _ => null };
        var secondary = type == "sub" ? Get("secondary-sid") : null;
        foreach (var row in TrackData)
        {
            string? Get(string name) => row.GetValueOrDefault(name);
            if (Get("type") != type || Get("id") is not { } id) continue;
            bool external = Get("external") == "yes";
            var lang = Get("lang");
            var normalized = LanguagePreference.Normalize(lang, Get("title"));
            var label = normalized == null ? null : LanguagePreference.Label(normalized);
            var codec = type == "audio" ? SignalLabels.Audio(Get("codec"), Get("title")) :
                Get("codec")?.ToUpperInvariant();
            string?[] parts = [label, Get("title"), codec, type == "audio" ? Get("demux-channels") : null];
            string text = string.Join(" · ", parts.Where(part => !string.IsNullOrWhiteSpace(part)).Distinct());
            var index = Field(row, "ff-index");
            bool second = secondary == id;
            var selected = int.TryParse(selection, out _) ? selection == id :
                !second && selection != "no" && Get("selected") == "yes" && Get("main-selection") != "1";
            result.Add(new Track(id, $"{id}　{text}", selected,
                !external && index >= 0 ? index : null, external ? Get("external-filename") : null, lang,
                Get("title"), Get("default") == "yes", Get("forced") == "yes", Get("commentary") == "yes", second));
        }
        return result;
    }
}
