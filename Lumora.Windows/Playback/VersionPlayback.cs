using System.Windows;
using System.Windows.Controls;
using Lumora.Windows.Server;

namespace Lumora.Windows.Playback;

internal partial class PlayerView
{
    private bool _changingVersion, _keepPaused;

    private IEnumerable<Source> Versions => (_target?.Item.MediaSources ?? [])
        .DistinctBy(v => v.Identity(_target!.Item.Id));

    private void UpdateVersions()
    {
        bool available = Room == null && !_openingRoom && Versions.Skip(1).Any();
        VersionButton.Visibility = available ? Visibility.Visible : Visibility.Collapsed;
        RefreshQuality();
        VersionButton.IsEnabled = _ready && !_switching;
        RetryVersion.Visibility = FailedVersion.Visibility = available && _failed
            ? Visibility.Visible : Visibility.Collapsed;
        if (!available) return;
        var current = _target!.Version?.Label ?? "原画";
        VersionButton.ToolTip = $"当前版本　{current}　切换版本（V）";
        FailedVersion.Text = $"当前版本　{current}";
        FailedVersion.ToolTip = current;
    }

    private void ChooseVersion(object sender, RoutedEventArgs e)
    {
        if (_switching || _stopping || Room != null || _openingRoom || _target == null) return;
        if (!_ready && Recovery.Visibility != Visibility.Visible) return;
        if (_ready)
        {
            if (IsMini) SetMini(false);
            WakeControls();
        }
        var menu = VersionMenu();
        if (menu.Items.Count < 2) return;
        ShowMenu(sender, menu);
    }

    internal ContextMenu VersionMenu()
    {
        var menu = new ContextMenu();
        if (_target is not { } target || Room != null || _openingRoom) return menu;
        double position = PlaybackPosition;
        foreach (var version in Versions)
        {
            bool current = version.Identity(target.Item.Id) == (target.ItemId, target.SourceId);
            var video = version.MediaStreams?.FirstOrDefault(t => t.Type == "Video");
            var format = string.Join(" · ", new[]
            {
                video?.Height > 0 ? $"{video.Height}p" : null, video?.Codec?.ToUpperInvariant(),
                SignalLabels.Range(video), version.Bitrate > 0 ? $"{version.Bitrate / 1e6:0.#} Mbps" : null,
                version.RunTimeTicks > 0 ? Clock(TimeSpan.FromTicks(version.RunTimeTicks.Value).TotalSeconds) : null
            }.Where(s => !string.IsNullOrWhiteSpace(s)));
            bool restart = position > 0 && version.ResumeAt(position) == 0;
            var label = (restart && !current ? "从头播放　" : "") + version.Label;
            if (format != "") label += "　" + format;
            var choice = new MenuItem
            {
                Header = label, Tag = version, IsChecked = current, IsEnabled = !current,
                ToolTip = current ? $"当前版本　{version.Label}" : restart ?
                    "此版本时长不足，将从头播放" : $"从当前进度切换到 {version.Label}"
            };
            choice.Click += (_, _) =>
            {
                // 旧菜单可能在自然切集后才关闭，不能把上集的版本用于新一集。
                if (ReferenceEquals(_target, target) && !current) RequestVersion(version);
            };
            menu.Items.Add(choice);
        }
        return menu;
    }

    private void RequestVersion(Source version)
    {
        if (_stopping || _switching || _openingRoom || Room != null || _target == null ||
            !_ready && Recovery.Visibility != Visibility.Visible) return;
        if (_ready && (_dragging || _seekPending || Engine?.Get("seeking") == "yes"))
        {
            ShowAction("请等定位完成再切换版本");
            return;
        }
        _operation = SwitchVersionAsync(new PlaybackTarget(_target.Item, version));
    }

    private async Task SwitchVersionAsync(PlaybackTarget target)
    {
        _changingVersion = _switching = true;
        _timer.Stop();
        _singleClick.Stop();
        _panelRevision++;
        var position = PlaybackPosition;
        var start = target.Version!.ResumeAt(position);
        bool paused = _keepPaused;
        var tuning = _latestTuning;
        bool recovering = _failed;
        if (!recovering && Engine is { } mpv)
        {
            paused = _pauseTarget ?? mpv.Get("pause") == "yes";
            tuning = CurrentTuning(mpv);
            mpv.Command("set", "pause", "yes");
        }
        // 首次加载就失败时，详情手选尚未应用。只带走语言和轨道性质，不把旧源索引交给新文件。
        if (_initialAudio != null) _audioChoice = TrackHint.From(_initialAudio);
        if (_initialSubtitle != null) _mainChoice = TrackHint.From(_initialSubtitle);
        _initialAudio = _initialSubtitle = null;
        Error = null;
        if (SidePanel.IsVisible) HideSidePanel(this, new RoutedEventArgs());
        PlayerLinks.IsEnabled = Controls.IsEnabled = false;
        Recovery.Visibility = Video.Visibility = Visibility.Hidden;
        Loading.Visibility = Visibility.Visible;
        LoadingText.Text = PlaybackStatus.Text = "正在切换版本…";
        WaitTime.Text = "";
        Focus();
        try
        {
            if (recovering) await _releaseOnFailure;
            else await StopSessionAsync(keepVideo: CanShareVideo(target.Version));
            if (_stopping) return;
            if (Error != null) { Close(); return; }
            ResetMedia();
            BindTarget(target, start);
            _keepPaused = paused;
            await StartPlaybackAsync(tuning);
            if (!_stopping && !_failed)
                Notify(position > 0 && start == 0 ? "新版本时长不足，已从头播放" : $"已切换至 {target.Version.Label}");
        }
        catch (Exception)
        {
            if (!_stopping) { Error = "切换版本失败，请返回详情重新选择。"; Close(); }
        }
        finally
        {
            _changingVersion = _switching = false;
            if (!_stopping) UpdateVersions();
        }
    }

    private PlaybackTuning CurrentTuning(MpvEngine mpv) => new(Volume.Value,
        mpv.Get("mute") is string mute ? mute == "yes" : _last?.Muted == true,
        NormalSpeed(mpv), mpv.Number("panscan"), mpv.Number("sub-scale", 1),
        _subtitlesOff, _audioLanguage, _subtitleLanguage, _captionStyle);
}
