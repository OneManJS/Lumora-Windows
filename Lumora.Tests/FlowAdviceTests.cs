using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Lumora.Windows;
using Lumora.Windows.Playback;

internal static partial class Program
{
    private static void PaceChecks()
    {
        var flow = new PlaybackFlow();
        var source = new PlaybackFlow.Stream("1", "1", "hevc", "no", "p010", "7680", "4320",
            2, new(), DecoderMode.Software, WatchPace: true);
        int time = 0;
        double position = 0;
        void Second(double ratio)
        {
            for (int i = 0; i < 5; i++)
            {
                time += 200;
                position += .2 * source.Speed * ratio;
                flow.Record(source, new(time, position, 0, 0, double.NaN));
            }
        }
        Second(1);
        Second(.6);
        Check(flow.SlowPace == null && flow.Total.Duration == 1000, "落后一段不提示，预热时间不计入进度");
        Second(.7);
        Check(flow.SlowPace is > .649 and < .651 && flow.Issue == FlowIssue.None && flow.Total.Drops == 0,
            "按所选倍速计算实际进度，未计丢帧且音画差不可用时仍能识别偏慢");
        var fast = new RenderProfile(ScaleMode.Fast);
        FlowAction Offer(DecoderMode mode = DecoderMode.Auto, double rate = 1, bool versions = false,
            bool bitstream = false, RenderProfile? render = null) =>
            FlowAdvice.Suggest(flow, "no", mode, render ?? fast, rate, versions, bitstream).Action;
        Check(Offer(DecoderMode.Software, 2) == FlowAction.NormalSpeed &&
            Offer(DecoderMode.Software) == FlowAction.Hardware &&
            Offer(DecoderMode.CopyBack) == FlowAction.Hardware &&
            Offer(versions: true) == FlowAction.Versions && Offer() == FlowAction.Speed,
            "恢复原速、尝试硬解、比较版本和倍速菜单按当前状态选择");
        Check(Offer(bitstream: true) == FlowAction.None && Offer(rate: .5) == FlowAction.None &&
            Offer(DecoderMode.Software, render: new RenderProfile(Backend: DisplayBackend.Warp)) != FlowAction.Hardware,
            "不建议直通和最低速用户继续降速，WARP 不建议硬解");
        var card = new SignalOverview();
        card.UpdateFlow(flow, false, FlowAdvice.Suggest(flow, "no", DecoderMode.Software, fast, 1, false, false));
        Check(card.FlowTitle.Text.Contains("65") && card.Advice.Action == FlowAction.Hardware &&
            ((Border)card.FlowBar.Children[^1]).ToolTip?.ToString()?.Contains("70") == true &&
            !card.FlowDetail.Text.Contains("ms"), "播放信息标明近两段的进度比例，分段显示实际数据，纯视频无音画差");
        Second(1);
        Check(flow.SlowPace == null && Offer() == FlowAction.None, "恢复正常后进度建议消退");
        Second(0);
        Second(0);
        Check(flow.SlowPace == 0, "连续播放时读到相同时间不报告顺畅");
        flow.Reset(FlowState.Paused);
        Check(Offer() == FlowAction.None && flow.History.Length > 0, "暂停保留分段统计，取消处理建议");
        source = source with { WatchPace = false };
        for (int n = 0; n < 5; n++) Second(.1);
        Check(flow.SlowPace == null && double.IsNaN(flow.History[^1].Pace), "低帧率和不可测场景没有虚构的进度比例");
        source = source with { WatchPace = true };
        for (int n = 0; n < 4; n++) Second(.84);
        Check(flow.SlowPace == null, "连续轻微波动不满足进度偏慢条件");
        Second(.6);
        time += 2000;
        Second(.6);
        Check(flow.SlowPace == null && flow.History.Length == 0, "长时间无采样后重新取基线");
    }

