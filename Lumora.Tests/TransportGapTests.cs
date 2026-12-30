using Lumora.Windows.Playback;

internal static partial class Program
{
    private static void CheckTransportGap()
    {
        var old = new MpvEngine.CacheSample(1200, 4200, 4);
        var fresh = old with { };
        var insufficient = old with { RewindSeconds = .35 };
        const string chroma = "yuv422p10";
        TransportGap Armed()
        {
            var watch = new TransportGap();
            watch.Watch("d3d11va", "p010", 7.82, 20, 1, 100, old);
            return watch;
        }
        TransportGap Pending()
        {
            var watch = Armed();
            if (watch.Watch("no", chroma, 7.96, 20, 1, 400, old) != TransportGap.Step.Sample)
                throw new InvalidOperationException("突变时未异步核验缓存");
            return watch;
        }

        var state = Pending();
        Check(state.Watch("no", chroma, 7.96, 20, 1, 450, fresh) == TransportGap.Step.None &&
            state.Watch("no", chroma, 7.96, 20, 1, 520, old) == TransportGap.Step.None &&
            state.Watch("no", chroma, 7.96, 20, 1, 600, insufficient) == TransportGap.Step.None &&
            state.Watch("no", chroma, 7.96, 20, 1, 720, fresh) == TransportGap.Step.Retry &&
            state.Retried && !state.Checking, "时钟未推进且新回执覆盖最近一秒时，才补当前时刻");
        state.Reset();
        state.Watch("d3d11va", "nv12", 11.8, 20, 1, 1600, fresh);
        Check(state.Watch("no", chroma, 11.96, 20, 1, 1900, fresh) == TransportGap.Step.None,
            "同一文件至多补一次，反复回退不触发定位循环");
        Check(Armed().Watch("no", "yuv420p10", 7.96, 20, 1, 400, fresh) == TransportGap.Step.None &&
            Armed().Watch("no", chroma, 7.96, 20, 1.25, 400, fresh) == TransportGap.Step.None &&
            Armed().Watch("no", chroma, 7.96, 8.6, 1, 400, fresh) == TransportGap.Step.None &&
            new TransportGap().Watch("no", chroma, 7.96, 20, 1, 400, fresh) == TransportGap.Step.None,
            "普通软解、倍速、片尾或未确认过直解时不补定位");
        var changed = Pending();
        changed.Reset();
        Check(Pending().Watch("no", chroma, 8.03, 20, 1, 520, fresh) == TransportGap.Step.None &&
            Pending().Watch("no", chroma, 7.96, 20, 1, 870, fresh) == TransportGap.Step.None &&
            changed.Watch("no", chroma, 7.96, 20, 1, 520, fresh) == TransportGap.Step.None,
            "正常推进、缓存超时或用户操作取消后不补定位");
    }
}
