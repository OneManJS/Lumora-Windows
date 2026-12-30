using System.Windows;
using System.Windows.Controls;

namespace Lumora.Windows.Playback;

internal partial class PlayerView
{
    private int _curveRevision;

    internal static bool HdrInput(MpvEngine mpv) => mpv.Get("video-params/gamma") is "pq" or "hlg" ||
        mpv.Get("video-params/colormatrix")?.Contains("dolby", StringComparison.OrdinalIgnoreCase) == true;

    internal static string? Luminance(MpvEngine mpv, string property)
    {
        double value = mpv.Number(property);
        return value is > 0 and <= 10000 ? $"{value:0.#} 尼特" : null;
    }

    private void CurveOptions()
    {
        if (Engine is not { } engine) return;
        var title = Section("HDR 转 SDR");
        var summary = new TextBlock
        {
            Foreground = (System.Windows.Media.Brush)FindResource("Quiet"), FontSize = 13, LineHeight = 20,
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(1, 0, 0, 9)
        };
        OptionRows.Children.Add(summary);
        var row = Choices((OutputProfile.Name(SdrCurve.Balanced), () => Output.Curve == SdrCurve.Balanced,
                () => SelectCurve(SdrCurve.Balanced)),
            (OutputProfile.Name(SdrCurve.Highlights), () => Output.Curve == SdrCurve.Highlights,
                () => SelectCurve(SdrCurve.Highlights)),
            (OutputProfile.Name(SdrCurve.Midtones), () => Output.Curve == SdrCurve.Midtones,
                () => SelectCurve(SdrCurve.Midtones)));
        _optionBindings.Add(() =>
        {
            // 切换多机位时传递函数也可能改变，不能仅在打开面板时判断一次。
            bool visible = Output.Picture == PictureMode.Sdr && HdrInput(engine);
            title.Visibility = summary.Visibility = row.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            if (!visible) return;
            string? peak = Luminance(engine, "video-params/max-cll");
            string source = peak == null ? "" : $"片源 MaxCLL {peak}。";
            summary.Text = source + (Output.Curve switch
            {
                SdrCurve.Highlights => "Hable 曲线保留高光层次，整体亮度可能降低。",
                SdrCurve.Midtones => "Möbius 曲线提亮中调，亮部层次可能减少。",
                _ => "BT.2390 曲线平衡中间亮度和高光细节。"
            });
        });
    }

    internal void SelectCurve(SdrCurve curve)
    {
        if (!HasPicture || ControlsLocked || SwitchingAngle || Render.SoftwareDisplay || Engine is not { } engine ||
            Output.Picture != PictureMode.Sdr || !HdrInput(engine) || !Enum.IsDefined(curve) || curve == Output.Curve) return;
        int version = ++_curveRevision;
        var old = Output.Curve;
        Output = Output with { Curve = curve };
        engine.CommandWithReply(ok =>
        {
            if (Engine != engine || _switching || _stopping || version != _curveRevision) return;
            if (!ok) Output = Output with { Curve = old };
            _statsAt = _optionsAt = 0;
            ShowAction(ok ? $"HDR 转 SDR  ·  {OutputProfile.Name(curve)}" : "当前设备无法应用此曲线");
        }, "set", "tone-mapping", Output.Mapping);
    }

    private void HdrStats(MpvEngine engine)
    {
        bool hdr = HdrInput(engine);
        void Optional(string name, string? text)
        {
            var block = _stats[name];
            var row = (FrameworkElement)block.Parent;
            row.Visibility = hdr && !string.IsNullOrWhiteSpace(text) ? Visibility.Visible : Visibility.Collapsed;
            if (row.Visibility == Visibility.Visible) block.Text = text;
        }
        // 使用文件和视频输出报告的值。显示目标是渲染器采用的参数，不能当作物理屏幕的实测亮度。
        Optional("MaxCLL", Luminance(engine, "video-params/max-cll"));
        Optional("MaxFALL", Luminance(engine, "video-params/max-fall"));
        Optional("目标峰值", Luminance(engine, "video-target-params/max-luma"));
        Optional("映射曲线", engine.Get("tone-mapping") switch
        {
            "bt.2390" => "均衡 · BT.2390",
            "hable" => "高光细节 · Hable",
            "mobius" => "明亮中调 · Möbius",
            "auto" => "由播放内核决定",
            _ => null
        });
    }
}
