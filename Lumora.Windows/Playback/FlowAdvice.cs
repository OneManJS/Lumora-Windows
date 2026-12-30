using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Lumora.Windows.Playback;

internal enum FlowAction { None, NormalSpeed, Hardware, Lighter, Versions, Sound, Speed }

/// <summary>只给出当前有用的一个入口。内核丢帧分类不能直接判定设备瓶颈。</summary>
internal readonly record struct FlowAdvice(FlowAction Action, string Label, string Detail)
{
    internal static FlowAdvice Suggest(PlaybackFlow flow, string? path, DecoderMode decoder, RenderProfile render,
        double speed, bool versions, bool bitstream)
    {
        if (flow.State != FlowState.Playing || flow.SlowPace == null && flow.Issue == FlowIssue.None) return default;
        if (speed > 1.01) return new(FlowAction.NormalSpeed, "恢复原速", "当前正在加速，可先回到 1.0 倍");
        if (flow.Issue == FlowIssue.Sync && flow.SlowPace == null)
            return new(FlowAction.Sound, "声音设置", "可核对音轨、输出设备和声音延迟");
        if (!render.SoftwareDisplay)
        {
            if (decoder != DecoderMode.Auto && (path == "no" || path?.EndsWith("-copy", StringComparison.Ordinal) == true))
                return new(FlowAction.Hardware, "试用硬件优先", path == "no" ? "当前为软解，显卡支持时可减轻负担" :
                    "当前为硬件回拷，可尝试直接解码");
            if (flow.Issue is FlowIssue.Render or FlowIssue.Both &&
                (render.Deband || render.Scale != ScaleMode.Fast))
                return new(FlowAction.Lighter, "减轻画质处理", render.Deband ? "使用流畅优先，同时关闭去色带" :
                    "切换为流畅优先，降低画面缩放开销");
        }
        if (versions) return new(FlowAction.Versions, "查看其他版本", "可比较不同片源的分辨率和码率");
        return bitstream || speed <= .5 ? default : new(FlowAction.Speed, "调整倍速", "可选择稍低的倍速，观察播放情况");
    }
}

internal partial class PlayerView
{
    private FlowAdvice CurrentAdvice(MpvEngine mpv)
    {
        if (!HasPicture || Room != null || _openingRoom || ControlsLocked || SwitchingAngle || _priorSpeed != null ||
            _pauseTarget == true || _seekPending || _seekTarget != null || _dragging || Looping ||
            mpv.Get("pause") == "yes" || mpv.Get("seeking") == "yes" || mpv.Get("paused-for-cache") == "yes" ||
            Flow.State != FlowState.Playing || Flow.SlowPace == null && Flow.Issue == FlowIssue.None) return default;
        return FlowAdvice.Suggest(Flow, mpv.Get("hwdec-current"), Decoder, Render, mpv.Number("speed", 1),
            Versions.Skip(1).Any(), Bitstream);
    }

    private void TryAdvice()
    {
        if (SignalSummary is not { IsVisible: true } card || !StatsPanel.IsVisible || Engine is not { } mpv ||
            !card.Relief.IsVisible || card.Advice.Action == FlowAction.None) return;
        // 展示到按下按钮之间可能已经换片、暂停或自行恢复。只执行当时向用户展示的操作。
        var advice = CurrentAdvice(mpv);
        if (card.Advice == advice)
        {
            switch (advice.Action)
            {
                case FlowAction.Hardware: ChangeDecoder(DecoderMode.Auto); break;
                case FlowAction.NormalSpeed: SetSpeed(1); Flow.Reset(); break;
                case FlowAction.Lighter: ApplyRender(Render with { Scale = ScaleMode.Fast, Deband = false }); break;
                case FlowAction.Versions: ChooseVersion(card.Relief, new RoutedEventArgs()); return;
                case FlowAction.Sound: ShowOptions(SoundTab); return;
                case FlowAction.Speed: Speed(Rate, new RoutedEventArgs()); return;
            }
        }
        _statsAt = 0;
        RefreshStats(mpv);
    }
}

internal partial class SignalOverview
{
    internal FlowAdvice Advice { get; private set; }

    private void UpdateAdvice(FlowAdvice advice)
    {
        if (Advice == advice) return;
        Advice = advice;
        Relief.Visibility = advice.Action == FlowAction.None ? Visibility.Collapsed : Visibility.Visible;
        Relief.Content = advice.Label;
        Relief.ToolTip = advice.Detail;
        AutomationProperties.SetName(Relief, advice.Label ?? "");
    }
}
