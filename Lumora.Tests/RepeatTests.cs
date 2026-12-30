using System.IO;
using System.Windows.Input;
using Lumora.Windows;
using Lumora.Windows.Playback;

internal static partial class Program
{
    private static async Task RepeatChecksAsync(string folder)
    {
        var temp = Directory.CreateTempSubdirectory("lumora-repeat-");
        try
        {
            var files = new[] { "01 海上微光", "02 星辰入夜", "03 晨曦初现" }
                .Select(name => Path.Combine(temp.FullName, name + ".mp4")).ToArray();
            foreach (var path in files) File.Copy(Path.Combine(folder, "回看练习.mp4"), path);
            var clock = new TimerClock();
            var player = new PlayerView(new LocalSelection(files)) { Silent = true, SleepClock = clock };
            player.ApplySettings(new ViewerSettings(Speed: 2, LocalAutoPlay: false));
            var host = player.Standalone();
            Show(host);
            try
            {
                await Ready(player);
                var mpv = player.Engine!;
                Check(player.Repeat == RepeatMode.None && mpv.Get("loop-file") == "no" && player.AutoPlay.IsChecked == false,
                    "默认不循环，沿用已有的连播偏好");
                SendKey(player, Key.E);
                await Until(() => player.RepeatButton.IsVisible && player.RepeatButton.IsEnabled, "队列未显示循环菜单");
                Click(player.RepeatButton);
                ClickEntry(player.ActiveMenu!, "单集循环");
                if (player.ActiveMenu != null) player.ActiveMenu.IsOpen = false;
                SendKey(player, Key.Escape);
                await Until(() => mpv.Get("loop-file") == "inf", "单集循环未提交给播放内核");
                for (int i = 1; i <= 2; i++)
                {
                    player.Seek(62.5);
                    await Until(() => player.LastSample!.Position > 62, "跳不到片尾");
                    Check(player.NextNotice?.Showing != true && !player.StopAuto.IsVisible && !player.AutoPlay.IsEnabled,
                        $"第 {i} 次单集循环，片尾不弹出下一集和倒计时");
                    await Until(() => player.LastSample is { Position: < 1, Paused: false }, "没有从头重播");
                    Check(player.Engine == mpv && player.FileIndex == 0 && !player.Completed && player.LastSample!.Rate == 2,
                        $"第 {i} 次越过片尾，原视频输出继续原速播放，没有换片");
                }
                await OpenTimer(player, "15 分钟");
                clock.Advance(TimeSpan.FromMinutes(16));
                await Until(() => player.LastSample?.Paused == true, "定时到点时单集循环没有暂停");
                Check(player.Repeat == RepeatMode.Item && mpv.Get("loop-file") == "inf", "到点暂停保留循环状态，不主动继续");
                SendKey(player, Key.Escape);
                SendKey(player, Key.N);
                await Until(() => player.FileIndex == 1 && player.LastSample is { Paused: true }, "手动切换未保留暂停");
                Check(player.Repeat == RepeatMode.None && player.Engine!.Get("loop-file") == "no" &&
                    player.AutoPlay.IsChecked == false && mpv.Video == player.Engine.Video, "复用内核切片仍清除单集循环并恢复原先的连播选择");
                SendKey(player, Key.N);
                await Until(() => player.FileIndex == 2 && player.LastSample is { Paused: true }, "没有切换到末项");
                SendKey(player, Key.E);
                Click(player.RepeatButton);
                ClickEntry(player.ActiveMenu!, "列表循环");
                if (player.ActiveMenu != null) player.ActiveMenu.IsOpen = false;
                Check(player.AutoPlay.IsChecked == true && player.NextItemButton.IsEnabled && player.Repeat == RepeatMode.List,
                    "列表循环会打开连播，末项仍能接播第一项");
                await CapturePlayer(player, "repeat-list");
                SendKey(player, Key.Escape);
                player.Seek(60);
                await Until(() => player.NextNotice?.Showing == true, "末项没有显示回到首项的预告");
                Check(player.NextNotice!.Badge.Text.Contains("1 / 3") && player.NextNotice.Title.Text.Contains("海上微光"),
                    "末项预告展示正确的首项标题和序号");
                Click(player.NextNotice.CancelNext);
                await Until(() => player.Repeat == RepeatMode.None && !player.NextItemButton.IsEnabled &&
                    !player.NextNotice.Showing, "取消预告应同时退出列表循环");
                player.SetRepeat(RepeatMode.List);
                player.Seek(62.5);
                await Until(() => player.LastSample!.Position > 62, "未到达循环测试位置");
                Click(player.PlayButton);
                await Until(() => player.FileIndex == 0 && player.LastSample is { Paused: false }, "末项自然结束未连播第一项");
                Check(player.Repeat == RepeatMode.List && player.AutoPlay.IsChecked == true && player.Engine!.Video == mpv.Video,
                    "列表末项正常回到第一项，复用输出且保留列表循环");
                Click(player.PlayButton);
                await Until(() => player.LastSample!.Paused, "循环播放后未暂停");
                player.SetRepeat(RepeatMode.Item);
                await OpenTimer(player, "播完当前文件就停");
                await Until(() => player.Engine!.Get("loop-file") == "no" && player.LastSample?.SleepTimerMode == "AfterItem",
                    "播完就停没有清除单集循环");
                player.SetRepeat(RepeatMode.List);
                SendKey(player, Key.A);
                Check(player.Repeat == RepeatMode.None && player.Engine!.Get("ab-loop-a") == "no",
                    "播完就停优先，不能被列表或片段循环覆盖");
                SendKey(player, Key.Escape);
                player.Seek(63);
                await Until(() => player.LastSample!.Position > 62, "播完停止前定位失败");
                Click(player.PlayButton);
                await player.Finished.WaitAsync(TimeSpan.FromSeconds(10));
                Check(player.Completed && player.FileIndex == 0 && player.Error == null, "自然完播时确实停止，没有进入下一项");
            }
            finally { if (!player.IsStopping) await Close(player); }
        }
        finally { temp.Delete(true); }
    }
}
