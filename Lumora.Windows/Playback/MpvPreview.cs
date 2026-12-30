using System.Buffers;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Lumora.Windows.Playback;

internal sealed partial class MpvEngine
{
    private const ulong FrameRequest = 13;
    private Action<BitmapSource?>? _frameReply;

    [StructLayout(LayoutKind.Sequential)]
    private struct ByteArray
    {
        internal nint Data;
        internal nuint Size;
    }

    // 复用正在播放的画面。scaled 只取窗口尺寸的纯视频，不含字幕或屏幕提示。
    internal bool RequestFrame(bool scaled, Action<BitmapSource?> reply)
    {
        if (_frameReply != null || !Send(FrameRequest, ["screenshot-raw", scaled ? "scaled" : "video", "bgr0"]))
            return false;
        _frameReply = reply;
        return true;
    }

    private void FinishFrame(NativeEvent evt)
    {
        var reply = _frameReply;
        _frameReply = null;
        if (reply == null) return;
        BitmapSource? frame = null;
        if (evt.Error >= 0 && evt.Data != 0)
        {
            // mpv_event_command 的首字段是结果节点。下一次 wait_event 会收回全部原始指针。
            var result = Marshal.PtrToStructure<Node>(evt.Data);
            try { frame = ReadFrame(result); }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or COMException)
            {
                // 无法生成缩略图时本次仍可继续播放和查看服务端章节图。
            }
        }
        reply(frame);
    }

    private static BitmapSource? ReadFrame(Node result)
    {
        if (result.Format != MapFormat || result.Pointer == 0) return null;
        var map = Marshal.PtrToStructure<NodeList>(result.Pointer);
        if (map.Count is < 5 or > 16 || map.Values == 0 || map.Keys == 0) return null;
        long w = 0, h = 0, step = 0;
        string? format = null;
        ByteArray bytes = default;
        for (int n = 0; n < map.Count; n++)
        {
            var key = Marshal.ReadIntPtr(map.Keys, n * IntPtr.Size);
            if (key == 0) return null;
            var value = map.Entry(n);
            switch (Marshal.PtrToStringUTF8(key))
            {
                case "w" when value.Format == 4: w = value.Integer; break;
                case "h" when value.Format == 4: h = value.Integer; break;
                case "stride" when value.Format == 4: step = value.Integer; break;
                case "format" when value.Format == StringFormat: format = value.Text; break;
                case "data" when value.Format == 9 && value.Pointer != 0:
                    bytes = Marshal.PtrToStructure<ByteArray>(value.Pointer);
                    break;
            }
        }
        return format == "bgr0" ? Downsample(bytes.Data, bytes.Size, w, h, step) : null;
    }

    internal static BitmapSource? Downsample(nint start, nuint size, long width, long height, long stride)
    {
        if (start == 0 || width is < 2 or > 4096 || height is < 2 or > 4096 ||
            stride < width * 4 || stride > 32768 || size > 64 * 1024 * 1024 ||
            (height - 1) * stride + width * 4 > (long)size) return null;
        var ratio = Math.Max(1d, Math.Max(width / 224d, height / 126d));
        int w = Math.Max(1, (int)Math.Round(width / ratio)), h = Math.Max(1, (int)Math.Round(height / ratio));
        var pool = ArrayPool<int>.Shared;
        var rows = pool.Rent((int)width * 2);
        var pixels = pool.Rent(w * h);
        try
        {
            // 对每个目标像素取四点平均。只读所需行，避免在托管堆复制整张 4K 帧。
            int offset = (int)width;
            for (int y = 0; y < h; y++)
            {
                int line = (int)((4 * y + 1) * height / (4 * h));
                int other = (int)((4 * y + 3) * height / (4 * h));
                Marshal.Copy(start + (int)(line * stride), rows, 0, offset);
                Marshal.Copy(start + (int)(other * stride), rows, offset, offset);
                for (int x = 0; x < w; x++)
                {
                    int left = (4 * x + 1) * offset / (4 * w), right = (4 * x + 3) * offset / (4 * w);
                    int a = rows[left], b = rows[right], c = rows[left + offset], d = rows[right + offset];
                    const int rb = 0xff00ff, green = 0xff00;
                    pixels[y * w + x] = ((((a & rb) + (b & rb) + (c & rb) + (d & rb)) >> 2) & rb) |
                        ((((a & green) + (b & green) + (c & green) + (d & green)) >> 2) & green);
                }
            }
            var image = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, pixels, w * 4);
            image.Freeze();
            return image;
        }
        finally
        {
            pool.Return(rows, clearArray: true);
            pool.Return(pixels, clearArray: true);
        }
    }
}
