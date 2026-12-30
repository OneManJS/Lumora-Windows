using System.Windows;

namespace Lumora.Windows.Playback;

internal partial class PlayerView
{
    private long _waitingVideoAt;

    // 显式创建窗口后，即使只有音频在走，vo-configured 和播放重启事件也可能先到。
    // 看到视频像素格式才移除加载页，避免空画面写入续播或被判完播。纯音频和封面除外。
    internal static bool MissingVideoFrame(MpvEngine engine)
    {
        if (engine.Get("video-params/pixelformat") is { Length: > 0 } && engine.Number("width") > 0 &&
            engine.Number("height") > 0 && engine.Get("vo-configured") == "yes") return false;
        // 空轨有时也会带 image 标志。已被选为画面的轨道仍须实际解出图像。
        return engine.TrackData.Any(track => track.GetValueOrDefault("type") == "video" &&
            track.GetValueOrDefault("albumart") != "yes" &&
            (track.GetValueOrDefault("image") != "yes" || track.GetValueOrDefault("selected") == "yes"));
    }

    private bool ConfirmVideoFrame(MpvEngine engine)
    {
        if (!MissingVideoFrame(engine)) return true;
        if (engine.Get("paused-for-cache") == "yes" || engine.Get("seeking") == "yes")
        {
            _waitingVideoAt = 0;
            return false;
        }
        long now = Environment.TickCount64;
        if (_waitingVideoAt == 0) _waitingVideoAt = now;
        long elapsed = now - _waitingVideoAt;
        if (elapsed >= 650 && TryBackupAngle(engine)) return false;
        if (elapsed >= 2000)
        {
            Fail(VideoFailure(engine), true);
            return false;
        }
        if (elapsed >= 450)
        {
            LoadingText.Text = "正在等待首帧画面";
            if (!IsMini) CancelOpening.Visibility = Visibility.Visible;
        }
        if (Following) Room?.Report("waiting");
        return false;
    }

    private string PlaybackFailure(MpvEngine engine)
    {
        if (_relay?.VideoError is not (null or 0)) return StreamFailure(false);
        // MPV_EVENT_END_FILE 的 error 仅在 reason 为 MPV_END_FILE_REASON_ERROR 时有效。
        return engine.EndError switch
        {
            -15 => Render.SoftwareDisplay ? "软件呈现初始化失败，请检查系统图形组件。" :
                "视频输出初始化失败，请检查显卡驱动或尝试软件呈现。",
            -14 => "音频设备初始化失败，请检查输出设备或改用自动 PCM。",
            -17 => "无法识别媒体格式，请检查文件是否完整或换一个版本。",
            _ => StreamFailure(false)
        };
    }

    private string VideoFailure(MpvEngine engine)
    {
        if (_relay?.VideoError is not (null or 0)) return StreamFailure(false);
        var name = engine.Get("video-format") switch
        {
            "h264" => "H.264", "hevc" => "HEVC", "vvc" => "H.266", "av1" => "AV1",
            "vp9" => "VP9", "mpeg2video" => "MPEG-2", _ => "视频"
        };
        return $"未能解出 {name} 画面。请检查文件是否完整，或尝试其他播放版本。";
    }
}
