using Lumora.Windows.Server;

namespace Lumora.Windows.Playback;

internal partial class PlayerView
{
    private PlaybackTuning? _initialTuning;
    private MediaTrack? _initialAudio, _initialSubtitle;
    private TrackHint _audioChoice = new("auto"), _mainChoice = new("auto"), _secondChoice = new("off");
    private string? _audioLanguage => _audioChoice.Language;
    private string? _subtitleLanguage => _mainChoice.Language;

    internal void ApplySettings(ViewerSettings settings, MediaTrack? audio = null, MediaTrack? subtitle = null,
        bool subtitlesOff = false)
    {
        _defaults = settings;
        _collectFrames = settings.PreviewFrames;
        _localPreview = settings.LocalPreview;
        ApplyInput(settings.Input ?? new());
        _explicitOff = subtitlesOff;
        Render = settings.Render.Checked().Effective();
        Decoder = Render.SoftwareDisplay ? DecoderMode.Software : settings.Decoder;
        if (Decoder != DecoderMode.Software) _hardwareChoice = Decoder;
        Network = settings.Network;
        Prebuffer = settings.Prebuffer;
        Output = new OutputProfile(Render.SoftwareDisplay ? PictureMode.Sdr : settings.Picture, settings.Audio, settings.Sound,
            Render.SoftwareDisplay ? SdrCurve.Balanced : settings.Curve);
        Volume.Value = settings.Volume;
        AutoPlay.IsChecked = IsLocal ? settings.LocalAutoPlay : settings.AutoPlay;
        _autoIntro = settings.AutoSkipIntro;
        _autoCredits = settings.AutoSkipCredits;
        _audioChoice = new(settings.AudioLanguage);
        _mainChoice = new(settings.SubtitleLanguage);
        _secondChoice = new(settings.SecondaryLanguage);
        _subtitlesOff = subtitlesOff || subtitle == null && settings.SubtitleLanguage == "off";
        _initialAudio = audio;
        _initialSubtitle = _subtitlesOff ? null : subtitle;
        _captionStyle = new CaptionStyle(settings.SubtitleOpacity, settings.SubtitleHdrPeak);
        _initialTuning = new PlaybackTuning(settings.Volume, false, settings.Speed, 0, settings.SubScale, _subtitlesOff,
            _audioLanguage, _subtitleLanguage, _captionStyle);
    }

    internal void SelectAudio(Track track)
    {
        if (Engine?.Command("set", "aid", track.Id) != true) return;
        _audioChoice = TrackHint.From(track);
        RememberTracks(saved => saved with { Audio = _audioChoice });
    }

    private void ApplyInitialTracks(MpvEngine mpv)
    {
        // 服务端用 FFmpeg 流索引，内核使用独立的轨道编号。只有同源重试才能恢复内核编号。
        var audio = mpv.Tracks("audio");
        if (_retryTracks?.Audio is { } id && audio.Any(t => t.Id == id))
            mpv.Command("set", "aid", id);
        else if (_initialAudio != null)
        {
            if (audio.FirstOrDefault(t => t.Index == _initialAudio.Index) is { } selected)
                SelectAudio(selected);
            else Notify("未找到预选音轨，已使用默认音轨");
        }
        else if (LanguagePreference.Match(audio, _audioChoice, TrackHint.From, t => t.Selected) is { Selected: false } sound)
            mpv.Command("set", "aid", sound.Id);
        if (_retryTracks is { } saved)
        {
            mpv.SetNumber("audio-delay", saved.AudioDelay);
            mpv.SetNumber("sub-delay", saved.SubtitleDelay);
            mpv.SetNumber("sub-pos", saved.SubtitlePosition);
            mpv.SetNumber("secondary-sub-delay", saved.SecondaryDelay);
            mpv.SetNumber("secondary-sub-pos", saved.SecondaryPosition);
        }
        if (!_subtitlesOff) ChooseInitialCaptions(mpv);
        _initialAudio = _initialSubtitle = null;
        _retryTracks = null;
    }
}
