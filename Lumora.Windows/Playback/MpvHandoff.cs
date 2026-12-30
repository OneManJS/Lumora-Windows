using System.Runtime.InteropServices;

namespace Lumora.Windows.Playback;

internal sealed partial class MpvEngine
{
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    private static extern nint mpv_create_client(nint ctx, nint name);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    private static extern void mpv_destroy(nint ctx);

    // 仅在本次播放器的同一个 HWND 内交接，不保留旧地址、轨道、回调或托管播放器引用。
    internal sealed class VideoOutput(nint window, bool silent, bool local, DisplayBackend backend)
    {
        internal nint Window { get; } = window;
        internal bool Silent { get; } = silent;
        internal bool Local { get; } = local;
        internal DisplayBackend Backend { get; } = backend;
        internal volatile string Stage = "初始";
        internal nint VvcRegistration;

        internal bool Matches(Settings next) => Window == next.Window && Silent == next.Silent &&
            Local == (next.LocalFile != null) && Backend == next.Render.Backend &&
            !next.Follow && !next.Output.Passthrough;
    }

    internal VideoOutput Video { get; }

    internal Task<MpvEngine?> HandoffAsync(bool ended, CancellationToken ct)
    {
        var handle = Detach();
        // 先在界面线程撤销旧句柄的访问权。工作线程必须执行，即使切换中用户已关闭窗口。
        Video.Stage = "等待交接";
        return Task.Run(() => Handoff(handle, Video, ended, ct));
    }

    private static MpvEngine? Handoff(nint handle, VideoOutput video, bool ended, CancellationToken ct)
    {
        if (handle == 0) return null;
        try
        {
            video.Stage = "等待文件停止";
            if (ct.IsCancellationRequested || ReadProperty(handle, "force-window") != "yes" ||
                !StopFile(handle, ended, ct)) return null;
            // 旧客户端仍订阅属性时，额外等待全部异步请求可能在片尾永远收不到唤醒。
            // 先确认 stop 应答和空闲状态，移交给新客户端后，由 mpv_destroy 取消订阅并等旧请求退出。
            video.Stage = "确认空闲";
            if (ct.IsCancellationRequested || ReadProperty(handle, "idle-active") != "yes" ||
                ReadProperty(handle, "playlist-count") != "0" || ReadProperty(handle, "current-vo") == null)
                return null;

            // 新客户端有独立事件队列。旧客户端仍存活时只能断开它，不能要求整个核心退出。
            var next = new MpvEngine(0, video);
            video.Stage = "新建事件队列";
            next._handle = mpv_create_client(handle, 0);
            if (next._handle == 0) return null;
            video.Stage = "释放原客户端";
            mpv_destroy(handle);
            handle = 0;
            video.Stage = "已交接";
            return next;
        }
        finally
        {
            if (handle != 0)
            {
                video.Stage = "结束未交接的内核";
                mpv_terminate_destroy(handle);
                video.Stage = "已放弃交接";
            }
        }
    }

    private static bool StopFile(nint handle, bool ended, CancellationToken ct)
    {
        const ulong stop = 14;
        if (!Send(handle, 2, ["show-text", "", "0"]) || !Send(handle, stop, ["stop"])) return false;
        // stop 已应答、播放列表已清空时，END_FILE 仍可能在途中。自然连播才已由界面消费该事件。
        bool acknowledged = false;
        long deadline = Environment.TickCount64 + 750;
        while (!ct.IsCancellationRequested && Environment.TickCount64 < deadline)
        {
            var evt = Marshal.PtrToStructure<NativeEvent>(mpv_wait_event(handle, .025));
            if (evt.Id is 1 or 24) return false;
            if (evt.Id == 25) ContinueLoad(handle, evt, null);
            if (evt.Id == 5 && evt.Request == stop)
            {
                if (evt.Error < 0) return false;
                acknowledged = true;
            }
            if (evt.Id == 7)
            {
                if (evt.Data == 0 || Marshal.ReadInt32(evt.Data) is not (0 or 2)) return false;
                ended = true;
            }
            if (ended && acknowledged) return true;
        }
        return false;
    }

    private void ResetFileOptions()
    {
        Option("vid", "auto");
        Option("aid", "auto");
        Option("secondary-sid", "no");
        Option("audio-delay", "0");
        Option("sub-delay", "0");
        Option("secondary-sub-delay", "0");
        Option("sub-pos", "100");
        Option("secondary-sub-pos", "0");
        Option("osd-margin-y", "16");
        Option("loop-file", "no");
        Option("ab-loop-a", "no");
        Option("ab-loop-b", "no");
        Option("video-rotate", "0");
        Option("video-zoom", "0");
        // 载入新文件时由界面按用户最终选择恢复调色，包括上一帧尚未来得及提交的还原操作。
        Option("brightness", "0");
        Option("contrast", "0");
        Option("saturation", "0");
        Option("gamma", "0");
    }
}
