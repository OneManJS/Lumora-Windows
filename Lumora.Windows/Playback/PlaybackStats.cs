using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Lumora.Windows.Playback;

internal partial class PlayerView
{
    private readonly Dictionary<string, TextBlock> _stats = [];
    private long _statsAt;
    private int _shownSignal;

    private void RefreshSignal(MpvEngine engine)
    {
        if (_shownSignal == engine.PictureRevision) return;
        _shownSignal = engine.PictureRevision;
        _statsAt = _optionsAt = _nextCodecCheck = 0;
        RefreshQuality();
    }
    internal SignalOverview? SignalSummary { get; private set; }

    private void ShowSidePanel(bool episodes)
    {
        if (IsMini) SetMini(false);
        _panelRevision++;
        HideOptions();
        RoomView.Visibility = Visibility.Collapsed;
        SidePanel.Width = 344;
        Controls.Visibility = SidePanel.Visibility = Visibility.Visible;
        Cursor = null;
        PanelTitle.Text = episodes ? "选集" : "播放信息";
        EpisodePanel.Visibility = episodes ? Visibility.Visible : Visibility.Collapsed;
        StatsPanel.Visibility = episodes ? Visibility.Collapsed : Visibility.Visible;
        InfoButton.Background = !episodes ? (Brush)FindResource("Panel") : Brushes.Transparent;
        EpisodeButton.Foreground = episodes ? (Brush)FindResource("Accent") : Brushes.White;
    }

    private void HideSidePanel(object sender, RoutedEventArgs e)
    {
        _panelRevision++;
        HideOptions();
        SidePanel.Visibility = Visibility.Collapsed;
        RoomView.Visibility = Visibility.Collapsed;
        if (RoomView.Draft.IsKeyboardFocusWithin) Focus();
        InfoButton.Background = Brushes.Transparent;
        EpisodeButton.Foreground = Brushes.White;
        _lastMove = Environment.TickCount64;
    }

    private void ToggleStats(object sender, RoutedEventArgs e)
    {
        if (StatsPanel.IsVisible) { HideSidePanel(sender, e); return; }
        ShowSidePanel(false);
        StatsPanel.ScrollToTop();
        if (_signalAnchors.Count != 0) MarkSignalLink(_signalAnchors[0].Button);
        _statsAt = 0;
        if (Engine != null) RefreshStats(Engine);
    }

