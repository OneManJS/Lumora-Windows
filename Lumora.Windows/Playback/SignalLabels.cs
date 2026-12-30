using Lumora.Windows.Server;

namespace Lumora.Windows.Playback;

internal static class SignalLabels
{
    // 内核按压缩包及其时间戳统计每秒比特，和文件下载速度、音频采样率是不同的量。
    internal static string? Bitrate(double bits) => !double.IsFinite(bits) || bits <= 0 ? null : bits switch
    {
        >= 1_000_000 => FormattableString.Invariant($"{bits / 1_000_000:0.##} Mbps"),
        >= 1_000 => FormattableString.Invariant($"{bits / 1_000:0.##} kbps"),
        _ => FormattableString.Invariant($"{Math.Ceiling(bits):0} bps")
    };

    public static string? Audio(string? codec, string? hint = null)
    {
        var key = codec?.Trim().ToLowerInvariant();
        var label = key switch
        {
            "ac3" or "ac-3" => "Dolby Digital",
            "eac3" or "e-ac-3" or "ec-3" => "Dolby Digital Plus",
            "truehd" or "true-hd" or "mlp_truehd" => "Dolby TrueHD",
            "dts" or "dca" when hint?.Contains("DTS-HD", StringComparison.OrdinalIgnoreCase) == true => "DTS-HD",
            "dts" or "dca" => "DTS",
            _ => codec?.ToUpperInvariant()
        };
        // 只有音轨元数据明确标记时才展示对象音频，编解码器和声道数本身不足以证明。
        if (hint?.Contains("Atmos", StringComparison.OrdinalIgnoreCase) == true &&
            label is "Dolby Digital Plus" or "Dolby TrueHD") label += " · Atmos 标记";
        if (hint?.Contains("DTS:X", StringComparison.OrdinalIgnoreCase) == true &&
            label is "DTS" or "DTS-HD") label += " · DTS:X 标记";
        return label;
    }

    public static string? Range(MediaTrack? track)
    {
        if (track == null) return null;
        var kind = track.ExtendedVideoType?.ToLowerInvariant();
        var range = track.VideoRange?.ToLowerInvariant();
        if (track.DvProfile is > 0 || kind == "dolbyvision" || range is "dolbyvision" or "dovi")
            return Vision(track.DvProfile, track.DvLevel, track.DvBlSignalCompatibilityId);
        if (kind == "hdr10plus" || range == "hdr10+") return "HDR10+";
        if (kind is "hlg" or "hyperloggamma" || range == "hlg" || track.ColorTransfer == "arib-std-b67")
            return "HLG";
        if (kind == "hdr10" || range == "hdr10") return "HDR10";
        if (track.ColorTransfer == "smpte2084") return "HDR · PQ";
        return range switch { "hdr" => "HDR", "sdr" => "SDR", _ => null };
    }

    private static string Vision(int? profile, int? level, int? compatibility = null)
    {
        var name = "杜比视界";
        if (profile is > 0 and <= 31) name += $" P{profile}";
        if (profile == 8 && compatibility is 1 or 2 or 4) name += $".{compatibility}";
        if (level is > 0 and <= 255) name += $" L{level}";
        return name;
    }

    public static string Video(MpvEngine engine, PlaybackTarget? target)
    {
        var video = engine.VideoTrack;
        var profile = MpvEngine.Field(video, "dolby-vision-profile");
        var level = MpvEngine.Field(video, "dolby-vision-level");
        var metadata = engine.VideoMetadata(target);
        if (profile > 0) return Vision(profile, level, metadata?.DvProfile == profile ? metadata.DvBlSignalCompatibilityId : null);
        var matrix = engine.Get("video-params/colormatrix");
        if (matrix?.Contains("dolby", StringComparison.OrdinalIgnoreCase) == true) return "杜比视界";
        var annotated = Range(metadata);
        if (annotated != null && annotated != "SDR") return annotated + " · 媒体库";
        return engine.Get("video-params/gamma") switch
        {
            "pq" => "HDR · PQ", "hlg" => "HLG", null => "—", _ => "SDR"
        };
    }

    public static bool IsBitstream(string? format) =>
        format?.StartsWith("spdif-", StringComparison.OrdinalIgnoreCase) == true;

    public static string AudioOut(MpvEngine mpv)
    {
        var format = mpv.Get("audio-out-params/format");
        if (format == null) return "尚无输出";
        var ao = mpv.Get("current-ao")?.ToUpperInvariant();
        var text = IsBitstream(format) ? $"码流 · {format[6..].ToUpperInvariant()}" : $"PCM · {format.ToUpperInvariant()}";
        return ao == "NULL" ? $"测试空设备 · {text}" : $"{ao}  {text}".Trim();
    }
}
