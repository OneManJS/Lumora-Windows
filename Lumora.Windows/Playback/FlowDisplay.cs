using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Lumora.Windows.Playback;

internal partial class PlayerView
{
    internal PlaybackFlow Flow { get; } = new();

    private string PlaybackSignal()
    {
        if (Flow.State != FlowState.Playing || StatsPanel.IsVisible || Room != null || _openingRoom ||
            _priorSpeed != null || Looping) return _codec;
        string? message = Flow.SlowPace.HasValue ? "进度偏慢" : Flow.Issue switch
        {
            FlowIssue.Sync => "音画差偏大",
            FlowIssue.Render or FlowIssue.Decoder or FlowIssue.Both => "近期丢帧偏多",
            _ => null
        };
        if (message == null) return _codec;
        return Info.MaxWidth >= 150 ? message + "   ·   按 I 查看" : message;
    }

    private void SampleFlow(MpvEngine mpv, double position, bool paused, bool buffering)
    {
        var now = Environment.TickCount64;
        var before = (Flow.State, Flow.Issue, Slow: Flow.SlowPace.HasValue);
        bool locating = _seekPending || _dragging || SwitchingAngle || mpv.Get("seeking") == "yes";
        bool continuous = !locating && !paused && !buffering && _pauseTarget == null && _seekTarget == null &&
            !Looping && Room == null && !_openingRoom;
        if (!continuous) mpv.Transport?.Gap.Reset();
        if (locating) Flow.Reset(FlowState.Seeking);
        else if (_pauseTarget ?? paused) Flow.Reset(FlowState.Paused);
        else if (buffering) Flow.Reset(FlowState.Buffering);
        else if (Flow.ReadyToRead(now) || mpv.Transport?.Gap.Checking == true)
        {
            // 只读现有的属性订阅缓存，不为统计打开新定时器或同步请求内核。
            var source = new PlaybackFlow.Stream(mpv.Get("vid"), mpv.Get("aid"), mpv.Get("video-format"),
                mpv.Get("hwdec-current"), mpv.Get("video-params/hw-pixelformat") ?? mpv.Get("video-params/pixelformat"),
                mpv.Get("width"), mpv.Get("height"), mpv.Number("speed", 1), Render, Decoder,
                mpv.Get("video-params/gamma"), mpv.Get("video-params/primaries"),
                continuous && _priorSpeed == null && mpv.Number("container-fps") >= 8 && mpv.Number("width") > 0);
            if (continuous) mpv.Transport?.Watch(mpv, source, position, now);
            Flow.Record(source, new PlaybackFlow.Readout(now, position, (long)mpv.Number("decoder-frame-drop-count", -1),
                (long)mpv.Number("frame-drop-count", -1), mpv.Get("audio-out-params/format") == null ?
                    double.NaN : mpv.Number("avsync", double.NaN) * 1000));
        }
        if ((Flow.State, Flow.Issue, Flow.SlowPace.HasValue) != before) _statsAt = 0;
    }

    private void AdjustSignal()
    {
        if (!StatsPanel.IsVisible || SignalSummary == null || ControlsLocked) return;
        if (!SignalSummary.AdjustNetwork || _client == null) { OpenDecoderSettings(); return; }
        OpenNetworkSettings();
    }

    private void OpenNetworkSettings()
    {
        ShowOptions(PictureTab);
        var anchor = OptionRows.Children.OfType<TextBlock>().FirstOrDefault(t => Equals(t.Tag, nameof(NetworkOptions)));
        if (anchor != null) ScrollToOption(anchor);
    }
}

internal partial class SignalOverview
{
    private static readonly SolidColorBrush Idle = new(Color.FromRgb(60, 65, 79));
    private static readonly SolidColorBrush Warning = new(Color.FromRgb(255, 186, 109));
    internal bool AdjustNetwork { get; private set; }

