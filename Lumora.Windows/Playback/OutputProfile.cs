namespace Lumora.Windows.Playback;

internal enum PictureMode { Automatic, Sdr, Hdr }
internal enum SdrCurve { Balanced, Highlights, Midtones }
internal enum AudioMode { Automatic, Stereo, Multichannel, Optical, Hdmi }

/// <summary>分开保存显示目标和声音策略，播放信息仍以本次设备协商的实际结果为准。</summary>
internal readonly record struct OutputProfile(PictureMode Picture, AudioMode Audio, SoundMode Sound = SoundMode.Original,
    SdrCurve Curve = SdrCurve.Balanced)
{
    internal bool Passthrough => Audio is AudioMode.Optical or AudioMode.Hdmi;
    internal SoundMode ActiveSound => Passthrough ? SoundMode.Original : Sound;
    internal string Codecs => Audio switch
    {
        AudioMode.Optical => "ac3,dts",
        AudioMode.Hdmi => "ac3,eac3,truehd,dts,dts-hd",
        _ => ""
    };

    internal string Channels => Audio switch
    {
        AudioMode.Stereo => "stereo",
        AudioMode.Multichannel => "7.1,5.1,stereo",
        _ => "auto-safe"
    };

    internal static string Name(PictureMode mode) => mode switch
    {
        PictureMode.Sdr => "SDR 屏幕",
        PictureMode.Hdr => "HDR 屏幕",
        _ => "跟随显示器"
    };

    internal static string Name(SdrCurve curve) => curve switch
    {
        SdrCurve.Highlights => "高光细节",
        SdrCurve.Midtones => "明亮中调",
        _ => "均衡"
    };

    internal string Mapping => Picture != PictureMode.Sdr ? "auto" : Curve switch
    {
        SdrCurve.Highlights => "hable",
        SdrCurve.Midtones => "mobius",
        _ => "bt.2390"
    };

    internal static string Name(AudioMode mode) => mode switch
    {
        AudioMode.Stereo => "双声道 PCM",
        AudioMode.Multichannel => "多声道 PCM",
        AudioMode.Optical => "光纤直通",
        AudioMode.Hdmi => "HDMI 直通",
        _ => "自动 PCM"
    };

    internal OutputProfile ForPlayback(double rate, bool party) =>
        Passthrough && (party || Math.Abs(rate - 1) > .001) ? this with { Audio = AudioMode.Automatic } : this;

    internal void ApplyVideo(Action<string, string> option)
    {
        var sdr = Picture == PictureMode.Sdr;
        var hdr = Picture == PictureMode.Hdr;
        // 保持交换链色彩协商。目标为 HDR 时也不强制覆盖设备实际接受的色彩空间。
        option("target-colorspace-hint", sdr ? "no" : hdr ? "yes" : "auto");
        option("target-colorspace-hint-mode", hdr ? "source" : "target");
        option("target-prim", sdr ? "bt.709" : "auto");
        option("target-trc", sdr ? "srgb" : "auto");
        option("target-peak", sdr ? "203" : "auto");
        option("tone-mapping", Mapping);
        option("hdr-compute-peak", "auto");
    }

    internal void ApplyAudio(Action<string, string> option)
    {
        option("audio-channels", Channels);
        option("audio-exclusive", Passthrough ? "yes" : "no");
        option("audio-spdif", Codecs);
    }
}
