using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Lumora.Windows.Playback;

internal partial class PlayerView
{
    internal RenderProfile Render { get; private set; }
    private DecoderMode _hardwareChoice = DecoderMode.Auto;
    private int _decodeChange, _filterChange;

    internal bool DecoderKey(Key key, ModifierKeys modifiers)
    {
        if (key != Key.H || modifiers != ModifierKeys.Control) return false;
        ChangeDecoder(Decoder == DecoderMode.Software ? _hardwareChoice : DecoderMode.Software);
        return true;
    }

    internal void ChangeDecoder(DecoderMode mode)
    {
        if (!HasPicture || ControlsLocked || SwitchingAngle || Engine is not { } engine || !Enum.IsDefined(mode)) return;
        if (Render.SoftwareDisplay) { ShowAction("WARP 软件呈现使用软件解码"); return; }
        if (mode == Decoder) return;
        engine.Transport?.Disable();
        Flow.Reset();
        int revision = ++_decodeChange;
        var before = Decoder;
        var previousChoice = _hardwareChoice;
        // 用户可能在内核回执到达之前再次按 Ctrl+H，下一次按键应恢复刚选择的硬解路径。
        if (mode != DecoderMode.Software) _hardwareChoice = mode;
        Decoder = mode;
        engine.CommandWithReply(ok =>
        {
            if (_stopping || _switching || Engine != engine || revision != _decodeChange) return;
            if (!ok)
            {
                Decoder = before;
                _hardwareChoice = previousChoice;
                ShowAction("未能切换解码方式");
            }
            else
            {
                ShowAction(mode switch
                {
                    DecoderMode.Software => "软件解码",
                    DecoderMode.CopyBack => "兼容硬解优先",
                    _ => "硬件解码优先"
                });
            }
            _nextCodecCheck = _optionsAt = _statsAt = 0;
        }, "set", "hwdec", MpvEngine.DecoderOption(mode));
    }

    internal void ApplyRender(RenderProfile requested)
    {
        if (!HasPicture || ControlsLocked || Engine is not { } engine || requested.Backend != Render.Backend) return;
        var before = Render;
        var next = requested.Checked().Effective();
        if (before == next) return;
        Flow.Reset();
        int revision = ++_filterChange;
        Render = next;
        var pending = new List<(string Key, string Value)>();
        next.Apply((key, value) => pending.Add((key, value)), before);
        int left = pending.Count;
        bool rejected = false;
        void Confirm(bool ok)
        {
            if (_stopping || _switching || Engine != engine || revision != _filterChange) return;
            if (!ok) rejected = true;
            if (--left > 0) return;
            if (rejected)
            {
                Render = before;
                before.Apply((key, value) => engine.Command("set", key, value), next);
                ShowAction("当前设备不支持这项画质设置");
            }
            else ShowAction(next.Scale != before.Scale ? RenderProfile.Name(next.Scale) :
                next.Fields != before.Fields ? "去隔行  " + RenderProfile.Name(next.Fields) :
                next.Deband ? "已开启去色带" : "已关闭去色带");
            _optionsAt = _statsAt = 0;
        }
        foreach (var (key, value) in pending) engine.CommandWithReply(Confirm, "set", key, value);
    }

    private TextBlock DecodeOptions()
    {
        var heading = Section("视频解码");
        heading.Tag = nameof(DecodeOptions);
        AddDecoderCard();
        if (!Render.SoftwareDisplay)
        {
            Choices(("硬件优先", () => Decoder == DecoderMode.Auto, () => ChangeDecoder(DecoderMode.Auto)),
                ("兼容硬解", () => Decoder == DecoderMode.CopyBack, () => ChangeDecoder(DecoderMode.CopyBack)),
                ("软件解码", () => Decoder == DecoderMode.Software, () => ChangeDecoder(DecoderMode.Software)));
            Section("画质处理", "精细画质改善放大时的边缘和色彩过渡。出现卡顿时可选流畅优先。");
            Choices(("流畅优先", () => Render.Scale == ScaleMode.Fast, () => ApplyRender(Render with { Scale = ScaleMode.Fast })),
                ("标准画质", () => Render.Scale == ScaleMode.Normal, () => ApplyRender(Render with { Scale = ScaleMode.Normal })),
                ("精细画质", () => Render.Scale == ScaleMode.Detail, () => ApplyRender(Render with { Scale = ScaleMode.Detail })));
            Choices(("保留色阶", () => !Render.Deband, () => ApplyRender(Render with { Deband = false })),
                ("去色带", () => Render.Deband, () => ApplyRender(Render with { Deband = true })));
        }
        Section("去隔行", "电视录像出现梳齿时可尝试开启。普通逐行视频建议自动识别。");
        Choices(("自动识别", () => Render.Fields == FieldMode.Auto, () => ApplyRender(Render with { Fields = FieldMode.Auto })),
            ("始终开启", () => Render.Fields == FieldMode.On, () => ApplyRender(Render with { Fields = FieldMode.On })),
            ("关闭处理", () => Render.Fields == FieldMode.Off, () => ApplyRender(Render with { Fields = FieldMode.Off })));
        if (Render.SoftwareDisplay) return heading;
        Section("屏幕与色彩", "普通显示器可选 SDR 色调映射。使用 HDR 前请在 Windows 开启 HDR。");
        Choices(("跟随显示器", () => Output.Picture == PictureMode.Automatic, () => SetPicture(PictureMode.Automatic)),
            ("SDR 屏幕", () => Output.Picture == PictureMode.Sdr, () => SetPicture(PictureMode.Sdr)),
            ("HDR 屏幕", () => Output.Picture == PictureMode.Hdr, () => SetPicture(PictureMode.Hdr)));
        CurveOptions();
        return heading;
    }

    private void OpenDecoderSettings()
    {
        if (!HasPicture || ControlsLocked) return;
        ShowOptions(PictureTab);
        var anchor = OptionRows.Children.OfType<TextBlock>().FirstOrDefault(t => Equals(t.Tag, nameof(DecodeOptions)));
        if (anchor != null) ScrollToOption(anchor);
    }
}
