namespace Lumora.Windows.Playback;

internal enum DecoderThreads { Auto, Moderate, LowMemory }

/// <summary>限制对解码器的线程请求。实际线程数由具体解码器决定，不改变进程亲和性或渲染设置。</summary>
internal static class DecoderThreadPolicy
{
    internal static int Request(DecoderThreads choice, int processors) => choice switch
    {
        DecoderThreads.Moderate => Math.Clamp(processors, 1, 8),
        DecoderThreads.LowMemory => Math.Clamp(processors, 1, 4),
        _ => 0
    };

    internal static string Name(DecoderThreads choice) => choice switch
    {
        DecoderThreads.Moderate => "适中 · 最多 8 个",
        DecoderThreads.LowMemory => "省内存 · 最多 4 个",
        _ => "内核自动"
    };

    internal static string? Description(int requested, string? path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        if (path != "no") return "硬解中 · 未启用";
        return requested > 0 ? $"请求 {requested} 个" : "内核自动";
    }
}