    private void RefreshStats(MpvEngine mpv)
    {
        if (!StatsPanel.IsVisible || Environment.TickCount64 < _statsAt) return;
        _statsAt = Environment.TickCount64 + 1000;
        if (_stats.Count == 0) BuildSignalSections();
        SignalSummary!.Update(mpv, _target, Decoder, Render);
        SignalSummary.UpdateFlow(Flow, _client != null, CurrentAdvice(mpv));
        HdrStats(mpv);
        void Set(string key, string? value) => _stats[key].Text = string.IsNullOrWhiteSpace(value) ? "—" : value;
        string? Amount(string property, double scale, string suffix)
        {
            var value = mpv.Number(property, double.NaN);
            return double.IsFinite(value) ? $"{value * scale:0.###} {suffix}" : null;
        }
        var codec = mpv.Get("video-format");
        var hw = mpv.Get("hwdec-current");
        var vvc = mpv.LegacyVvc && codec == "vvc" ? " · 旧版 MKV 兼容" : "";
        Set("画面", codec == null ? null : $"{mpv.Get("width")} × {mpv.Get("height")}  {SignalOverview.CodecName(codec)}{vvc}");
        Set("标称帧率", Amount("container-fps", 1, "fps"));
        Set("视频码率", codec == null ? null : SignalLabels.Bitrate(mpv.Number("video-bitrate")));
        Set("解码路径", codec == null || hw == null ? null : hw == "no" ? "软件解码" : hw.ToUpperInvariant());
        Set("软解线程", codec == null ? null : DecoderThreadPolicy.Description(mpv.RequestedThreads, hw));
        Set("缩放画质", RenderProfile.Name(Render.Scale));
        Set("去隔行", RenderProfile.Name(Render.Fields));
        Set("去色带", Render.Deband ? "开启" : "关闭");
        Set("像素格式", mpv.Get("video-params/hw-pixelformat") ?? mpv.Get("video-params/pixelformat"));
        Set("色域", mpv.Get("video-params/primaries")?.ToUpperInvariant());
        Set("传递函数", mpv.Get("video-params/gamma")?.ToUpperInvariant());
        Set("输出目标", string.Join(" · ", new[] { mpv.Get("video-target-params/primaries")?.ToUpperInvariant(),
            mpv.Get("video-target-params/gamma")?.ToUpperInvariant() }.Where(v => v != null)));
        var audio = mpv.Get("audio-codec-name");
        _audioGroup!.Note(audio != null ? null : mpv.TrackData.Any(t => t.GetValueOrDefault("type") == "audio") ?
            "当前未启用音轨" : "当前片源未检测到音轨");
        Set("编码", SignalLabels.Audio(audio));
        Set("音频码率", audio == null ? null : SignalLabels.Bitrate(mpv.Number("audio-bitrate")));
        Set("实际输出", SignalLabels.AudioOut(mpv));
        Set("输出声道", mpv.Get("audio-out-params/hr-channels") ?? mpv.Get("audio-out-params/channel-count"));
        Set("声音效果", mpv.Get("audio-out-params/format") == null ? null :
            Output.Passthrough || Bitstream ? "直通模式 · 停用" : SoundEffects.Name(Output.ActiveSound));
        Set("声道", mpv.Get("audio-params/hr-channels") ?? mpv.Get("audio-params/channel-count"));
        Set("采样率", Amount("audio-params/samplerate", .001, "kHz"));
        Set("视频输出", mpv.Get("current-vo"));
        if (_client != null)
        {
            Set("播放版本", _target?.Version?.Label);
            Set("读取方式", _relay?.Stage == Server.StreamStage.Redirecting ? "网盘直链 · 按需解析" : "服务器直放");
            Set("分段暂存", _client.Videos.CapacityMiB == 0 ? "已关闭" :
                _client.Videos.Current?.Available != true ? "临时目录不可用" :
                _relay?.Cacheable == true ? $"已启用 · {_client.Videos.CapacityMiB} MiB" : "仅内存预读");
            var reused = _relay?.ReusedBytes ?? 0;
            Set("本次复用", reused >= 1048576 ? $"{reused / 1048576d:0.0} MiB" : $"{reused / 1024d:0.#} KiB");
            Set("自动换链", $"{_relay?.Refreshes ?? 0} 次");
            Set("直放续读", $"{_relay?.Resumes ?? 0} 次");
            Set("缓冲等待", $"{WaitStats.Count} 次 · {WaitStats.Total / 1000d:0.0} 秒");
            Set("开播预读", _prebufferReport);
            Set("读取速度", ReadSpeed(mpv));
            Set("已缓冲", Amount("demuxer-cache-duration", 1, "秒"));
            Set("预读上限", $"{Amount("cache-secs", 1, "秒")} / {Amount("demuxer-max-bytes", 1d / 1048576, "MiB")}");
            Set("回看上限", Amount("demuxer-max-back-bytes", 1d / 1048576, "MiB"));
            ShowCacheSample(mpv.Cache);
            mpv.RequestCache();
        }
        Set("呈现偏好", RenderProfile.Name(Render.Backend));
        Set("音画差值", Amount("avsync", 1000, "ms"));
    }

    private void ShowCacheSample(MpvEngine.CacheSample? sample)
    {
        if (!StatsPanel.IsVisible || !_stats.ContainsKey("前向数据")) return;
        static string Size(long? bytes) => bytes is long length ? $"{length / 1048576d:0.0} MiB" : "—";
        _stats["前向数据"].Text = Size(sample?.ForwardBytes);
        _stats["内核缓存"].Text = Size(sample?.TotalBytes);
        _stats["可回看"].Text = sample?.RewindSeconds is double seconds ? $"约 {seconds:0.#} 秒" : "—";
    }
}
