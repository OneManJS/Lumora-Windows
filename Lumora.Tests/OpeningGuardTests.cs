using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Lumora.Windows;
using Lumora.Windows.Playback;

internal static partial class Program
{
    private static async Task OpeningGuardAsync(string folder)
    {
        Check(PlayerView.DirectFrameDelay("d3d11va", 7680, 4320, 30) == 115 &&
            PlayerView.DirectFrameDelay("d3d11va", 2160, 3840, 50) == 75 &&
            PlayerView.DirectFrameDelay("d3d11va", 3840, 2160, 24) == 0 &&
            PlayerView.DirectFrameDelay("d3d11va", 1920, 1080, 120) == 0 &&
            PlayerView.DirectFrameDelay("d3d11va-copy", 7680, 4320, 30) == 0 &&
            PlayerView.DirectFrameDelay("no", 7680, 4320, 30) == 0,
            "仅高负载 D3D11 直解接播使用首帧停留，兼容、软解和普通帧率 4K 不等待");
        string[] files = [Path.Combine(folder, "Sustain-60.mkv"), Path.Combine(folder, "HEVC-8K.mkv")];
        foreach (var action in new[] { "暂停换片", "定时到点", "最小化", "关闭" })
        {
            var clock = new TimerClock();
            var player = new PlayerView(new LocalSelection(files)) { Silent = true, SleepClock = clock };
            player.ApplySettings(new ViewerSettings(Input: new InputProfile(Minimize: MinimizeAction.PauseAndResume),
                LocalPreview: false, PreviewFrames: false));
            var host = player.Standalone();
            Show(host);
            try
            {
                await Ready(player);
                var first = player.Engine;
                if (action == "暂停换片")
                {
                    Click(player.PlayButton);
                    await Until(() => player.LastSample?.Paused == true, "换片之前未暂停");
                }
                if (action == "定时到点")
                {
                    await OpenTimer(player, "15 分钟");
                    await Until(() => player.LastSample?.SleepTimerMode == "AtTime", "换片前未开启定时");
                }
                bool staged = false, direct = false;
                // 在首帧转为可见后的一次调度中触发操作，避免依赖某台电脑的固定加载时间。
                player.Video.IsVisibleChanged += (_, args) =>
                {
                    if (args.NewValue is not true || player.FileIndex != 1 || player.Engine is not { } current) return;
                    direct = current.Get("hwdec-current") == "d3d11va";
                    _ = player.Dispatcher.InvokeAsync(() =>
                    {
                        if (player.Engine != current || player.IsStopping || player.Controls.IsEnabled) return;
                        staged = true;
                        if (action == "定时到点") clock.Advance(TimeSpan.FromMinutes(16));
                        else if (action == "最小化") host.WindowState = WindowState.Minimized;
                        else if (action == "关闭") player.Close();
                    }, DispatcherPriority.Send);
                };
                Click(player.NextItemButton);
                await Until(() => player.FileIndex == 1 && player.Engine != first &&
                    (player.Controls.IsEnabled && player.LastSample != null || player.IsStopping) || player.Error != null,
                    $"{action} 未完成首帧交接");
                if (player.Error != null) throw new InvalidOperationException($"{action} 失败，{player.Error}");
                if (!direct && action != "暂停换片")
                {
                    Console.WriteLine($"本机没有命中 8K D3D11 直解，跳过首帧期间的{action}实测。");
                    continue;
                }
                Check(staged == (action != "暂停换片"), $"{action} 在预期阶段触发");
                if (action == "关闭")
                {
                    await player.Finished.WaitAsync(TimeSpan.FromSeconds(10));
                    Check(player.Engine == null && !host.IsVisible, "首帧期间关闭会释放视频输出");
                    continue;
                }
                await Task.Delay(340);
                Check(player.LastSample is { Paused: true, Position: < .1, SleepTimerMode: "None" } &&
                    player.Engine?.Get("pause") == "yes", $"{action} 后仍静止在片头，没有抢先启动时钟");
                if (action == "最小化")
                {
                    host.WindowState = WindowState.Normal;
                    await Until(() => player.LastSample is { Paused: false, Position: > .2 }, "还原后未按偏好继续");
                    Check(player.Engine!.Video == first!.Video, "窗口还原后只恢复最小化引起的暂停");
                }
            }
            finally { if (!player.Finished.IsCompleted) await Close(player); }
        }
    }
}
