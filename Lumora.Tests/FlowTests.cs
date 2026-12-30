using System.Windows;
using System.Windows.Controls;
using Lumora.Windows;
using Lumora.Windows.Playback;

internal static partial class Program
{
    private static void FlowChecks()
    {
        Check(SignalLabels.Bitrate(128_000) == "128 kbps" && SignalLabels.Bitrate(103_125_000) == "103.13 Mbps" &&
            SignalLabels.Bitrate(double.NaN) == null && SignalLabels.Bitrate(0) == null && SignalLabels.Bitrate(-1) == null,
            "音视频码率按十进制换算，缺少样本时留空");
        var flow = new PlaybackFlow();
        var source = new PlaybackFlow.Stream("1", "1", "hevc", "d3d11va", "p010", "3840", "2160", 1, new(), DecoderMode.Auto);
        long time = 0, decode = 50, render = 20;
        double position = 4;
        void Next(long d = 0, long r = 0, double sync = 0)
        {
            flow.Record(source, new PlaybackFlow.Readout(time, position, decode += d, render += r, sync));
            time += 200;
            position += source.Speed * .2;
        }
        void Second(long d = 0, long r = 0, double sync = double.NaN)
        {
            Next(d, r, sync);
            for (int i = 1; i < 5; i++) Next(sync: sync);
        }

        Second(8, 7);
        Second(0, 1, -180);
        Check(flow.Total is { Duration: 1000, DecodeDrops: 0, RenderDrops: 1, PeakMs: 180 } &&
            flow.Issue == FlowIssue.None, "首帧抖动、历史计数与单次音画差尖峰不提示卡顿");
        Second(0, 3, 10);
        Second(0, 5, 12);
        Check(flow.Issue == FlowIssue.Render && flow.Total.RenderDrops == 9, "区分渲染丢帧和解码丢帧");
        Second(2);
        Second(6);
        Check(flow.Issue == FlowIssue.Both && flow.Total.DecodeDrops == 8, "多段内两项分别丢帧会同时提示");
        for (int i = 0; i < 4; i++) Second();
        Check(flow.Issue == FlowIssue.Decoder && flow.Total is { Duration: 6000, DecodeDrops: 8, RenderDrops: 0 } &&
            flow.History.Length == 6, "只保留最近六段，历史渲染告警自动消退");
        flow.Reset(FlowState.Paused);
        Check(flow.Total.DecodeDrops == 8 && flow.State == FlowState.Paused, "暂停后能查看最近记录");
        Second();
        Second();
        Check(flow.Issue == FlowIssue.None && flow.Total.Drops == 0 && flow.Total.PeakMs < 0,
            "恢复播放重新取基线，音画差不可用时不显示零值");
        Second(sync: 167);
        Second(sync: -155);
        Check(flow.Issue == FlowIssue.Sync, "连续出现较大的正负音画偏差时提示核对输出");
        source = source with { Speed = 2 };
        Next(20, 50);
        Check(flow.History.Length == 0 && flow.Issue == FlowIssue.None, "变速不继承旧的音画差和丢帧");
        Second();
        Second();
        source = source with { Video = "2", Codec = "h264", Path = "no" };
        Next(30, 60);
        Check(flow.Total.Duration == 0, "切视频轨后重新统计");
        Second();
        Second();
        position += 10;
        Next();
        Check(flow.Total.Duration == 0, "时间戳大幅跳变不跨段统计");
        Second();
        Second();
        decode = render = 0;
        Next();
        Check(flow.History.Length == 0, "内核计数重置后不出现负值");
        Second();
        Second(30, 30);
        flow.Reset(FlowState.Buffering);
        var card = new SignalOverview();
        card.UpdateFlow(flow, true);
        Check(card.FlowTitle.Text == "正在缓冲" && card.AdjustNetwork && card.AdjustTitle.Text.Contains("预读") &&
            flow.Total.Duration == 0, "媒体库缓冲时显示网络预读入口，不误判为解码异常");
        card.UpdateFlow(flow, false);
        Check(!card.AdjustNetwork, "本地播放不出现网络预读入口");
    }

    private static async Task CheckLiveFlowAsync(string file)
    {
        var player = new PlayerView(file) { Silent = true };
        var host = player.Standalone();
        Show(host);
        try
        {
            await Ready(player);
            await Until(() => player.Flow.Total.Duration >= 3100, "实播统计未生成");
            Click(player.InfoButton);
            await Until(() => player.SignalSummary?.FlowWindow.Text.Length > 0, "播放信息未显示近段统计");
            var card = player.SignalSummary!;
            Check(card.FlowBar.Children.Count == 6 && card.FlowDetail.Text.Contains("丢") &&
                !card.AdjustNetwork, "打开播放信息即可查看过去几秒的统计");
            Check(player.Engine!.Get("audio-codec-name") != null ||
                player.Flow.Total.PeakMs < 0 && !card.FlowDetail.Text.Contains("ms"), "纯视频没有伪造音画差数值");
            string Display(string label) => Reading(player, label).Text;
            bool audio = player.Engine.Get("audio-codec-name") != null;
            await Until(() => Display("视频码率").EndsWith("bps") &&
                (audio ? Display("音频码率").EndsWith("bps") : Display("音频码率") == "—"),
                "实播未显示片源码率或为缺失的音轨填入码率");
            Check(player.Engine.Number("video-bitrate") > 0 && (!audio || player.Engine.Number("audio-bitrate") > 0),
                $"播放信息按当前轨道显示视频 {Display("视频码率")} 与音频 {Display("音频码率")}");
            await CapturePlayer(player, "signal-live");
            Click(player.PlayButton);
            await Until(() => card.FlowTitle.Text == "已暂停", "暂停状态未刷新");
            var paused = player.Flow.Total;
            await Task.Delay(680);
            Check(paused == player.Flow.Total && paused.Duration > 0, "实播暂停后统计保持不变");
            player.Seek(24);
            await Until(() => player.LastSample is { Paused: true, Position: > 23.9 and < 24.1 }, "定位失败");
            await Until(() => card.FlowWindow.Text == "", "定位后还显示原来的播放统计");
            Click(player.PlayButton);
            await Until(() => player.Flow.Total.Duration > 0, "定位后未恢复采样");
            var old = player.Flow.Total;
            player.ChangeDecoder(DecoderMode.Software);
            await Until(() => player.Engine!.Get("hwdec-current") == "no", "软解切换未完成");
            Check(player.Flow.Total.Duration == 0 && old.Duration > 0, "切换解码器重新取样，不累计切换中的丢帧");
            await Until(() => player.Flow.Total.Duration > 0, "软解没有重新采样");
            host.Width = host.MinWidth;
            host.Height = host.MinHeight;
            await Task.Delay(320);
            Check(card.TranslatePoint(new Point(0, card.ActualHeight), player.StatsPanel).Y <=
                player.StatsPanel.ViewportHeight && card.FlowDetail.ActualWidth > 240, "最窄窗口不滚动就能查看近段统计");
            await CapturePlayer(player, "signal-live-small");
            await CheckSignalNavigationAsync(player, audio);
        }
        finally { await Close(player); }
    }
}
