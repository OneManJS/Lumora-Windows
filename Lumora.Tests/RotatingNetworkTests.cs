using System.IO;
using System.Text.Json;
using System.Windows.Controls;
using Lumora.Windows;
using Lumora.Windows.Playback;
using Lumora.Windows.Server;

internal static partial class Program
{
    private static async Task RotatingNetworkAsync(string folder)
    {
        using var issuer = new LinkIssuer();
        using var cloud = new NetworkFixture(Path.Combine(folder, "HEVC10-High.mkv"));
        using var client = new LibraryClient(new Uri("https://library.invalid/site/emby/"), "cloud-video", issuer,
            directHandler: cloud);
        await client.LoginAsync("viewer", "test", None);
        var movie = JsonSerializer.Deserialize<MediaItem>("""{"Id":"file-a","Type":"Movie","Name":"动态直链 · 4K 原画"}""")!;
        var version = new Source("version#2", "file-a", "测试片源", "mkv", null);
        PlayerView Start()
        {
            var player = new PlayerView(client, new PlaybackTarget(movie, version), 0) { Silent = true };
            player.ApplySettings(new ViewerSettings(Network: NetworkMode.Economy, Prebuffer: PrebufferMode.Short));
            Show(player);
            return player;
        }
        cloud.Latency.Start();
        var first = Start();
        await Ready(first);
        await Observe(() => client.Videos.Size >= 12 * VideoCache.Block, "动态直链没有暂存视频");
        var original = first.Engine;
        cloud.RejectNext = 1;
        first.Seek(32);
        await Observe(() => first.LastSample is { Position: >= 31.9 and < 36 }, "签名过期后未接续拖动目标");
        Check(original == first.Engine && first.Error == null && issuer.Attempts.Any(a => a.Previous.Length > 0),
            "真实 libmpv 跨缓存快进，模拟网盘返回 403 后换签成功，内核不重启");
        Click(first.InfoButton);
        first.StatsPanel.ScrollToEnd();
        await CapturePlayer(first, "cloud-rotating");
        await Close(first);
        var before = cloud.Bytes;
        var replay = Start();
        await Ready(replay);
        Click(replay.InfoButton);
        string Value(string key) => Reading(replay, key).Text;
        await Observe(() => Value("本次复用").Contains("MiB"), "重播未显示缓存命中");
        Check(issuer.Valid && issuer.Attempts.Select(a => a.Signed.AbsoluteUri).Distinct().Count() == issuer.Attempts.Count &&
            issuer.Attempts.Select(a => a.Session).Distinct().Count() == 2 && replay.Engine!.Number("width") == 3840,
            $"同一 4K 文件两轮播放，签发 {issuer.Attempts.Count} 个不同地址，重播已复用 {Value("本次复用")}，" +
            $"新增网盘传输 {(cloud.Bytes - before) / 1048576d:0.0} MiB");
        replay.StatsPanel.ScrollToEnd();
        await CapturePlayer(replay, "cloud-replay");
        await Close(replay);
        Check(!replay.Completed && client.Videos.Size <= client.Videos.CapacityMiB * (long)VideoCache.Block,
            "动态直链缓存上限和提前退出状态正确");
    }
}