    internal void UpdateFlow(PlaybackFlow flow, bool remote, FlowAdvice advice = default)
    {
        UpdateAdvice(advice);
        var recent = flow.Total;
        bool buffering = flow.State == FlowState.Buffering, paused = flow.State == FlowState.Paused;
        AdjustNetwork = buffering && remote;
        AdjustTitle.Text = AdjustNetwork ? "调整预读" : "调整解码";
        Adjust.ToolTip = AdjustNetwork ? "打开网络预读设置" : "调整视频解码和画质处理";
        System.Windows.Automation.AutomationProperties.SetName(Adjust, AdjustTitle.Text);
        string status = flow.State switch
        {
            FlowState.Buffering => "正在缓冲",
            FlowState.Seeking => "正在定位",
            FlowState.Paused => "已暂停",
            FlowState.Collecting => "正在采样",
            _ when flow.SlowPace is double pace => $"进度仅达预期的 {pace:P0}",
            _ => flow.Issue switch
            {
                FlowIssue.Decoder => "解码丢帧偏多",
                FlowIssue.Render => "渲染丢帧偏多",
                FlowIssue.Both => "解码和渲染均有丢帧",
                FlowIssue.Sync => "音画差偏大",
                _ => recent.Drops == 0 ? "未见丢帧" : "有丢帧"
            }
        };
        bool warn = buffering || flow.Issue != FlowIssue.None || flow.SlowPace != null;
        FlowTitle.Text = status;
        FlowTitle.Foreground = warn ? Warning : paused || recent.Duration == 0 ? Software : Hardware;
        string detail = flow.State switch
        {
            FlowState.Buffering when remote => "可调整预读或尝试较低码率版本",
            FlowState.Buffering => "正在等待更多数据",
            FlowState.Seeking => "定位完成后重新统计",
            FlowState.Paused when recent.Duration == 0 => "继续播放后显示最近的变化",
            FlowState.Collecting => "连续播放后显示最近的变化",
            _ when advice.Action != FlowAction.None => advice.Detail,
            _ when !paused && flow.SlowPace != null => "最近两段进度持续落后于所选倍速",
            _ => $"解码丢 {recent.DecodeDrops}   ·   渲染丢 {recent.RenderDrops}" +
                (recent.PeakMs >= 0 ? $"   ·   音画差峰值 {recent.PeakMs:0} ms" : "")
        };
        FlowWindow.Text = recent.Duration > 0 ? $"最近 {recent.Duration / 1000d:0.#} 秒" : "";
        FlowTitle.ToolTip = !paused && flow.SlowPace != null ?
            "最近连续两段实际前进的时长，除以按所选倍速应前进的时长。这个比例不代表屏幕帧率。" : null;
        FlowDetail.Text = detail;
        FlowDetail.ToolTip = recent.Duration <= 0 ? detail :
            $"近段解码丢帧 {recent.DecodeDrops}，渲染丢帧 {recent.RenderDrops}" +
            (recent.PeakMs >= 0 ? $"，音画差绝对值采样峰值 {recent.PeakMs:0.##} ms。" : "。") +
            "\n上方为内核累计帧数。暂停保留统计，定位、切轨及变速后重新采样。";
        while (FlowBar.Children.Count < PlaybackFlow.Capacity)
            FlowBar.Children.Add(new Border { CornerRadius = new CornerRadius(2), Margin = new Thickness(1, 0, 1, 0) });
        var periods = flow.History;
        for (int i = 0; i < PlaybackFlow.Capacity; i++)
        {
            var bar = (Border)FlowBar.Children[i];
            int index = i - (PlaybackFlow.Capacity - periods.Length);
            if (index < 0) { bar.Background = Idle; bar.ToolTip = null; continue; }
            var period = periods[index];
            bar.Background = period.Drops >= 2 || period.PeakMs >= 150 || period.Pace < .8 ?
                Warning : period.Drops > 0 ? Software : Hardware;
            bar.ToolTip = $"第 {index + 1} 段   ·   {period.Duration / 1000d:0.##} 秒" +
                $"\n解码丢 {period.DecodeDrops} 帧   ·   渲染丢 {period.RenderDrops} 帧" +
                (period.PeakMs >= 0 ? $"\n音画差峰值 {period.PeakMs:0.##} ms" : "") +
                (double.IsFinite(period.Pace) ? $"\n实际进度为预期的 {period.Pace:P0}" : "");
        }
    }
}
