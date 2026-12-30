using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace Lumora.Windows.Playback;

internal sealed partial class MpvEngine
{
    internal const int EventMessage = 0x8000 + 0x46A;
    private nint _wakeWindow;
    internal bool Notifying => _wakeWindow != 0;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void NotifyEvents(nint window);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    private static extern void mpv_set_wakeup_callback(nint context, NotifyEvents? callback, nint data);

    [DllImport("user32.dll", EntryPoint = "PostMessageW")]
    private static extern int PostMessage(nint window, int message, nint wParam, nint lParam);

    // mpv 会从不同的内核线程回调，也可能在调用 API 的线程上重入。
    // 常驻静态委托只投递空消息，不捕获播放器、不调用 mpv，也不阻塞等待界面线程。
    private static readonly NotifyEvents Signal = window => PostMessage(window, EventMessage, 0, 0);

    internal void NotifyWindow(nint window)
    {
        if (_handle == 0 || _wakeWindow == window) return;
        _wakeWindow = window;
        mpv_set_wakeup_callback(_handle, window != 0 ? Signal : null, window);
    }
}

internal partial class PlayerView
{
    private bool _wakePosted, _updating;

    private void Tick(object? sender, EventArgs e)
    {
        if (_updating) return;
        _updating = true;
        try { UpdatePlayback(); }
        finally { _updating = false; }
    }

    private void Listen(MpvEngine mpv) =>
        mpv.NotifyWindow(_inputSource is { IsDisposed: false } source ? source.Handle : 0);

    private void OnPlaybackSignal()
    {
        if (_wakePosted || !_timer.IsEnabled || _stopping || _switching || Engine is not { Notifying: true } engine)
            return;
        _wakePosted = true;
        // 合并同一批通知。退出窗口消息钩子后才处理事件，避免窗口缩放或关闭过程嵌套执行播放器命令。
        _ = Dispatcher.InvokeAsync(() =>
        {
            _wakePosted = false;
            if (!_stopping && !_switching && _timer.IsEnabled && Engine == engine && engine.Notifying)
                Tick(this, EventArgs.Empty);
        }, DispatcherPriority.Background);
    }

    private void RefreshInterval(MpvEngine mpv, long now)
    {
        bool waiting = _seekPending || _pauseTarget != null;
        bool paused = mpv.Get("pause") == "yes";
        // 稳定播放按原节奏采样，避免每一帧都唤醒 WPF。暂停或等待定位时由内核告知变化。
        if (waiting || paused && Room == null) Listen(mpv);
        else mpv.NotifyWindow(0);
        if (now < _responsiveUntil) return;
        bool idle = paused && mpv.Notifying && !waiting && !SidePanel.IsVisible && !_dragging &&
            _picturePress == null && _windowBarsDue == 0 && !ControlsLocked && Room == null;
        int interval = idle ? 420 : _scrollingComments ? 32 : Room != null ? 90 : 80;
        // 操作提示只借用现有心跳，暂停时也能按期收回，无须常驻动画或额外轮询。
        if (_actionUntil > now) interval = (int)Math.Clamp(_actionUntil - now, 16, interval);
        if (_timer.Interval.TotalMilliseconds != interval) _timer.Interval = TimeSpan.FromMilliseconds(interval);
    }
}
