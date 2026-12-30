using System.IO;
using Lumora.Windows;
using Lumora.Windows.Playback;
using Lumora.Windows.Server;

internal static partial class Program
{
    private static async Task ProfileTestsAsync(string folder)
    {
        var profile = new OutputProfile(PictureMode.Automatic, AudioMode.Hdmi);
        Check(profile.ForPlayback(1, false).Passthrough && !profile.ForPlayback(1, true).Passthrough &&
            !profile.ForPlayback(1.25, false).Passthrough && new OutputProfile().Codecs == "",
            "默认关闭直通，变速和一起看使用本机 PCM");
        Check(SignalLabels.Audio("eac3") == "Dolby Digital Plus" &&
              SignalLabels.Audio("truehd") == "Dolby TrueHD" &&
              SignalLabels.Audio("eac3", "Atmos")!.Contains("Atmos 标记") &&
              SignalLabels.Audio("aac", "Atmos") == "AAC", "区分杜比音频和对象音频标签");
        var track = new MediaTrack(0, "Video", false, null, "hevc",
            ExtendedVideoType: "DolbyVision", DvProfile: 8, DvLevel: 6, DvBlSignalCompatibilityId: 1);
        Check(SignalLabels.Range(track) == "杜比视界 P8.1 L6" &&
            SignalLabels.Range(track with { DvBlSignalCompatibilityId = null }) == "杜比视界 P8 L6",
            "只有提供基础层兼容信息时才标记 P8.1");
        string file = File.Exists(Path.Combine(folder, "HEVC10-DV81.mp4")) ? "HEVC10-DV81.mp4" : "HEVC10-HDR10.mkv";
        foreach (var (pic, audio, sample) in new[]
        {
            (PictureMode.Sdr, AudioMode.Stereo, file),
            (PictureMode.Automatic, AudioMode.Multichannel, "HEVC.mkv"),
            (PictureMode.Automatic, AudioMode.Optical, "MPEG2i.ts"),
            (PictureMode.Automatic, AudioMode.Hdmi, file),
            (PictureMode.Automatic, AudioMode.Hdmi, "HEVC.mkv"),
            (PictureMode.Automatic, AudioMode.Hdmi, "AVC-10.mkv")
        })
        {
            var player = new PlayerView(Path.Combine(folder, sample)) { Silent = true };
            player.ApplySettings(new ViewerSettings(Picture: pic, Audio: audio));
            Show(player);
            try
            {
                await Ready(player);
                var mpv = player.Engine!;
                await Until(() => mpv.Get("audio-out-params/format") != null &&
                    mpv.Get("video-target-params/gamma") != null, "未能读取实际输出", 2800);
                var target = mpv.Get("video-target-params/gamma");
                var channels = mpv.Get("audio-out-params/channel-count");
                var actual = SignalLabels.AudioOut(mpv);
                Check(mpv.Get("current-ao") == "null" && mpv.Get("current-vo") == "gpu-next",
                    $"{sample} · {OutputProfile.Name(pic)} · {target} · {OutputProfile.Name(audio)} · {actual} · {channels} 声道");
                if (pic == PictureMode.Sdr)
                {
                    Check(mpv.Get("tone-mapping") == "bt.2390" && target is "srgb" or "gamma2.2" &&
                        channels == "2", "杜比或 HDR 片源映射至 SDR 并下混立体声");
                    player.SetPicture(PictureMode.Automatic);
                    await Until(() => mpv.Get("tone-mapping") == "auto" && mpv.Get("target-peak") == "auto",
                        "播放中恢复自动色调映射失败");
                }
                else if (audio == AudioMode.Multichannel)
                    Check(channels == "6", "5.1 声源多声道输出");
                else
                {
                    Check(player.Bitstream && !player.Volume.IsEnabled && !player.Mute.IsEnabled,
                        "向测试空设备发送压缩码流时禁用软件音量和静音");
                    player.RestorePcm("测试恢复 PCM");
                    await Until(() => player.Volume.IsEnabled && mpv.Get("audio-out-params/format") != null &&
                        !SignalLabels.IsBitstream(mpv.Get("audio-out-params/format")), "恢复 PCM 失败", 2500);
                    Check(mpv.Get("audio-exclusive") == "no", "不重开视频，回到非独占 PCM");
                    player.ChangeOutput(audio);
                    await Until(() => player.Bitstream && SignalLabels.IsBitstream(mpv.Get("audio-out-params/format")),
                        "播放中从 PCM 切回直通失败", 2500);
                    Check(player.Engine == mpv && mpv.Get("audio-exclusive") == "yes",
                        "保持视频内核，重新把压缩码流发送至测试空设备");
                    mpv.SetNumber("speed", 1.25);
                    await Until(() => player.Output.Audio == AudioMode.Automatic &&
                        mpv.Get("audio-out-params/format") != null && !player.Bitstream,
                        "变速后未切换到 PCM", 2500);
                    player.ChangeOutput(audio);
                    Check(!player.Output.Passthrough, "变速禁止强行打开直通");
                }
            }
            finally { await Close(player); }
        }
    }
}
