using System.Runtime.InteropServices;

namespace Lumora.Windows.Playback;

internal sealed partial class MpvEngine
{
    private const ulong CacheRequest = 12;
    private bool _cacheRequested;
    internal CacheSample? Cache { get; private set; }
    internal sealed record CacheSample(long? ForwardBytes, long? TotalBytes, double? RewindSeconds);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    private static extern int mpv_get_property_async(nint ctx, ulong request, string key, int format);

    // 完整缓存状态含多个定位区间。供播放信息和 TS 恢复硬解前异步采样，不在 UI 循环同步轮询。
    internal void RequestCache()
    {
        if (_cacheRequested || _handle == 0) return;
        _cacheRequested = mpv_get_property_async(_handle, CacheRequest, "demuxer-cache-state", NodeFormat) >= 0;
    }

    private void ReadCache(NativeEvent evt)
    {
        _cacheRequested = false;
        Cache = null;
        if (evt.Data == 0 || evt.Error < 0) return;
        var property = Marshal.PtrToStructure<PropertyChange>(evt.Data);
        if (property.Format != NodeFormat || property.Data == 0) return;
        var root = Marshal.PtrToStructure<Node>(property.Data);
        if (root.Format != MapFormat || root.Pointer == 0) return;
        var map = Marshal.PtrToStructure<NodeList>(root.Pointer);
        if (map.Keys == 0 || map.Values == 0) return;
        long? forward = null, total = null;
        double? rewind = null;
        for (int i = 0; i < Math.Min(128, map.Count); i++)
        {
            var value = map.Entry(i);
            switch (Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(map.Keys, i * IntPtr.Size)))
            {
                case "fw-bytes" when value.Format == 4 && value.Integer >= 0: forward = value.Integer; break;
                case "total-bytes" when value.Format == 4 && value.Integer >= 0: total = value.Integer; break;
                case "seekable-ranges" when value.Format == ArrayFormat:
                    var position = Number("time-pos", -1);
                    foreach (var row in ReadRows(value))
                    {
                        if (double.TryParse(row.GetValueOrDefault("start"), Invariant, out var start) &&
                            double.TryParse(row.GetValueOrDefault("end"), Invariant, out var end) &&
                            double.IsFinite(start) && double.IsFinite(end) && position >= Math.Max(0, start) && position <= end)
                            rewind = Math.Max(rewind ?? 0, position - Math.Max(0, start));
                    }
                    break;
            }
        }
        Cache = new CacheSample(forward, total, rewind);
    }
}
