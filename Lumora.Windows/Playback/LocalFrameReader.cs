using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;

namespace Lumora.Windows.Playback;

internal sealed partial class MpvEngine
{
    // 一次悬停只取一帧。后台线程独占此句柄，不读写正片的内核、渲染窗口或声音。
    internal static PlayedFrames.Frame? ReadLocalFrame(string file, double position, StillMode mode, CancellationToken ct,
        VideoAngle? angle = null)
    {
        if (mode == StillMode.None || !double.IsFinite(position) || position < 0 || ct.IsCancellationRequested ||
            !LocalFiles.CanPreview(file))
            return null;
        bool skip = mode is StillMode.Key8K or StillMode.KeyAv1;
        bool keyframe = skip || mode == StillMode.Key;
        string threads = skip ? "1" : mode == StillMode.Fine4K ? "4" : "2";
        nint handle = mpv_create();
        if (handle == 0) return null;
        VvcInput? legacy = null;
        try
        {
            var deadline = Environment.TickCount64 + 2500;
            foreach (string disabled in new[] { "config", "load-scripts", "ytdl", "terminal", "input-default-bindings",
                "input-vo-keyboard", "osc", "save-position-on-quit", "load-unsafe-playlists", "stop-screensaver",
                "access-references", "autoload-files", "audio-display", "audio-file-auto", "audio", "sub", "sub-auto",
                "cache", "cache-on-disk", "hwdec" })
                if (!Set(disabled, "no")) return null;
            if (angle != null && !Set("vid", angle.Id.ToString(Invariant))) return null;
            // AV1 与大画面 HEVC 取近处关键帧时，避免解码后续参考帧和多份线程缓冲。
            if (skip && !Set("vd-lavc-skipframe", "nonkey")) return null;
            // TS 和节目流可能不具备精确的关键帧索引。稍早解码，避免定位命中下一组图像。
            bool preroll = Path.GetExtension(file).ToLowerInvariant() is ".ts" or ".mts" or ".m2ts" or
                ".vob" or ".mpg" or ".mpeg";
            if (!keyframe && preroll && !Set("hr-seek-demuxer-offset", "1")) return null;
            if (!Set("vo", "null") || !Set("ao", "null") || !Set("pause", "yes") || !Set("keep-open", "yes") ||
                !Set("demuxer", "lavf") || !Set("demuxer-lavf-o", "protocol_whitelist=file," +
                    "format_whitelist=[mov,mp4,m4a,3gp,3g2,mj2,matroska,webm,avi,mpegts,mpeg,asf,asf_o,flv,mxf,ogg,rm]") ||
                !Set("demuxer-max-bytes", "4MiB") || !Set("demuxer-max-back-bytes", "0") ||
                !Set("demuxer-readahead-secs", "0") || !Set("network-timeout", "1") || !Set("vd-lavc-threads", threads) ||
                !Set("hr-seek", keyframe ? "no" : "yes") || !Set("start", position.ToString("0.###", Invariant)) ||
                !Set("vf", "scale=224:126:force_original_aspect_ratio=decrease:force_divisible_by=2") ||
                ct.IsCancellationRequested || mpv_initialize(handle) < 0) return null;
            nint registration = 0;
            legacy = VvcInput.Prepare(handle, file, ref registration);
            if (ct.IsCancellationRequested || !Send(handle, 1, ["loadfile", legacy?.Address ?? file, "replace"])) return null;
            bool requested = false;
            while (!ct.IsCancellationRequested && Environment.TickCount64 < deadline)
            {
                var evt = Marshal.PtrToStructure<NativeEvent>(mpv_wait_event(handle, .025));
                if (evt.Id is 1 or 7 || evt.Id == 5 && evt.Error < 0) break;
                if (evt.Id == 21 && !requested)
                {
                    // 正片与预览可以使用不同的解封装器，遇到封面等导致编号不一致时不展示其他机位。
                    if (angle?.Index is int index && ReadProperty(handle, "current-tracks/video/ff-index") !=
                        index.ToString(Invariant)) return null;
                    requested = Send(handle, FrameRequest, ["screenshot-raw", "video", "bgr0"]);
                    if (!requested) break;
                }
                if (evt.Id != 5 || evt.Request != FrameRequest || evt.Data == 0) continue;
                var frame = ReadFrame(Marshal.PtrToStructure<Node>(evt.Data));
                if (frame == null || !double.TryParse(ReadProperty(handle, "time-pos"), NumberStyles.Float, Invariant,
                    out double actual) || !double.IsFinite(actual) || actual < 0 ||
                    Math.Abs(actual - position) > (keyframe ? 6 : .65)) return null;
                return new PlayedFrames.Frame(actual, frame);
            }
            return null;
        }
        finally
        {
            legacy?.Discard();
            mpv_terminate_destroy(handle);
        }

        bool Set(string key, string value) => mpv_set_option_string(handle, key, value) >= 0;
    }
}
