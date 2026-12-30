using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Shell;
using Lumora.Windows;
using Lumora.Windows.Playback;

internal static partial class Program
{
    private static void TaskbarClick(Window host, int index)
    {
        // 与任务栏缩略图按钮一致的 WM_COMMAND / THBN_CLICKED，仅发送给当前验收播放器。
        var handle = new WindowInteropHelper(host).Handle;
        SendMedia(handle, 0x0111, (0x1800 << 16) | index, 0);
    }

    private static async Task TaskbarChecksAsync(string folder)
    {
        var temp = Directory.CreateTempSubdirectory("lumora-taskbar-");
        try
        {
            var first = Path.Combine(folder, "回看练习.mp4");
            var second = Path.Combine(temp.FullName, "第二个视频.mp4");
            File.Copy(first, second);
            var player = new PlayerView(new LocalSelection([first, second])) { Silent = true };
            player.ApplySettings(new ViewerSettings(Input: new InputProfile(Jump: 15, MediaKeys: false)));
            var host = player.Standalone();
            var original = new TaskbarItemInfo { Description = "验收前窗口" };
            host.TaskbarItemInfo = original;
            Show(host);
            try
            {
                await Ready(player);
                var bar = host.TaskbarItemInfo;
                Check(bar != original && bar.ThumbButtonInfos.Count == 5 &&
                    bar.ThumbButtonInfos.All(b => b.ImageSource is { IsFrozen: true, Width: 20, Height: 20 }),
                    "在当前窗口注册五个高分辨率缩略图按钮");
                var buttons = bar.ThumbButtonInfos;
                Check(!buttons[0].IsEnabled && buttons[1].Description == "后退 15 秒" &&
                    buttons[2].Description == "暂停" && buttons[3].Description == "前进 15 秒" && buttons[4].IsEnabled,
                    "首项边界和自定义步长同步到任务栏，独立于媒体键开关");
                await Until(() => bar.ProgressState == TaskbarItemProgressState.Normal && bar.ProgressValue > 0,
                    "任务栏进度未开始更新");
                TaskbarClick(host, 2);
                await Until(() => player.LastSample?.Paused == true && bar.ProgressState == TaskbarItemProgressState.Paused,
                    "缩略图暂停命令未送达");
                var start = player.LastSample!.Position;
                Check(buttons[2].Description == "继续播放" && Math.Abs(bar.ProgressValue - start / 65) < .005,
                    "暂停图标、状态和进度与正在播放的内容一致");
                TaskbarClick(host, 3);
                await Until(() => Math.Abs(player.LastSample.Position - start - 15) < .1, "任务栏前进未定位");
                Check(player.LastSample.Paused && Math.Abs(bar.ProgressValue - (start + 15) / 65) < .005,
                    "任务栏定位保留暂停并立即更新进度");
                TaskbarClick(host, 1);
                await Until(() => Math.Abs(player.LastSample.Position - start) < .1, "任务栏后退未回到原处");
                host.WindowState = WindowState.Minimized;
                TaskbarClick(host, 2);
                await Until(() => !player.LastSample.Paused && player.LastSample.Position > start + .25, "最小化后不能从任务栏恢复");
                Check(host.WindowState == WindowState.Minimized && bar.ProgressState == TaskbarItemProgressState.Normal,
                    "任务栏恢复播放不抢焦点、不还原窗口");
                TaskbarClick(host, 4);
                Check(buttons.All(b => !b.IsEnabled) && bar.ProgressState == TaskbarItemProgressState.Indeterminate,
                    "换片过程中禁用全部任务栏操作");
                TaskbarClick(host, 4);
                await Until(() => player.FileIndex == 1 && buttons[0].IsEnabled && player.LastSample?.Position > 0,
                    "任务栏未进入下一项");
                Check(!buttons[4].IsEnabled && buttons[2].Description == "暂停", "末项不允许重复切换");
                host.WindowState = WindowState.Normal;
                TaskbarClick(host, 0);
                await Until(() => player.FileIndex == 0 && buttons[4].IsEnabled && player.LastSample?.Position > 0,
                    "任务栏未返回第一项");
                player.SetFloating(true);
                TaskbarClick(host, 2);
                await Until(() => player.LastSample?.Paused == true, "桌面小窗没有响应任务栏");
                Check(player.IsFloating && host.TaskbarItemInfo == bar, "小窗继续使用同一任务栏和播放内核");
                player.Close();
                Check(host.TaskbarItemInfo == original, "关闭立即恢复之前的任务栏信息");
            }
            finally { await Close(player); }

            var disabled = new PlayerView(new LocalSelection([first])) { Silent = true };
            disabled.ApplySettings(new ViewerSettings(Input: new InputProfile(Taskbar: false)));
            var plain = disabled.Standalone();
            Show(plain);
            try
            {
                await Ready(disabled);
                TaskbarClick(plain, 2);
                await Task.Delay(250);
                Check(plain.TaskbarItemInfo == null && disabled.LastSample?.Paused == false,
                    "关闭任务栏功能后不注册按钮和进度");
            }
            finally { await Close(disabled); }

            var missing = new PlayerView(new LocalSelection([Path.Combine(temp.FullName, "已移除.mp4")])) { Silent = true };
            var failed = missing.Standalone();
            Show(failed);
            try
            {
                await Until(() => missing.Recovery.IsVisible, "错误页未显示");
                Check(failed.TaskbarItemInfo.ProgressState == TaskbarItemProgressState.Error &&
                    failed.TaskbarItemInfo.ThumbButtonInfos.All(b => !b.IsEnabled),
                    "播放失败时显示错误状态，禁止旧任务栏命令");
            }
            finally { await Close(missing); }
        }
        finally { temp.Delete(true); }
    }
}
