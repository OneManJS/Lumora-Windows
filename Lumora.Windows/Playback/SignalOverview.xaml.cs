using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Lumora.Windows.Server;

namespace Lumora.Windows.Playback;

internal partial class SignalOverview : UserControl
{
    private static readonly SolidColorBrush Hardware = new(Color.FromRgb(115, 229, 182));
    private static readonly SolidColorBrush Software = new(Color.FromRgb(158, 189, 255));

    public SignalOverview() => InitializeComponent();

    // 按解码后实际像素格式识别。不能用每像素平均位数推算色深，未知打包格式也不猜测。
    internal static string? Depth(string? format) => format?.ToLowerInvariant() switch
    {
        "nv12" or "nv21" or "nv24" or "ayuv" or "yuv420p" or "yuv422p" or "yuv444p" or "yuvj420p" or "yuvj422p" or
        "yuvj444p" or "yuyv422" or "uyvy422" or "gbrp" or "rgb24" or "rgba" or "bgra" => "8 bit",
        "p010" or "p010le" or "p210" or "p410" or "y210" or "yuv420p10" or "yuv422p10" or "yuv444p10" or
        "yuv420p10le" or "yuv422p10le" or "yuv444p10le" or "gbrp10" => "10 bit",
        "p012" or "p212" or "p412" or "yuv420p12" or "yuv422p12" or "yuv444p12" or "gbrp12" => "12 bit",
        "p016" or "p216" or "p416" or "yuv420p16" or "yuv422p16" or "yuv444p16" or "gbrp16" => "16 bit",
        _ => null
    };

    internal static string? Chroma(string? format) => format switch
    {
        "nv12" or "nv21" or "p010" or "p010le" or "p012" or "p016" => "4:2:0",
        "yuyv422" or "uyvy422" or "y210" or "p210" or "p212" or "p216" => "4:2:2",
        "p410" or "p412" or "p416" or "nv24" or "ayuv" => "4:4:4",
        _ when format?.StartsWith("yuv420p") == true || format == "yuvj420p" => "4:2:0",
        _ when format?.StartsWith("yuv422p") == true || format == "yuvj422p" => "4:2:2",
        _ when format?.StartsWith("yuv444p") == true || format == "yuvj444p" => "4:4:4",
        _ => null
    };

    internal static string CodecName(string? id) => id?.ToLowerInvariant() switch
    {
        "h264" => "H.264", "hevc" => "HEVC", "vvc" => "H.266", "mpeg2video" => "MPEG-2",
        "prores" => "ProRes", _ => id?.ToUpperInvariant() ?? "—"
    };

    internal static string DecodePath(string? actual, DecoderMode requested, bool warp) => actual switch
    {
        null or "" => "等待解码",
        "no" when warp => "软件解码 · WARP",
        "no" when requested != DecoderMode.Software => "自动转为软解",
        "no" => "软件解码",
        "d3d11va" => "硬件直解 · D3D11",
        "d3d11va-copy" => "硬件回拷 · D3D11",
        "nvdec-copy" => "硬件回拷 · NVDEC",
        "dxva2-copy" => "硬件回拷 · DXVA2",
        _ when actual.EndsWith("-copy", StringComparison.Ordinal) => "硬件回拷",
        _ => "硬件解码"
    };

    internal readonly record struct Decoding(string? Actual, DecoderMode Requested, bool Warp, string Path,
        string PathHint, string Definition, string Format, string Description);

    internal static Decoding ReadDecoder(MpvEngine engine, DecoderMode decoder, bool warp)
    {
        string? id = engine.Get("video-format"), hw = engine.Get("hwdec-current");
        var definition = PlayerView.PictureLabel(engine.Number("width"), engine.Number("height"));
        string? format = engine.Get("video-params/hw-pixelformat") ?? engine.Get("video-params/pixelformat");
        // NVDEC 可能用同一种 16 位平面同时承载 10 位或 12 位输入，不能把存储位数当作源色深。
        var depth = Depth(format);
        bool padded = depth == "16 bit" && hw is not (null or "" or "no");
        var codec = string.Join("  ·  ", new[] { CodecName(id), padded ? "16 位存储" : depth, Chroma(format) }.OfType<string>());
        var description = (engine.Get("current-tracks/video/decoder-desc") ?? codec) +
            (padded ? "\n解码输出使用 16 位存储，原视频可能是 10 位或 12 位。" : "");
        var path = DecodePath(hw, decoder, warp);
        var hint = hw == "no" && decoder != DecoderMode.Software && !warp ?
            "当前片源使用软件解码。能否使用显卡取决于设备、编码、位深和采样方式。" : path;
        return new(hw, decoder, warp, path, hint, definition, codec, description);
    }

    internal void Update(MpvEngine engine, PlaybackTarget? target, DecoderMode decoder, RenderProfile render)
    {
        bool video = !string.IsNullOrEmpty(engine.Get("video-format"));
        Visibility = video ? Visibility.Visible : Visibility.Collapsed;
        if (!video) return;
        var state = ReadDecoder(engine, decoder, render.SoftwareDisplay);
        Definition.Text = state.Definition;
        Codec.Text = state.Format;
        Codec.ToolTip = state.Description;
        Range.ToolTip = Range.Text = SignalLabels.Video(engine, target);
        Lamp.Fill = state.Actual is null or "no" or "" ? Software : Hardware;
        PathName.Text = state.Path;
        PathName.ToolTip = state.PathHint;
        double fps = engine.Number("estimated-vf-fps");
        Fps.Text = fps is > 0 and < 1000 ? $"{fps:0.##}" : "—";
        DecodeDrops.Text = engine.Get("decoder-frame-drop-count") ?? "—";
        RenderDrops.Text = engine.Get("frame-drop-count") ?? "—";
    }
}
