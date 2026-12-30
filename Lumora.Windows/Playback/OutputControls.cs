namespace Lumora.Windows.Playback;

internal partial class PlayerView
{
    internal OutputProfile Output { get; private set; }
    internal bool Bitstream { get; private set; }
    private long _noOutputSince;
    private string? _lastFormat;
    private bool _pcmNotice;

    internal void SetPicture(PictureMode mode)
    {
        if (Engine is not { } engine || Render.SoftwareDisplay || !Enum.IsDefined(mode)) return;
        _curveRevision++;
        Output = Output with { Picture = mode };
        Output.ApplyVideo((name, value) => engine.Command("set", name, value));
        _statsAt = 0;
        ShowAction(OutputProfile.Name(mode));
    }

    private void ConfigureProfile(double rate)
    {
        var actual = Output.ForPlayback(rate, Room != null);
        _pcmNotice = Output.Passthrough && !actual.Passthrough;
        Output = actual;
        _lastFormat = null;
        _noOutputSince = 0;
        SetBitstream(false);
    }

    private void SetBitstream(bool enabled)
    {
        Bitstream = enabled;
        Volume.IsEnabled = Mute.IsEnabled = !enabled;
        Volume.ToolTip = enabled ? "直通音量请用功放调整" : "音量（↑ ↓）";
        Mute.ToolTip = enabled ? "请使用功放静音" : "静音（M）";
    }

    private void UpdateAudioOutput(MpvEngine engine, double rate)
    {
        if (_pcmNotice)
        {
            _pcmNotice = false;
            Notify("变速或一起看已改用 PCM");
        }
        var format = engine.Get("audio-out-params/format");
        if (_lastFormat != format)
        {
            _lastFormat = format;
            SetBitstream(SignalLabels.IsBitstream(format));
        }
        if (!Output.Passthrough) return;
        if (Room != null || Math.Abs(rate - 1) > .001) { RestorePcm("同步或变速已改用 PCM"); return; }
        if (format != null || engine.Get("seeking") == "yes") { _noOutputSince = 0; return; }
        if (_noOutputSince == 0) _noOutputSince = Environment.TickCount64;
        if (Environment.TickCount64 - _noOutputSince >= 2300 && engine.Tracks("audio").Count != 0)
            RestorePcm("直通设备不可用，已尝试 PCM");
    }

    internal void RestorePcm(string reason)
    {
        if (Output.Passthrough) ChangeOutput(AudioMode.Automatic, reason);
    }

    internal void ChangeOutput(AudioMode mode, string? reason = null)
    {
        if (Engine is not { } engine || Output.Audio == mode) return;
        var profile = Output with { Audio = mode };
        if (profile.ForPlayback(engine.Number("speed", 1), Room != null) != profile)
        {
            ShowAction("一起看或变速播放时仅支持 PCM");
            return;
        }
        var audio = engine.Tracks("audio");
        var track = audio.FirstOrDefault(t => t.Selected) ?? audio.FirstOrDefault();
        bool changeFilter = Output.ActiveSound != profile.ActiveSound;
        Output = profile;
        engine.Command("set", "aid", "no");
        Output.ApplyAudio((key, value) => engine.Command("set", key, value));
        if (changeFilter) ApplyEffect(engine, false);
        if (track != null) engine.Command("set", "aid", track.Id);
        _lastFormat = null;
        SetBitstream(false);
        _noOutputSince = 0;
        ShowAction(reason ?? OutputProfile.Name(mode));
        Notify(reason ?? OutputProfile.Name(mode));
    }
}
