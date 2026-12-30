using System.Windows.Controls.Primitives;

namespace Lumora.Windows.Playback;

internal enum SoundMode { Original, Dialogue, Night }

internal static class SoundEffects
{
    internal static string Name(SoundMode mode) => mode switch
    {
        SoundMode.Dialogue => "对白清晰",
        SoundMode.Night => "夜间模式",
        _ => "原声"
    };

    // 限幅器关闭自动增益并补偿前视延迟。固定滤镜链只用于本机 PCM，不把设置文件内容拼入命令。
    internal static string Filter(SoundMode mode) => mode switch
    {
        SoundMode.Dialogue => "@lumora:lavfi=[highpass=f=90:p=2,equalizer=f=2500:t=q:w=0.85:g=3," +
            "alimiter=limit=0.94:attack=4:release=80:level=false:latency=true]",
        SoundMode.Night => "@lumora:lavfi=[highpass=f=75:p=2," +
            "acompressor=threshold=0.1:ratio=4:attack=8:release=230:makeup=1.25:knee=2:link=maximum," +
            "alimiter=limit=0.6:attack=4:release=100:level=false:latency=true]",
        _ => ""
    };
}

internal partial class PlayerView
{
    private int _effectRevision;

    private void EffectOptions()
    {
        Section("声音效果", "对白清晰会削弱低频、突出人声频段。夜间模式可缩小强弱音差。仅对 PCM 生效。");
        (string, Func<bool>, Action) Mode(SoundMode mode) => (SoundEffects.Name(mode),
            () => !Output.Passthrough && Output.Sound == mode, () => SelectEffect(mode));
        Choices(Mode(SoundMode.Original), Mode(SoundMode.Dialogue), Mode(SoundMode.Night));
        var row = (UniformGrid)OptionRows.Children[^1];
        _optionBindings.Add(() => row.IsEnabled = !Output.Passthrough && !Bitstream &&
            Engine!.Tracks("audio").Any(track => track.Selected));
    }

    private void SelectEffect(SoundMode mode)
    {
        if (Output.Passthrough || Bitstream || Engine is not { } engine || Output.Sound == mode) return;
        Output = Output with { Sound = mode };
        ApplyEffect(engine, true);
    }

    private void ApplyEffect(MpvEngine engine, bool announce)
    {
        var effect = Output.ActiveSound;
        int revision = ++_effectRevision;
        engine.CommandWithReply(ok =>
        {
            if (_stopping || _switching || Engine != engine || revision != _effectRevision) return;
            if (!ok)
            {
                Output = Output with { Sound = SoundMode.Original };
                engine.Command("af", "set", "");
                ShowAction("此音轨无法应用声音效果，已还原原声");
            }
            else if (announce) ShowAction(SoundEffects.Name(effect));
            _statsAt = _optionsAt = 0;
        }, "af", "set", SoundEffects.Filter(effect));
    }
}
