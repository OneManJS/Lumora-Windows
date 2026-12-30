using System.Diagnostics;
using System.IO;
using System.Windows.Input;
using Lumora.Windows;
using Lumora.Windows.Playback;

internal static partial class Program
{
    private static async Task CheckTurnoverAsync(string folder)
    {
        var dir = Directory.CreateTempSubdirectory("lumora-turnover-");
        var clips = Enumerable.Range(1, 3).Select(i => Path.Combine(dir.FullName, $"片尾压力测试{i}.mp4")).ToArray();
        try
        {
            foreach (var clip in clips) File.Copy(Path.Combine(folder, "回看练习.mp4"), clip);
            var latencies = new List<double>();
            for (int round = 0; round < 3; round++)
            {
                var player = new PlayerView(new LocalSelection(clips)) { Silent = true };
                player.ApplySettings(new ViewerSettings(Speed: round == 1 ? 1.5 : 3, LocalPreview: false));
                Show(player);
                try
                {
                    await Ready(player);
                    player.SetRepeat(RepeatMode.List);
                    var output = player.Engine!.Video;
                    for (int index = 1; index <= 16; index++)
                    {
                        int next = index % clips.Length;
                        var watch = Stopwatch.StartNew();
                        var old = player.Engine;
                        // 真实自然结束和手动切片交错覆盖，连续切换仍要释放每个文件独立的订阅与回调。
                        bool manual = index % 4 == 0;
                        if (manual) SendKey(player, Key.N);
                        else player.Seek(65);
                        while (!player.Finished.IsCompleted &&
                            (player.FileIndex != next || player.LastSample is not { Paused: false } || player.Engine == old))
                        {
                            if (watch.ElapsedMilliseconds > 4500 || player.Error != null)
                                throw new TimeoutException($"第 {round + 1} 轮第 {index} 次切换未完成，" +
                                    $"阶段 {output.Stage}，序号 {player.FileIndex}，停止 {player.IsStopping}，" +
                                    $"进度 {player.LastSample?.Position}，{player.Error}");
                            await Task.Delay(12);
                        }
                        if (player.Finished.IsCompleted || player.Engine?.Video != output || player.FileIndex != next)
                            throw new InvalidOperationException($"第 {round + 1} 轮第 {index} 次没有沿用预期的输出或文件");
                        latencies.Add(watch.Elapsed.TotalMilliseconds);
                    }
                    Check(player.Repeat == RepeatMode.List && player.Error == null,
                        $"第 {round + 1} 轮十二次自然结束和四次手动切换，播放队列与视频输出正常");
                    if (round == 0) player.Seek(65);
                    if (round == 1) SendKey(player, Key.N);
                    if (round == 2) player.MomentKey(Key.B, ModifierKeys.Control);
                    var closing = Stopwatch.StartNew();
                    await Close(player);
                    Check(player.Finished.IsCompleted && closing.ElapsedMilliseconds < 4000,
                        $"第 {round + 1} 轮在定位、交接或保存后立即关闭，耗时 {closing.Elapsed.TotalMilliseconds:F0} 毫秒");
                }
                catch (Exception)
                {
                    // 保留第一次超时所在阶段，避免被二次关闭的异常掩盖。
                    player.Close();
                    await Task.WhenAny(player.Finished, Task.Delay(1200));
                    throw;
                }
            }
            Console.WriteLine($"片尾与手动切换 · {latencies.Count} 次，含实际剩余播放时间，最长 {latencies.Max():F0} 毫秒");
        }
        finally { dir.Delete(true); }
    }
}
