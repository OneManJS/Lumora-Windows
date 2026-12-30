using System.IO;
using System.Windows.Media.Imaging;
using Lumora.Windows;
using Lumora.Windows.Playback;

internal static partial class Program
{
    private static async Task CheckActionHintsAsync(string folder)
    {
        var label = ActionHint.Label("操作{\\p1}\n\u202EABC");
        Check(label.Text == "操作｛＼p1｝ABC" && ActionHint.Label(new string('字', 512)).Text.EndsWith('…'),
            "提示中的 ASS 控制符、换行和方向字符不会变成绘图指令，超长提示限制长度");
        var player = new PlayerView(Path.Combine(folder, "回看练习.mp4")) { Silent = true };
        player.ApplySettings(new ViewerSettings(Volume: 45));
        Show(player);
        try
        {
            await Ready(player);
            var engine = player.Engine!;
            Click(player.PlayButton);
            await Until(() => player.LastSample is { Paused: true }, "画面提示测试未暂停");
            await CapturePlayer(player, "action-pause");
            await Task.Delay(850);
            var original = await RenderedPixelsAsync(engine, Path.Combine(_output, "action-idle.png"));
            int w = original.PixelWidth, h = original.PixelHeight;
            byte[] Pixels(FormatConvertedBitmap frame)
            {
                if (frame.PixelWidth != w || frame.PixelHeight != h) throw new InvalidOperationException("提示改变了视频窗口尺寸");
                var buffer = new byte[w * h * 3];
                frame.CopyPixels(buffer, w * 3, 0);
                return buffer;
            }
            var plain = Pixels(original);
            async Task<(int Inside, int Outside, int Gold)> Delta(string name)
            {
                var other = Pixels(await RenderedPixelsAsync(engine, Path.Combine(_output, name + ".png")));
                int inside = 0, outside = 0, gold = 0;
                for (int i = 0; i < other.Length; i += 3)
                {
                    int change = Math.Abs(plain[i] - other[i]) + Math.Abs(plain[i + 1] - other[i + 1]) +
                        Math.Abs(plain[i + 2] - other[i + 2]);
                    if (change < 36) continue;
                    if (i / 3 % w > w * .35 || i / 3 / w > h * .22) { outside++; continue; }
                    inside++;
                    if (other[i + 2] > 204 && other[i + 1] is > 122 and < 220 && other[i] < 156) gold++;
                }
                return (inside, outside, gold);
            }
            player.Volume.Value = 10;
            await Task.Delay(120);
            var low = await Delta("action-low");
            for (int volume = 11; volume < 78; volume++) player.Volume.Value = volume;
            await CapturePlayer(player, "action-volume");
            var high = await Delta("action-high");
            Check(low.Inside > 400 && high.Inside > 400 && low.Outside == 0 && high.Outside == 0 &&
                high.Gold > low.Gold + 100 && player.LastSample is { Paused: true, Volume: 77 },
                $"连续调节只更新左上角提示，橙色刻度像素 {low.Gold} → {high.Gold}，其他区域无明显改动");
            await Task.Delay(950);
            var after = await Delta("action-cleared");
            Check(after.Inside == 0 && after.Outside == 0, "暂停时音量提示自动消失，原画恢复");
            Click(player.Mute);
            await CapturePlayer(player, "action-mute");
            Click(player.Mute);
            player.Seek(10, true);
            await CapturePlayer(player, "action-seek");
            await Until(() => player.LastSample is { Position: > 9.5, Paused: true }, "操作反馈影响暂停定位");
            Check(engine == player.Engine && player.Error == null, "静音、音量及跳转提示保持同一播放实例");
        }
        finally { await Close(player); }
    }
}
