using System.IO;
using System.Windows;
using System.Windows.Controls;
using Lumora.Windows.Playback;

internal static partial class Program
{
    private static async Task CheckDrawerAsync(PlayerView player)
    {
        var engine = player.Engine!;
        var handle = player.Video.Handle;
        Button Action(string name)
        {
            IEnumerable<Button> Buttons(UIElement row) => row is Button command ? [command] :
                row is Panel panel ? panel.Children.OfType<Button>() : [];
            return player.OptionRows.Children.Cast<UIElement>().SelectMany(Buttons)
                .Single(b => b.IsVisible && b.Tag?.ToString() == name);
        }
        Click(player.More);
        await Observe(() => player.OptionsPanel.IsVisible && player.LiveSignal.Text.Length > 0, "播放设置面板未显示");
        await CapturePlayer(player, "options-picture");
        Click(Action("软件解码"));
        await Observe(() => engine.Get("hwdec") == "no", "软件解码设置未到达内核");
        Click(Action("硬件优先"));
        await Observe(() => engine.Get("hwdec") == MpvEngine.DecoderOption(DecoderMode.Auto), "未还原自动硬解");
        Click(Action("SDR 屏幕"));
        await Observe(() => engine.Get("target-trc") == "srgb", "SDR 设置未到达内核");
        Click(Action("跟随显示器"));
        await Observe(() => engine.Get("target-trc") == "auto", "未还原自动色彩");
        Click(Action("裁切铺满"));
        await Observe(() => engine.Number("panscan") == 1, "画面裁切未生效");
        Click(Action("适应窗口"));
        Click(Action("大缓存"));
        await Observe(() => engine.Number("cache-secs") == 180 && engine.Number("demuxer-max-bytes") == 320 * 1048576 &&
            engine.Number("demuxer-max-back-bytes") == 64 * 1048576 && engine.Number("cache-pause-wait") == 2.5,
            "未切换为大缓存");
        Click(Action("省流量"));
        await Observe(() => engine.Number("cache-secs") == 15 && engine.Number("demuxer-max-bytes") == 32 * 1048576 &&
            engine.Number("demuxer-max-back-bytes") == 8 * 1048576, "未切换为短预读");
        Click(Action("均衡"));
        await Observe(() => engine.Number("cache-secs") == 90 && engine.Number("demuxer-max-bytes") == 128 * 1048576,
            "未恢复均衡缓存");
        Check(engine.Get("cache-on-disk") == "no" && engine.Get("cache-pause-initial") == "no" &&
            engine == player.Engine && player.Video.Handle == handle, "播放中切换网络预读，不落盘、不强制首帧等待且保持同一内核");
        Click(player.SoundTab);
        Click(Action("双声道"));
        await Observe(() => engine.Get("audio-channels") == "stereo" && engine.Get("aid") != "no", "双声道未生效");
        Click(Action("提前"));
        await Observe(() => Math.Abs(engine.Number("audio-delay") + .1) < .001, "声音偏移未生效");
        Click(Action("audio-delay"));
        await Observe(() => engine.Number("audio-delay") == 0, "声音偏移无法重置");
        Click(Action("自动 PCM"));
        await Observe(() => engine.Get("audio-channels") == "auto-safe" && engine.Get("aid") != "no", "自动声道未还原");
        await Task.Delay(980);
        await CapturePlayer(player, "options-audio");
        Click(player.CaptionTab);
        Click(Action("放大"));
        Click(Action("放大"));
        Click(Action("延后"));
        Click(Action("上移"));
        await Observe(() => Math.Abs(engine.Number("sub-scale") - 1.2) < .01 &&
            Math.Abs(engine.Number("sub-delay") - .1) < .01 && engine.Number("sub-pos") == 98,
            "连续增大字幕、调整时间与位置未生效");
        var temp = Directory.CreateTempSubdirectory("lumora-caption-");
        var file = Path.Combine(temp.FullName, "山海之间 · 简体中文.srt");
        try
        {
            await File.WriteAllTextAsync(file, "1\n00:00:00,000 --> 00:01:25,000\n夜色落在山海之间。\n");
            Check(player.AddLocalSubtitle(file) && !player.AddLocalSubtitle(file + ".mp4"), "只将字幕文件交给当前播放器");
            await Observe(() => engine.Tracks("sub").Any(t => t.Selected && t.ExternalFile == file),
                "本地字幕未选中");
            await Task.Delay(850);
            await CapturePlayer(player, "options-captions");
            Click(Action("关闭字幕"));
            await Observe(() => engine.Get("sid") == "no", "字幕未关闭");
        }
        finally { File.Delete(file); temp.Delete(); }
        foreach (var key in new[] { "sub-scale", "sub-delay", "sub-pos" }) Click(Action(key));
        await Observe(() => engine.Number("sub-scale") == 1 && engine.Number("sub-delay") == 0 &&
            engine.Number("sub-pos") == 100, "字幕重置失败");
        Click(player.KeysTab);
        Check(player.OptionRows.Children.Count > 8 && engine == player.Engine && player.Video.Handle == handle,
            "画面、声音、字幕设置和操作说明共用播放窗口，连续调节不丢步");
        Click(player.InfoButton);
        Check(player.StatsPanel.IsVisible && !player.OptionsPanel.IsVisible, "播放设置切换到信号信息");
        Click(player.More);
        Click(player.PartyButton);
        Check(player.RoomView.IsVisible && !player.OptionsPanel.IsVisible, "一起看和设置互不覆盖");
        Click(player.More);
        Click(player.EpisodeButton);
        Check(player.EpisodePanel.IsVisible && !player.OptionsPanel.IsVisible, "选集和设置互不覆盖");
        Click(player.EpisodeButton);
    }
}
