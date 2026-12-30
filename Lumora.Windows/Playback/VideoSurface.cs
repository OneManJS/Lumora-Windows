using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace Lumora.Windows.Playback;

public sealed class VideoSurface : HwndHost
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint CreateWindowEx(int exStyle, string name, string title,
        int style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint data);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(nint window);

    protected override HandleRef BuildWindowCore(HandleRef parent)
    {
        // 子窗口只负责显示画面。鼠标、快捷键及播放控件统一由 WPF 处理。
        const int child = 0x40000000, visible = 0x10000000, disabled = 0x08000000;
        return new HandleRef(this, CreateWindowEx(0, "static", "", child | visible | disabled,
            0, 0, 1, 1, parent.Handle, 0, 0, 0));
    }

    protected override void DestroyWindowCore(HandleRef window) => DestroyWindow(window.Handle);
}
