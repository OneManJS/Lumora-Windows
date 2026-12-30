using System.IO;
using System.Windows;
using System.Windows.Input;
using Lumora.Windows;
using Lumora.Windows.Playback;
using Lumora.Windows.Server;

internal static partial class Program
{
    private static async Task ShortNoticeChecksAsync(string folder)
    {
        Check(PlayerView.PreviewTail(60) == 15 && PlayerView.PreviewTail(2700) == 15 &&
            PlayerView.PreviewTail(0) == 0 && PlayerView.PreviewTail(double.NaN) == 0 &&
            PlayerView.PreviewTail(15) == 3.75, "长视频最后十五秒预告，短片只占最后四分之一");
        var file = Path.Combine(folder, "AVC.mp4");
        var view = new PlayerView(new LocalSelection([file, file])) { Silent = true };
        view.ApplySettings(new ViewerSettings());
        Show(view);
        try
        {
            await Ready(view);
            Click(view.PlayButton);
            await Until(() => view.LastSample?.Paused == true, "短片未暂停");
            var duration = view.Timeline.Maximum;
            Check(duration < 10 && view.NextNotice == null && !view.StopAuto.IsVisible, "四秒短片首帧无片尾提示");
            view.Seek(duration * .69);
            await Until(() => view.LastSample!.Position > duration * .65, "未到短片中后段");
            Check(!view.StopAuto.IsVisible && view.NextNotice == null, "过半时仍不提前打扰");
            view.Seek(duration * .79);
            await Until(() => view.NextNotice?.Showing == true, "预告未按片长缩短");
            var next = view.NextNotice!;
            Check(next.Fill.Width is > 208 and < 290 && next.Note.Text == "已暂停",
                "短片倒计时按实际预告长度绘制，暂停时保持正确比例");
            Click(view.PlayButton);
            await Until(() => view.FileIndex == 1 && view.LastSample?.Position > 0, "短片没有自然连播");
            Check(!next.Showing && !view.StopAuto.IsVisible, "最后一项不残留前一个短片的预告");
        }
        finally { await Close(view); }
    }

