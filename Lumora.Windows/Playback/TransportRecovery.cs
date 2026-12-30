using System.Globalization;
using System.IO;

namespace Lumora.Windows.Playback;

internal sealed partial class MpvEngine
{
    internal TransportRecovery? Transport { get; private set; }

    private void ConfigureTransport(string file)
    {
        bool packetStream = CanRetainTransport(file);
        // 某些 TS 在重启解码器时会落到下一个关键帧。保留近段压缩包，优先从内存里的时间戳定位。
        // 同一输出可继续播放其他封装，下次配置须显式还原。普通本地文件不启用额外的回看缓存。
        Option("demuxer-seekable-cache", packetStream ? "yes" : "auto");
        Option("demuxer-max-back-bytes", packetStream ? "48MiB" : "50MiB");
        Option("demuxer-donate-buffer", packetStream ? "no" : "yes");
        Option("cache-on-disk", "no");
        Transport = packetStream ? new TransportRecovery() : null;
    }

    internal static bool CanRetainTransport(string file) =>
        Path.GetExtension(file).ToLowerInvariant() is ".ts" or ".mts" or ".m2ts" && LocalFiles.OnFixedDisk(file);
}

// 电视录像中可能插入 4:2:2 等不支持硬解的片段。回到已验证的 4:2:0 后，内核可能仍停留在软解。
// 只对同一轨内的连续播放尝试一次。没有观察到完整的格式变化、可用缓存或原硬解能力时保持当前路径。
internal sealed class TransportRecovery
{
    private readonly record struct Size(int Width, int Height)
    {
        internal bool Contains(Size size) => size.Width > 0 && size.Height > 0 &&
            size.Width <= Width && size.Height <= Height;
    }

    private Size _eight, _ten;
    private string? _vid;
    private long _seek, _stableAt, _nextCheck;
    private string? _observed;
    private Size _size;
    private int _checks;
    private bool _fellBack, _disabled;
    private MpvEngine.CacheSample? _priorCache;
    internal bool Requested { get; private set; }
    internal TransportGap Gap { get; } = new();
    private long _gapSeek = -1, _gapUntil;
    private double _gapPosition;

    internal void Disable()
    {
        _disabled = true;
        Gap.Reset();
    }

    private void Clear()
    {
        _eight = _ten = default;
        _observed = null;
        _fellBack = false;
        _checks = 0;
        _priorCache = null;
        Gap.Reset();
        _gapSeek = -1;
    }

    internal void Watch(MpvEngine engine, PlaybackFlow.Stream stream, double position, long now)
    {
        if (_disabled || Requested || stream.Decoder != DecoderMode.Auto || stream.Render.SoftwareDisplay ||
            stream.Codec != "hevc" || stream.Video == null || engine.Get("file-format") != "mpegts" ||
            engine.Get("seekable") != "yes")
        {
            Gap.Reset();
            return;
        }
        if (_vid != stream.Video || _seek != engine.SeekSerial)
        {
            // 仅保留本次内部定位之前已经验证的硬解能力。用户定位、换轨仍清空记录。
            if (_vid != stream.Video || _gapSeek != engine.SeekSerial || now > _gapUntil ||
                Math.Abs(position - _gapPosition) > .75) Clear();
            _gapSeek = -1;
            _vid = stream.Video;
            _seek = engine.SeekSerial;
        }
        if (!int.TryParse(stream.Width, out int w) || !int.TryParse(stream.Height, out int h) || w <= 0 || h <= 0)
            return;
        var size = new Size(w, h);
        var action = Gap.Watch(stream.Path, stream.Format, position, engine.Number("duration"), stream.Speed,
            now, engine.Cache);
        if (action == TransportGap.Step.Sample) engine.RequestCache();
        if (action == TransportGap.Step.Retry)
        {
            _gapSeek = engine.SeekSerial + 1;
            _gapUntil = now + 1200;
            _gapPosition = position;
            // 使用专属回执，内部调整失败时不清除用户的跳转记录或改变硬解偏好。
            engine.CommandWithReply(ok => { if (!ok) _gapSeek = -1; }, "seek",
                position.ToString("0.######", CultureInfo.InvariantCulture), "absolute+exact");
        }
        if (stream.Path == "d3d11va")
        {
            if (stream.Format == "nv12") _eight = size;
            if (stream.Format is "p010" or "p010le") _ten = size;
            _fellBack = false;
            return;
        }
        if (stream.Path != "no") return;
        if (_observed != stream.Format || size != _size)
        {
            _observed = stream.Format;
            _size = size;
            _stableAt = now + 750;
            _checks = 0;
        }
        if (now < _stableAt) return;
        if (stream.Format is "yuv422p" or "yuv422p10" or "yuv444p" or "yuv444p10")
        {
            _fellBack = _eight.Width > 0 || _ten.Width > 0;
            return;
        }
        if (!_fellBack || stream.Speed != 1 || position < 1 || engine.Number("duration") < position + 2 ||
            Math.Abs(engine.Number("avsync")) > .10) return;
        var proven = stream.Format switch
        {
            "yuv420p" => _eight,
            "yuv420p10" => _ten,
            _ => default
        };
        if (!proven.Contains(size)) return;

        // 只接受最近发出的异步请求返回的区间。缓存不足时不额外寻找关键帧，不重开文件。
        if (_checks > 0 && now < _nextCheck && engine.Cache is { RewindSeconds: >= 1 } sample &&
            !ReferenceEquals(_priorCache, sample))
        {
            _disabled = true;
            // 重复写入原列表不会重建解码器。仅重新尝试本轨已验证的直解路径，后续失败仍可转为软解。
            Requested = engine.Command("set", "hwdec", "d3d11va");
        }
        else if (now >= _nextCheck && _checks < 3)
        {
            _priorCache = engine.Cache;
            _checks++;
            _nextCheck = now + 700;
            engine.RequestCache();
        }
    }
}
