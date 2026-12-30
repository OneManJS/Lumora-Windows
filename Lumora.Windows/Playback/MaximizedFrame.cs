using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace Lumora.Windows.Playback;

internal enum DisplayPlacement { Outside, Partial, Inside }

// 最大化时改样式不会让 Windows 重新计算工作区。直接调整最大化矩形，保留普通窗口的还原位置。
internal sealed class MaximizedFrame
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Bounds
    {
        internal int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        internal int Size;
        internal Bounds Screen, Work;
        internal uint Flags;
    }

    [DllImport("user32.dll")]
    private static extern nint MonitorFromWindow(nint hwnd, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(nint hwnd, out Bounds bounds);
    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);

    private readonly Bounds _window, _work;
    private readonly double _dpi;

    private MaximizedFrame(Bounds window, Bounds work, double dpi) => (_window, _work, _dpi) = (window, work, dpi);

    private static bool Monitor(nint handle, out MonitorInfo info)
    {
        const uint nearest = 2;
        info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        return GetMonitorInfo(MonitorFromWindow(handle, nearest), ref info);
    }

    internal static MaximizedFrame? Capture(Window host)
    {
        var hwnd = new WindowInteropHelper(host).Handle;
        return Monitor(hwnd, out var info) && GetWindowRect(hwnd, out var rect)
            ? new MaximizedFrame(rect, info.Work, VisualTreeHelper.GetDpi(host).DpiScaleX) : null;
    }

    internal static Rect? WorkArea(Window host)
    {
        var hwnd = new WindowInteropHelper(host).Handle;
        if (MonitorFromWindow(hwnd, 0) == 0 || !Monitor(hwnd, out var info)) return null;
        var dpi = VisualTreeHelper.GetDpi(host);
        var area = info.Work;
        return new Rect(area.Left / dpi.DpiScaleX, area.Top / dpi.DpiScaleY,
            (area.Right - area.Left) / dpi.DpiScaleX, (area.Bottom - area.Top) / dpi.DpiScaleY);
    }

    internal static DisplayPlacement Placement(Window host)
    {
        var hwnd = new WindowInteropHelper(host).Handle;
        if (MonitorFromWindow(hwnd, 0) == 0 || !Monitor(hwnd, out var info) || !GetWindowRect(hwnd, out var bounds))
            return DisplayPlacement.Outside;
        // 最大化的不可见调整边框允许略超出显示器。普通窗口则要求浮层完整落在一块屏幕上。
        double edge = host.WindowState == WindowState.Maximized ? 12 * VisualTreeHelper.GetDpi(host).DpiScaleX : 0;
        return bounds.Left >= info.Screen.Left - edge && bounds.Top >= info.Screen.Top - edge &&
            bounds.Right <= info.Screen.Right + edge && bounds.Bottom <= info.Screen.Bottom + edge
            ? DisplayPlacement.Inside : DisplayPlacement.Partial;
    }

    internal bool Apply(Window host, bool full)
    {
        var hwnd = new WindowInteropHelper(host).Handle;
        if (!Monitor(hwnd, out var info)) return false;
        var bounds = info.Screen;
        if (!full)
        {
            // 全屏期间可能移动到另一显示器或更改任务栏位置，沿用当前屏幕的工作区。
            double ratio = VisualTreeHelper.GetDpi(host).DpiScaleX / _dpi;
            int Scale(int offset) => (int)Math.Round(offset * ratio);
            bounds.Left = info.Work.Left + Scale(_window.Left - _work.Left);
            bounds.Top = info.Work.Top + Scale(_window.Top - _work.Top);
            bounds.Right = info.Work.Right + Scale(_window.Right - _work.Right);
            bounds.Bottom = info.Work.Bottom + Scale(_window.Bottom - _work.Bottom);
        }
        const uint noZOrder = 4, noActivate = 16, frameChanged = 32;
        return SetWindowPos(hwnd, 0, bounds.Left, bounds.Top, bounds.Right - bounds.Left,
            bounds.Bottom - bounds.Top, noZOrder | noActivate | frameChanged);
    }
}
