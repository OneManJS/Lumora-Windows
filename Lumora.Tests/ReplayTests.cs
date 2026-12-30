using System.Diagnostics;
using Lumora.Windows;
using Lumora.Windows.Playback;
using Lumora.Windows.Server;

internal static partial class Program
{
    private static async Task ReplayChecksAsync(MainWindow main)
    {
        var client = main.Client!;
        var card = main.Cards.Children.OfType<PosterCard>().Single(c => c.Item.Id == "film5");
        Click(card.QuickPlay!);
        var player = main.ActivePlayer!;
        await Ready(player);
        Click(player.PlayButton);
        player.Seek(42);
        await Observe(() => player.LastSample is { Paused: true, Position: > 41.8 and < 42.2 }, "定位未完成");
        var read = Stopwatch.GetTimestamp();
        Click(player.ReturnButton);
        Check(card.Item.ResumeTicks > 41 * TimeSpan.TicksPerSecond && !player.Finished.IsCompleted,
            "退出即更新本地海报，服务器停止写入仍在进行");
        var raw = client.DetailsAsync("film5", None);
        var direct = Stopwatch.StartNew();
        Click(card.QuickPlay!);
        var repeat = main.ActivePlayer!;
        await Observe(() => repeat.ResolveTarget == null, "没有解析最近播放的片源");
        Console.WriteLine($"计时 · 再次点击海报到片源可用 {direct.ElapsedMilliseconds} ms");
        Check(!raw.IsCompleted, "重复点播不等待本轮 450 毫秒的详情请求");
        await Ready(repeat);
        var remote = await raw;
        Check(remote.ResumeTicks < 41 * TimeSpan.TicksPerSecond && repeat.Timeline.Value is >= 41.8 and < 45,
            "服务器仍返回旧位置时，从同一张海报立即重播也从 42 秒开始");
        var otherVersion = remote with { MediaSources = [remote.MediaSources![0] with { Id = "another-version" }] };
        Check(client.Positions.Merge(otherVersion, read).ResumeTicks == remote.ResumeTicks,
            "不同片源版本不沿用尚未写完的位置");
        Click(repeat.ReturnButton);
        await repeat.Finished.WaitAsync(TimeSpan.FromSeconds(12));
        var saved = await client.DetailsAsync("film5", None);
        Check(saved.ResumeTicks > 41 * TimeSpan.TicksPerSecond &&
            client.Positions.Merge(remote, Stopwatch.GetTimestamp()).ResumeTicks == remote.ResumeTicks,
            "写入成功后新请求使用服务器数据");
        Click(card);
        var pane = (DetailPane)main.SubPage.Content;
        await Observe(() => pane.HasDetails, "重新打开详情失败");
        Click(pane.Restart);
        var restart = main.ActivePlayer!;
        Click(restart.ReturnButton);
        await restart.Finished.WaitAsync(TimeSpan.FromSeconds(5));
        Check(pane.StartPosition > 41 && !pane.FromBeginning && main.ActivePlayer == null,
            "从头播放准备中返回不清空原有续播点");
        Click(pane.Play);
        var again = main.ActivePlayer!;
        await Ready(again);
        Check(again.Timeline.Value > 41, "取消从头播放后仍能继续观看");
        await Close(again);
        Click(main.Back);
    }
}
