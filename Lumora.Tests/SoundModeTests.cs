using System.Diagnostics;
using System.IO;
using System.Windows.Controls;
using Lumora.Windows;
using Lumora.Windows.Playback;

internal static partial class Program
{
    private static async Task SoundModeTestsAsync(string folder)
    {
        var temp = Directory.CreateTempSubdirectory("lumora-audio-");
        try
        {
            await Task.Run(() => SoundProbe.CheckLevels(temp.FullName));
            var config = Path.Combine(temp.FullName, "viewer.json");
            File.WriteAllText(config, """{"Volume":48}""");
            Check(ViewerSettings.Read(config) is { Volume: 48, Sound: SoundMode.Original }, "旧偏好默认保持原声");
            File.WriteAllText(config, """{"Volume":48,"Sound":888}""");
            Check(ViewerSettings.Read(config) is { Volume: 48, Sound: SoundMode.Original }, "未知声音效果不影响原有音量");
            var main = new MainWindow(Path.Combine(temp.FullName, "windows.json"));
            Show(main);
            try
            {
                Click(main.Welcome.LocalSettings);
                var page = (SettingsPane)main.GuestPanel.Content;
                Click(page.Picture);
                var button = page.EffectChoice;
                await Until(() => button.IsVisible, "声音偏好入口未显示");
                Click(button);
                ClickEntry(button.ContextMenu, "夜间模式");
                button.ContextMenu.IsOpen = false;
                await Task.Delay(150);
                Capture(main, "sound-settings");
                Click(page.Save);
            }
            finally { main.Close(); }
            var settings = ViewerSettings.Read(config);
            Check(settings is { Sound: SoundMode.Night, Volume: 48 }, "本机设置可独立保存默认声音效果");
            var file = Path.Combine(folder, "HEVC10-High.mkv");
            var tracks = Path.Combine(temp.FullName, "双音轨测试.mkv");
            var ffmpeg = new ProcessStartInfo("ffmpeg") { UseShellExecute = false, CreateNoWindow = true };
            foreach (string arg in new[] { "-nostdin", "-v", "error", "-i", file, "-t", "15", "-map", "0:v:0",
                "-map", "0:a:0", "-map", "0:a:0", "-c", "copy", "-metadata:s:a:0", "title=对白一",
                "-metadata:s:a:1", "title=对白二", tracks }) ffmpeg.ArgumentList.Add(arg);
            using var mux = Process.Start(ffmpeg)!;
            await mux.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(35));
            if (mux.ExitCode != 0) throw new InvalidOperationException("生成双音轨样片失败");
            var player = new PlayerView(new LocalSelection([tracks, file])) { Silent = true };
            player.ApplySettings(settings with { Audio = AudioMode.Multichannel });
            Show(player);
            try
            {
                await Ready(player);
                var mpv = player.Engine!;
                string? Filter() => player.Engine?.Get("af");
                await Until(() => mpv.Get("audio-out-params/channel-count") == "6", "多声道输出没有就绪");
                Check(Filter()?.Contains("acompressor") == true && mpv.Get("current-ao") == "null",
                    "开播应用夜间模式，保留 5.1 声道，输出至测试空设备");
                Click(player.More);
                Click(player.SoundTab);
                Button Effect(string name) => player.OptionRows.Children.OfType<Panel>()
                    .SelectMany(row => row.Children.OfType<Button>()).Single(b => b.Tag as string == name);
                await Until(() => Effect("对白清晰").IsVisible && Effect("原声").IsEnabled, "播放中没有可用的声音效果按钮");
                Click(Effect("对白清晰"));
                await Until(() => Filter()?.Contains("equalizer") == true, "播放中开启对白效果失败");
                var at = player.LastSample!.Position;
                await Until(() => player.LastSample!.Position > at + .2, "切换效果后进度没有继续");
                var other = mpv.Tracks("audio").Single(t => !t.Selected);
                player.SelectAudio(other);
                await Until(() => mpv.Get("aid") == other.Id && mpv.Get("audio-out-params/channel-count") == "6",
                    "换音轨后未恢复多声道");
                Check(player.Engine == mpv && player.LastSample is { Paused: false, Volume: 48 } &&
                    Filter()?.Contains("equalizer") == true, "不重开内核，换音轨保留对白效果、音量和播放状态");
                Click(player.PlayButton);
                await Until(() => player.LastSample?.Paused == true, "等待暂停");
                var paused = player.LastSample!.Position;
                await Task.Delay(950);
                await CapturePlayer(player, "sound-dialogue");
                for (int i = 0; i < 3; i++)
                {
                    Click(Effect("夜间模式"));
                    Click(Effect("对白清晰"));
                }
                Click(Effect("原声"));
                await Until(() => Filter() == "", "未清除声音效果");
                Check(player.Output.Sound == SoundMode.Original && player.LastSample!.Paused &&
                    Math.Abs(player.LastSample.Position - paused) < .06, "快速连点以最后一次选择为准，还原不丢失暂停位置");
                Click(Effect("夜间模式"));
                await Until(() => Filter()?.Contains("acompressor") == true, "切到夜间模式失败");
                Click(player.PlayButton);
                await Until(() => player.LastSample?.Paused == false, "未恢复播放");
                player.ChangeOutput(AudioMode.Hdmi);
                await Until(() => player.Bitstream && !Effect("原声").IsEnabled, "切换直通未关闭声音处理");
                Check(Filter() == "" && player.Output.Sound == SoundMode.Night && player.Output.ActiveSound == SoundMode.Original,
                    "切到 HDMI 时卸载滤镜且记住最后选择");
                player.RestorePcm("恢复测试声音");
                await Until(() => !player.Bitstream && Filter()?.Contains("acompressor") == true && Effect("原声").IsEnabled,
                    "从直通恢复 PCM 未重启夜间模式");
                Check(mpv.Get("audio-exclusive") == "no" && player.Engine == mpv, "恢复本机处理后保留原内核");
                var old = Effect("对白清晰");
                Click(player.NextItemButton);
                await Until(() => player.FileIndex == 1 && player.LastSample is { Paused: false }, "连播换片未成功");
                Click(old);
                await Task.Delay(320);
                Check(Filter()?.Contains("acompressor") == true && player.Output.Sound == SoundMode.Night &&
                    player.LastSample?.Volume == 48, "新视频沿用所选效果，旧按钮不可再改动新视频");
            }
            finally { await Close(player); }
        }
        finally { temp.Delete(true); }
    }
}
