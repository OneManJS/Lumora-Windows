using System.Runtime.InteropServices;

namespace Lumora.Windows.Playback;

// 大画面的逐帧定位可能解完整组参考帧。只有暂停后才允许 4K 精调，8K 始终只解附近关键帧。
internal enum StillMode { None, Ordinary, Fine, Key, KeyAv1, Fine4K, Key8K }

internal static class PreviewBudget
{
    internal static StillMode Choose(double width, double height, bool fine, bool paused,
        string? codec, string? hw, string? format, int processors)
    {
        if (!double.IsFinite(width) || !double.IsFinite(height) || width < 2 || height < 2 ||
            Math.Max(width, height) > 8192) return StillMode.None;
        double pixels = width * height;
        if (pixels <= 1920 * 1080) return fine ? StillMode.Fine : StillMode.Ordinary;
        if (pixels <= 4096 * 2160)
        {
            if (fine && paused && processors >= 4 && codec is "hevc" or "h264" or "vp9" or "av1")
                return StillMode.Fine4K;
            return codec == "av1" ? StillMode.KeyAv1 : StillMode.Key;
        }
        return paused && processors >= 8 && pixels <= 8192 * 4320 && codec == "hevc" && hw == "d3d11va" &&
            format is "nv12" or "p010" or "p010le" ? StillMode.Key8K : StillMode.None;
    }

    // 只在鼠标停稳、实际要启动独立解码器时查询，不根据开播时或上次垃圾回收时的余量决定。
    internal static bool Available(StillMode mode)
    {
        if (mode is not (StillMode.Fine4K or StillMode.Key8K)) return true;
        var memory = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        return GlobalMemoryStatusEx(ref memory) && Enough(mode, memory.Load, memory.FreePhysical, memory.FreeCommit);
    }

    internal static bool Enough(StillMode mode, uint load, ulong physical, ulong commit)
    {
        ulong reserve = (mode == StillMode.Key8K ? 3072ul : 1536ul) * 1024 * 1024;
        return load < 85 && physical >= reserve && commit >= reserve;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        internal uint Length, Load;
        internal ulong TotalPhysical, FreePhysical, TotalCommit, FreeCommit, TotalVirtual, FreeVirtual, Extended;
    }

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus memory);
}
