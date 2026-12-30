using System.Globalization;

namespace Lumora.Windows.Playback;

internal sealed record CaptionStyle(int Opacity = 100, int HdrPeak = 203)
{
    internal static readonly int[] Opacities = [60, 80, 100];
    internal static readonly int[] Peaks = [120, 203, 300];
    internal static string PeakName(int value) => value == 203 ? "标准 203" : $"{value} 尼特";

    internal void Apply(Action<string, string> set)
    {
        // 只设置无样式文字的前景和描边，保留 ASS 内置样式与图片字幕，不强制改写字幕内容。
        int alpha = (int)Math.Round(255 * Opacity / 100d);
        set("sub-color", $"#{alpha:X2}FFFFFF");
        set("sub-outline-color", $"#{alpha:X2}000000");
        set("sub-hdr-peak", HdrPeak == 203 ? "sdr" : HdrPeak.ToString(CultureInfo.InvariantCulture));
    }
}

internal partial class PlayerView
{
    private CaptionStyle _captionStyle = new();

    private void ChangeCaptionStyle(CaptionStyle style)
    {
        if (Engine is not { } mpv || !_ready || _switching || _stopping) return;
        _captionStyle = style;
        style.Apply((key, value) => mpv.Command("set", key, value));
    }

    private void CaptionStyleOptions()
    {
        (string, Func<bool>, Action) Opacity(int value) => ($"{value}%", () => _captionStyle.Opacity == value,
            () => ChangeCaptionStyle(_captionStyle with { Opacity = value }));
        (string, Func<bool>, Action) Peak(int value) => (CaptionStyle.PeakName(value), () => _captionStyle.HdrPeak == value,
            () => ChangeCaptionStyle(_captionStyle with { HdrPeak = value }));
        Section("文字不透明度", "影响普通文字及描边。图片字幕和自带样式的字幕可能不受影响。");
        Choices(CaptionStyle.Opacities.Select(Opacity).ToArray());
        Section("HDR 字幕亮度", "仅在 gpu-next 的 HDR 输出下生效，也会改变屏幕提示的亮度。");
        Choices(CaptionStyle.Peaks.Select(Peak).ToArray());
    }
}