    private static async Task CheckFlowAdviceAsync(string file)
    {
        var player = new PlayerView(new LocalSelection([file, file])) { Silent = true };
        var settings = new ViewerSettings(Decoder: DecoderMode.Software, Render: new RenderProfile(ScaleMode.Detail,
            FieldMode.Off, Deband: true));
        player.ApplySettings(settings);
        var host = player.Standalone();
        host.Width = host.MinWidth;
        host.Height = host.MinHeight;
        Show(host);
        try
        {
            await Ready(player);
            var engine = player.Engine!;
            await Until(() => player.LastSample?.Position > 1 && engine.Get("hwdec-current") == "no", "软解未就绪");
            // 注入可重复的统计样本。按钮操作、解码器和画面仍使用真实播放会话。
            SignalOverview Inject(bool sync = false)
            {
                if (player.StatsPanel.IsVisible) Click(player.InfoButton);
                var flow = player.Flow;
                flow.Reset();
                var stream = new PlaybackFlow.Stream("1", "1", "h264", engine.Get("hwdec-current"),
                    "nv12", "1280", "720", engine.Number("speed", 1), player.Render, player.Decoder, WatchPace: true);
                for (int n = 0; n <= 16; n++)
                    flow.Record(stream, new(200 * n, n * .2 * stream.Speed, 0, sync ? 0 : n, sync ? 175 : 1));
                Click(player.InfoButton);
                host.UpdateLayout();
                return player.SignalSummary!;
            }
            var card = Inject();
            Check(card.Advice.Action == FlowAction.Hardware && card.Relief.IsVisible &&
                card.Relief.TranslatePoint(new Point(0, card.Relief.ActualHeight), player.StatsPanel).Y <=
                    player.StatsPanel.ViewportHeight, "最小窗口不滚动即可看到本次建议，未点击时仍保持软解");
            player.Flow.Reset();
            Click(card.Relief);
            Check(player.Decoder == DecoderMode.Software && !card.Relief.IsVisible,
                "点击前已恢复正常，旧按钮不会改变解码方式");
            card = Inject();
            Click(player.PlayButton);
            Click(card.Relief);
            await Until(() => player.LastSample is { Paused: true }, "暂停未生效");
            Check(player.Decoder == DecoderMode.Software && !card.Relief.IsVisible, "暂停命令到达前后都不能触发旧建议");
            Click(player.PlayButton);
            await Until(() => player.LastSample is { Paused: false }, "未恢复播放");
            card = Inject();
            double before = player.LastSample!.Position;
            Click(card.Relief);
            await Until(() => player.Decoder == DecoderMode.Auto && engine.Get("hwdec") == MpvEngine.DecoderOption(DecoderMode.Auto) &&
                engine.Get("hwdec-current") != null && player.LastSample!.Position > before + .45, "启用硬件优先后进度未继续");
            Check(!PlayerView.MissingVideoFrame(engine) && player.Engine == engine && !card.Relief.IsVisible,
                "点击建议后仍在原会话播放，解码器已重配且旧建议消失");
            card = Inject();
            Check(card.Advice.Action == FlowAction.Lighter, "硬件优先时出现持续渲染丢帧，建议减轻画质处理");
            Click(card.Relief);
            await Until(() => engine.Get("scale") == "bilinear" && engine.Get("deband") == "no", "流畅优先未应用");
            Check(player.Render == new RenderProfile(ScaleMode.Fast, FieldMode.Off) && settings.Render.Deband &&
                settings.Decoder == DecoderMode.Software, "减轻画质处理保留去隔行和已保存偏好");
            card = Inject();
            Check(card.Advice.Action == FlowAction.Speed, "已在流畅档不重复推荐相同选项");
            Click(card.Relief);
            Check(player.ActiveMenu?.IsOpen == true && engine.Number("speed") == 1, "打开倍速菜单不自动改变播放速度");
            player.ActiveMenu!.IsOpen = false;
            SendKey(player, Key.OemCloseBrackets);
            await Until(() => player.LastSample?.Rate > 1, "测试倍速没有提高");
            card = Inject();
            Check(card.Advice.Action == FlowAction.NormalSpeed, "加速时先提供恢复原速");
            Click(card.Relief);
            await Until(() => player.LastSample?.Rate == 1, "恢复原速未生效");
            card = Inject(true);
            Click(card.Relief);
            Check(player.OptionsPanel.IsVisible && !player.StatsPanel.IsVisible && player.SoundTab.IsVisible,
                "只有音画差时转到声音设置，不自动改画质");
            card = Inject();
            Click(player.NextItemButton);
            Click(card.Relief);
            await Until(() => player.FileIndex == 1 && player.LastSample != null, "建议显示期间换片未完成");
            Check(player.ActiveMenu?.IsOpen != true && player.Flow.Total.Duration == 0 && player.Engine != engine,
                "切换文件后不能触发前一文件的建议");
        }
        finally { await Close(player); }
    }
}
