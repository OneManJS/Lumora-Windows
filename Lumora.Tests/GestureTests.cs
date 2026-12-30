using System.IO;
using System.Windows;
using System.Windows.Input;
using Lumora.Windows;
using Lumora.Windows.Playback;

internal static partial class Program
{
    private static async Task GestureChecksAsync(string folder)
    {
        var size = new Size(1000, 500);
        var press = new PicturePress(new Point(), size, 50, 7200, 64);
        press.Move(new Point(-6, -4), true, true, true);
        Check(press.Motion == PictureMotion.Pressed, "十个逻辑像素内的抖动不触发拖动");
        press.Move(new Point(100, 50), true, true, true);
        press.Move(new Point(200, 400), true, true, true);
        Check(press.Motion == PictureMotion.Scrub && press.Target == 110 && press.Volume == 64,
            "长片按五分钟一屏预览，换方向不误调音量");
        press.Move(new Point(-1200, 5), true, true, true);
        Check(press.Target == 0, "超出左边缘回到零秒");
        press = new PicturePress(new Point(), size, 25, 32, 64);
        press.Move(new Point(300, 0), true, true, true);
        Check(press.Target == 31, "短片保留片尾出画时间");
        press = new PicturePress(new Point(), size, 25, 32, 64);
        press.Move(new Point(300, 0), true, false, true);
        press.Move(new Point(0, 100), true, false, true);
        Check(press.Motion == PictureMotion.Ignored && press.Volume == 64 && press.Target == 25,
            "来宾横拖不能跳转，也不会中途切到音量");
        Check(new InputProfile(Picture: (PictureInput)50).Checked() == new InputProfile(), "非法手势枚举独立回退");

        var file = Path.Combine(folder, "回看练习.mp4");
        var player = new PlayerView(new LocalSelection([file, file])) { Silent = true };
        player.ApplySettings(new ViewerSettings(Speed: 1.25, HoldRate: 2.5, Volume: 46));
        var window = player.Standalone();
        Show(window);
        try
        {
            await Ready(player);
            await Until(() => player.LastSample?.Rate == 1.25, "常规倍速没有生效");
            Point start = new(420, 230);
            Point horizontal = new(start.X + player.VideoArea.ActualWidth * .35, start.Y);
            Point vertical = new(start.X, start.Y - player.VideoArea.ActualHeight * .2);
            player.BeginPicture(start, 1);
            await Until(() => player.LastSample is { Rate: 2.5, Paused: false }, "画面长按没有加速");
            player.MovePicture(vertical);
            await CapturePlayer(player, "picture-hold");
            player.EndPicture(vertical);
            await Until(() => player.LastSample is { Rate: 1.25, Paused: false, Volume: 46 }, "松手后误暂停或改变音量");
            Check(!player.VideoArea.IsMouseCaptured, "画面长按锁定倍速，松手恢复按下前的速度");
            player.BeginPicture(start, 1);
            player.EndPicture(start);
            await Until(() => player.LastSample?.Paused == true, "短按未暂停");
            player.BeginPicture(start, 1);
            player.EndPicture(start);
            player.BeginPicture(start, 2);
            await Task.Delay(370);
            Check(player.IsFullScreen && player.LastSample?.Paused == true, "双击切全屏，不执行前一次单击");
            SendKey(player, Key.F);
            player.Seek(15);
            await Until(() => player.LastSample is { Paused: true, Position: >= 14.95 and <= 15.1 }, "未到暂停参照帧");
            await Task.Delay(900);
            double initial = player.LastSample!.Position;
            player.BeginPicture(start, 1);
            player.MovePicture(horizontal);
            await CapturePlayer(player, "picture-scrub");
            Check(player.LastSample?.Position == initial && player.Timeline.Value > 37,
                "暂停时横向预览只改时间轴，不向内核定位");
            Check(SendKey(player, Key.Escape) && !player.IsStopping && !player.VideoArea.IsMouseCaptured &&
                player.Timeline.Value == initial, "Esc 取消横拖，保持原暂停位置");
            player.BeginPicture(start, 1);
            player.MovePicture(vertical);
            await CapturePlayer(player, "picture-volume");
            Check(player.LastSample?.Volume == 46, "调整音量松手前不放大声音");
            player.VideoArea.ReleaseMouseCapture();
            player.EndPicture(vertical);
            Check(player.Volume.Value == 46, "失去鼠标捕获取消调整");
            player.BeginPicture(start, 1);
            player.EndPicture(vertical);
            await Until(() => player.LastSample is { Volume: 66, Paused: true }, "纵向音量不正确");
            player.BeginPicture(start, 1);
            player.MovePicture(horizontal);
            player.EndPicture(horizontal);
            await Until(() => player.LastSample is { Position: > 37 and < 38, Paused: true }, "松手未精确定位");
            Click(player.PlayButton);
            player.BeginPicture(start, 1);
            await Until(() => player.LastSample?.Rate == 2.5, "换片前未进入加速");
            Click(player.NextItemButton);
            await Until(() => player.FileIndex == 1 && player.LastSample is { Rate: 1.25, Paused: false },
                "临时加速跨文件泄漏");
            Check(!player.VideoArea.IsMouseCaptured && player.Error == null, "切换文件终止手势，不带入原先的鼠标捕获");
        }
        finally { await Close(player); }
        var off = new PlayerView(file) { Silent = true };
        off.ApplySettings(new ViewerSettings(Input: new(Picture: PictureInput.ClickOnly)));
        Show(off);
        try
        {
            await Ready(off);
            off.BeginPicture(new Point(), 1);
            await Task.Delay(570);
            off.EndPicture(new Point(250, 10));
            await Task.Delay(350);
            Check(off.LastSample is { Rate: 1, Paused: false, Position: < 5 }, "关闭手势时拖动不会误播、加速或跳转");
        }
        finally { await Close(off); }
    }
}
