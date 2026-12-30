using System.Globalization;

namespace Lumora.Windows.Playback;

internal enum NetworkMode { Balanced, Economy, Large }
internal enum PrebufferMode { Fast, Short, Stable }

internal readonly record struct NetworkBuffer(int Seconds, int ForwardMiB, int BackMiB, double ResumeSeconds)
{
    internal static NetworkBuffer For(NetworkMode mode) => mode switch
    {
        NetworkMode.Economy => new(15, 32, 8, .5),
        NetworkMode.Large => new(180, 320, 64, 2.5),
        _ => new(90, 128, 48, 1)
    };

    internal static string Name(NetworkMode mode) => mode switch
    {
        NetworkMode.Economy => "省流量",
        NetworkMode.Large => "大缓存",
        _ => "均衡"
    };

    internal static string PrebufferName(PrebufferMode mode) => mode switch
    {
        PrebufferMode.Short => "预读 1 秒",
        PrebufferMode.Stable => "预读 3 秒",
        _ => "快速开播"
    };

    internal void Apply(Action<string, string> set)
    {
        // 达到时间或容量上限就停止预读。只调整耗尽缓存之后的恢复阈值，首帧无需先等预读结束。
        set("cache-secs", Seconds.ToString(CultureInfo.InvariantCulture));
        set("demuxer-max-bytes", $"{ForwardMiB}MiB");
        set("demuxer-max-back-bytes", $"{BackMiB}MiB");
        set("cache-pause-wait", ResumeSeconds.ToString("0.#", CultureInfo.InvariantCulture));
    }

    internal static string? Speed(MpvEngine engine, double? measured = null)
    {
        double bytes = measured ?? engine.Number("cache-speed", -1);
        return bytes switch
        {
            > 1048576 => $"{bytes / 1048576:0.0} MiB/s",
            >= 1024 => $"{bytes / 1024:0} KiB/s",
            > 0 => $"{bytes:0} B/s",
            _ when engine.Get("demuxer-cache-idle") == "yes" && engine.Get("paused-for-cache") != "yes" => "预读空闲",
            0 => "0 B/s",
            _ => null
        };
    }

    internal static string Waiting(MpvEngine engine)
    {
        var amount = engine.Number("cache-buffering-state", -1);
        return amount is >= 0 and < 100 ? $"正在缓冲  {amount:0}%" : "正在缓冲…";
    }
}

internal partial class PlayerView
{
    internal NetworkMode Network { get; private set; }
    internal PrebufferMode Prebuffer { get; set; }

    private void SetNetwork(NetworkMode mode)
    {
        if (_client == null || Engine is not { } mpv || Network == mode) return;
        var limits = NetworkBuffer.For(mode);
        limits.Apply((key, value) => mpv.Command("set", key, value));
        Network = mode;
        _statsAt = 0;
        ShowAction($"网络缓存  {NetworkBuffer.Name(mode)}");
    }

    private void NetworkOptions()
    {
        if (_client == null) return;
        Section("网络预读", "预读和回看共用内存。大缓存可缓解网络波动，也会提前读取更多数据。按 I 查看实时用量。")
            .Tag = nameof(NetworkOptions);
        Choices(("省流量", () => Network == NetworkMode.Economy, () => SetNetwork(NetworkMode.Economy)),
            ("均衡", () => Network == NetworkMode.Balanced, () => SetNetwork(NetworkMode.Balanced)),
            ("大缓存", () => Network == NetworkMode.Large, () => SetNetwork(NetworkMode.Large)));
        Section("开播预缓冲", "本次切集或重试时生效，最多额外等待 5 秒。一起看按房间同步。");
        (string, Func<bool>, Action) Choice(PrebufferMode mode) =>
            (NetworkBuffer.PrebufferName(mode), () => Prebuffer == mode, () => Prebuffer = mode);
        Choices(Choice(PrebufferMode.Fast), Choice(PrebufferMode.Short), Choice(PrebufferMode.Stable));
    }
}
