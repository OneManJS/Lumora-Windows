namespace Lumora.Windows.Playback;

internal enum ScaleMode { Normal, Fast, Detail }
internal enum FieldMode { Auto, On, Off }
internal enum DisplayBackend { Automatic, Compatible, Warp }

/// <summary>解码、画面缩放和 Windows 呈现是独立环节。只在兼容显示确实需要时限制其他选项。</summary>
internal readonly record struct RenderProfile(ScaleMode Scale = ScaleMode.Normal, FieldMode Fields = FieldMode.Auto,
    bool Deband = false, DisplayBackend Backend = DisplayBackend.Automatic)
{
    internal bool SoftwareDisplay => Backend == DisplayBackend.Warp;

    internal RenderProfile Checked() => new(
        Enum.IsDefined(Scale) ? Scale : ScaleMode.Normal,
        Enum.IsDefined(Fields) ? Fields : FieldMode.Auto, Deband,
        Enum.IsDefined(Backend) ? Backend : DisplayBackend.Automatic);

    internal RenderProfile Effective() => SoftwareDisplay ? this with { Scale = ScaleMode.Fast, Deband = false } : this;

    internal static string Name(ScaleMode scale) => scale switch
    {
        ScaleMode.Detail => "精细画质", ScaleMode.Fast => "流畅优先", _ => "标准画质"
    };

    internal static string Name(FieldMode mode) => mode switch
    {
        FieldMode.On => "始终开启", FieldMode.Off => "关闭", _ => "自动识别"
    };

    internal static string Name(DisplayBackend backend) => backend switch
    {
        DisplayBackend.Compatible => "兼容呈现", DisplayBackend.Warp => "软件呈现 WARP", _ => "自动选择"
    };

    internal static void ConfigureBackend(DisplayBackend backend, Action<string, string> set)
    {
        if (backend == DisplayBackend.Automatic) return;
        // 旧驱动可能无法正常使用翻转模型。仅应用户选择关闭，默认不增加额外拷贝。
        set("d3d11-flip", "no");
        if (backend != DisplayBackend.Warp) return;
        set("gpu-api", "d3d11");
        set("d3d11-warp", "yes");
        set("gpu-sw", "yes");
    }

    internal void Apply(Action<string, string> set, RenderProfile? previous = null)
    {
        if (Fields != previous?.Fields)
            set("deinterlace", Fields switch { FieldMode.On => "yes", FieldMode.Off => "no", _ => "auto" });
        if (Deband != previous?.Deband) set("deband", Deband ? "yes" : "no");
        if (Scale == previous?.Scale) return;
        // 标准档保留当前内核的默认滤镜。精细档增强放大和色度插值，不改变源分辨率。
        bool fast = Scale == ScaleMode.Fast, fine = Scale == ScaleMode.Detail;
        set("scale", fast ? "bilinear" : fine ? "ewa_lanczossharp" : "lanczos");
        set("dscale", fast ? "bilinear" : fine ? "mitchell" : "hermite");
        set("cscale", fast ? "bilinear" : fine ? "ewa_lanczos" : "");
        set("correct-downscaling", fast ? "no" : "yes");
        set("sigmoid-upscaling", fine ? "yes" : "no");
    }
}