    private static async Task NoticeChecksAsync(string address, string file)
    {
        using var client = new LibraryClient(new Uri(address), "windows-notices");
        await client.LoginAsync("admin", Environment.GetEnvironmentVariable("LUMORA_TEST_PASSWORD")!, None);
        var item = await client.DetailsAsync("film3", None);
        var player = new PlayerView(client, new PlaybackTarget(item, item.DefaultSource), 31.25) { Silent = true };
        player.ApplySettings(new ViewerSettings(AutoPlay: true));
        var host = player.Standalone();
        Show(host);
        try
        {
            await Ready(player);
            Click(player.PlayButton);
            await Until(() => player.LastSample?.Paused == true && player.JumpNotice?.Showing == true, "续播提示未出现");
            var point = player.JumpNotice!;
            await CapturePlayer(player, "resume-action");
            Check(point.Note.Text.Contains("00:31") && point.Act.Content as string == "从头播放" &&
                !player.UseReturnPoint(true), "续播提示使用实际起播点，Ctrl+Z 不误触从头播放");
            var initial = player.LastSample!.Position;
            Click(point.Act);
            await Until(() => player.LastSample is { Paused: true, Position: < .1 } &&
                point.Showing && point.Act.Content as string == "返回原处", "未从头播放或不支持撤销");
            Check(player.UseReturnPoint(true), "从头播放后仍能返回刚才的位置");
            await Until(() => player.LastSample is { Paused: true } p && Math.Abs(p.Position - initial) < .05,
                "撤销后未回到暂停位置");
            Check(!point.Showing && !player.UseReturnPoint(true), "撤销只能使用一次");
            player.Seek(4);
            await Until(() => player.Skip.IsVisible && player.LastSample?.Position is > 3.95 and < 4.1, "片头未显示");
            Click(player.Skip);
            await Until(() => point.Showing && player.LastSample?.Position is > 15.4 and < 15.6, "短片头手动跳过无法撤销");
            Click(point.Act);
            await Until(() => player.LastSample?.Position is > 3.95 and < 4.1, "未撤销跳过");
            Check(!point.Showing && player.Skip.IsVisible, "跳回片头保留手动跳过入口");
            player.Seek(44);
            await Until(() => point.Showing && player.LastSample?.Position is > 43.95 and < 44.1, "大幅跳转提示缺失");
            await CapturePlayer(player, "undo-action");
            Click(point.Dismiss);
            Check(!point.Showing && !player.UseReturnPoint(true), "收起提示不会残留撤销操作");
            player.Seek(75);
            await Until(() => player.NextNotice is { Showing: true, Artwork.Source: not null }, "片尾预告或剧照缺失");
            var next = player.NextNotice!;
            Check(next.Title.Text == "归途" && next.Badge.Text.Contains("第 2 集") && next.Note.Text == "已暂停" &&
                (await client.DetailsAsync("film6", None)).ResumeTicks == 0, "片尾显示下一集剧照和集号，预告没有创建进度");
            await CapturePlayer(player, "next-paused");
            host.Width = host.MinWidth;
            host.Height = host.MinHeight;
            await Task.Delay(280);
            await CapturePlayer(player, "next-small");
            Check(next.Offset.X > 0 && next.Offset.Y > 0 && next.Offset.X + next.ActualWidth <= player.VideoArea.ActualWidth &&
                next.Offset.Y + next.ActualHeight < player.VideoArea.ActualHeight && next.Note.ActualWidth >= 67 &&
                next.Act.ActualHeight >= 25, "最小窗口下片尾内容与两个按钮均落在视频范围内");
            host.Width = 1180;
            host.Height = 760;
            Click(player.PlayButton);
            await Until(() => next.Note.Text.Contains("秒后播放"), "倒计时未恢复");
            await CapturePlayer(player, "next-playing");
            Click(next.CancelNext);
            Check(!next.Showing && player.AutoPlay.IsChecked == false && next.Artwork.Source == null,
                "取消连播同时撤下片尾预告和图片");
            Click(next.Act);
            Check(player.CurrentId == item.Id, "收起后的立即播放按钮不能切集");
            player.AutoPlay.IsChecked = true;
            await Until(() => next.Showing, "重新打开连播后未恢复");
            Click(next.Act);
            await Until(() => player.CurrentId == "film6" && player.LastSample is { Paused: false, Position: > 0 },
                "立即播放未开始下一集");
            Check(!next.Showing && !point.Showing && player.LastSample!.Position < 5 && !player.UseReturnPoint(true),
                "手动切集不继承上一集的预告与跳转位置");
        }
        finally { await Close(player); }
        string second = Path.Combine(Path.GetDirectoryName(file)!, "第二个视频 · 加长片名压缩测试 夕阳过后 2026.mkv");
        File.Copy(file, second);
        var local = new PlayerView(new LocalSelection([file, second])) { Silent = true };
        local.ApplySettings(new ViewerSettings(Speed: 2));
        Show(local);
        try
        {
            await Ready(local);
            Click(local.PlayButton);
            await Until(() => local.LastSample?.Paused == true, "本地未暂停");
            local.Seek(72);
            await Until(() => local.NextNotice?.Showing == true && local.JumpNotice?.Showing == true, "本地片尾信息缺失");
            var card = local.NextNotice!;
            await CapturePlayer(local, "next-local");
            Check(card.Title.Text == Path.GetFileName(second) && card.Badge.Text.Contains("2 / 2") &&
                card.Note.Text == "已暂停", "本地预告不展示完整路径，片尾暂停不继续倒数");
            Click(card.Act);
            await Until(() => local.FileIndex == 1 && local.LastSample is { Paused: false, Rate: 2 },
                "本地队列暂停后立即播放下一项未恢复");
            local.Seek(75);
            await Until(() => local.LastSample?.Position >= 75, "最后一项定位失败");
            Check(!card.Showing && !local.StopAuto.IsVisible, "本地队列最后一项不展示连播");
        }
        finally { await Close(local); }
    }
}
