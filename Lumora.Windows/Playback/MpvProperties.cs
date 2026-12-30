using System.Runtime.InteropServices;

namespace Lumora.Windows.Playback;

internal sealed partial class MpvEngine
{
    private const int StringFormat = 1;
    private const ulong ObservationBase = 100;
    private static readonly string[] Observed =
    [
        "time-pos", "duration", "pause", "mute", "seekable", "seeking", "speed", "aid", "sid", "eof-reached",
        "secondary-sid", "secondary-sub-delay", "secondary-sub-pos",
        "paused-for-cache", "sub-delay", "hwdec-current", "width", "height", "video-format", "demuxer-cache-duration",
        "audio-codec-name", "video-params/primaries", "video-params/gamma", "current-vo", "audio-out-params/format",
        "current-ao", "audio-params/samplerate", "audio-params/hr-channels", "audio-params/channel-count",
        "video-params/hw-pixelformat", "video-params/pixelformat", "container-fps", "audio-out-params/hr-channels",
        "decoder-frame-drop-count", "frame-drop-count", "audio-params/format", "avsync", "vo-configured",
        "audio-out-params/samplerate", "video-target-params/gamma", "video-target-params/primaries",
        "video-params/colormatrix", "audio-out-params/channel-count", "audio-device", "audio-device-name",
        "panscan", "audio-delay", "sub-scale", "volume", "sub-pos", "cache-buffering-state", "cache-speed",
        "demuxer-cache-idle", "cache-secs", "demuxer-max-bytes", "demuxer-max-back-bytes", "cache-pause-wait",
        "video-rotate", "video-zoom", "brightness", "contrast", "saturation", "gamma",
        "estimated-vf-fps", "current-tracks/video/decoder-desc", "vid", "file-format",
        "video-params/max-cll", "video-params/max-fall", "video-target-params/max-luma", "tone-mapping",
        "video-bitrate", "audio-bitrate"
    ];
    private readonly Dictionary<string, string?> _properties = new(StringComparer.Ordinal);
    internal int PictureRevision { get; private set; }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyChange
    {
        public nint Name;
        public int Format;
        public nint Data;
    }

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    private static extern int mpv_observe_property(nint ctx, ulong request, string property, int format);

    private void Observe()
    {
        // 界面只消费已到达的变更，不在每帧跨线程向解码器同步查询几十次。
        for (int i = 0; i < Observed.Length; i++)
            if (mpv_observe_property(_handle, ObservationBase + (ulong)i, Observed[i], StringFormat) >= 0)
                _properties[Observed[i]] = null;
    }

    private void OnProperty(NativeEvent evt)
    {
        if (evt.Request < ObservationBase || evt.Request >= ObservationBase + (ulong)Observed.Length || evt.Data == 0)
            return;
        var update = Marshal.PtrToStructure<PropertyChange>(evt.Data);
        // MPV_FORMAT_STRING 的 data 指向 char*，下一个事件到来时原内存即失效。
        string? value = update.Format == StringFormat && update.Data != 0 ?
            Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(update.Data)) : null;
        string key = Observed[evt.Request - ObservationBase];
        if (key is "width" or "height" or "hwdec-current" or "video-format" or "video-params/pixelformat" or
            "video-params/hw-pixelformat" or "video-params/gamma" or "video-params/primaries")
        {
            if (_properties.GetValueOrDefault(key) != value) PictureRevision++;
        }
        _properties[key] = value;
    }
}
