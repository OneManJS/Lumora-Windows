using System.IO;
using System.Net.Http;
using System.Windows;
using Lumora.Windows;
using Lumora.Windows.Playback;
using Lumora.Windows.Server;

internal static partial class Program
{
    private static async Task PlaybackChecksAsync(string address, string file)
    {
        using var client = new LibraryClient(new Uri(address), "windows-player");
        await client.LoginAsync("admin", Environment.GetEnvironmentVariable("LUMORA_TEST_PASSWORD")!, None);
        await CheckVersionReturnAsync(address, file);
        await CheckSavedTracksAsync(address, file);
        CheckSegments();
        var path = Path.Combine(Path.GetDirectoryName(file)!, "播放偏好.json");
        var pane = new SettingsPane(new ViewerSettings(), "验收", v => v.Write(path), null);
        Check(pane.SkipIntro.IsChecked == false && pane.SkipCredits.IsChecked == false, "初始设置只提供手动跳过");
        pane.SkipIntro.IsChecked = pane.SkipCredits.IsChecked = true;
        Click(pane.Save);
        var options = ViewerSettings.Read(path);
        Check(options.AutoSkipIntro && options.AutoSkipCredits, "通过偏好设置独立保存片头、片尾自动跳过");
        await CheckMarkersAsync(client, options);
        CheckLanguageChoice();
        await CheckCaptionsAsync(client, file);
        await CheckCaptionNetworkAsync(address);
        await CheckTrackMemoryAsync(client);
        await CheckVersionsAsync(address);
        await CheckResumeActionsAsync(address, file);
    }

    private static void CheckSegments()
    {
        Chapter[] mixed =
        [
            new(50_000_000, null, "IntroEnd"), new(0, null, "IntroStart"), new(0, null, "IntroStart"),
            new(10_000_000, null, "Chapter"), new(-1, null, "CreditsStart"), new(80_000_000, null, "CreditsEnd"),
            new(120_000_000, null, "introend"), new(70_000_000, null, " IntroStart "),
            new(760_000_000, null, "CreditsStart"), new(850_000_000, null, "CreditsEnd")
        ];
        var parts = Segment.FromChapters(mixed);
        Check(parts is [{ From: 0, To: 5 }, { From: 7, To: 12 }, { From: 76, To: 85 }] &&
            parts[2].Destination(85) == 84 && parts[2].Destination(98) == 85 && parts[2].Destination(82) == null &&
            parts[1].Destination(12) == null, "解析乱序、重复、多段和无效标记，保留片尾彩蛋与最后一秒");
        var timer = new SkipCountdown();
        int? Tick(long now, bool playing = true) => timer.Update(parts[0], true, playing, now);
        Check(Tick(0) == 3 && Tick(4500, false) == 3 && Tick(9000) == 3, "暂停和挂起不跳过片头");
        for (var i = 1; i < 12; i++) Tick(9000 + 250 * i);
        Check(Tick(12000) == 0 && Tick(13000) == null && timer.Update(null, true, true, 15000) == null &&
            Tick(15200) == null, "同一标记倒计时只触发一次");
        timer.Reset();
        timer.ManualSeek(1, parts);
        Check(Tick(20000) == null && timer.Update(parts[1], true, true, 20200) == 3, "拖入的片段手动跳过，后续片段仍可自动");
        Check(timer.Update(parts[1], false, true, 20300) == null &&
            timer.Update(parts[1], true, true, 20400) == null, "进入房间后取消自动跳过");
    }

    private static async Task CheckMarkersAsync(LibraryClient client, ViewerSettings options)
    {
        var first = await client.DetailsAsync("film3", None);
        var source = first.MediaSources!.First();
        var player = new PlayerView(client, new PlaybackTarget(first, source), 0) { Silent = true };
        Check(Segment.FromChapters(player.Target!.Chapters) is [{ From: 0, To: 15.5 }, { From: 73, To: 85 }],
            "从真实拾光详情取得当前播放版本的片头、片尾");
        player.ApplySettings(options);
        Show(player);
        await Ready(player);
        await Until(() => player.Skip.IsVisible && player.Skip.Content.ToString()!.StartsWith("保留片头"), "首帧后未开始倒计时");
        Click(player.PlayButton);
        await Until(() => player.LastSample?.Paused == true, "暂停未生效");
        Check(player.Timeline.Value < 3 && player.Chapters.IsVisible && player.TimelineMarks.Children.Count == 3,
            "首帧未提前跳过，仅有片头片尾也能展示时间轴和章节菜单");
        player.SetPreview(7, 40);
        Check(player.PositionHint.Text.Contains("片头"), "时间轴预览标出片头");
        await CapturePlayer(player, "intro");
        Click(player.Skip);
        await Until(() => Equals(player.Skip.Content, "跳过片头"), "取消自动跳过未生效");
        Check(player.Timeline.Value < 5, "点击保留不改变暂停位置");
        player.OpenSkipEditor();
        var editor = player.SkipPanel!;
        await Until(() => editor.IsVisible, "媒体库片段设置未显示");
        editor.Intro.Text = "20";
        editor.Credits.Text = "8";
        Click(editor.Apply);
        Check(player.MarkedSegments is [{ Personal: false, To: 15.5 }, { Personal: false, From: 73 }] &&
            !player.OptionsPanel.IsVisible, "真实服务器标记优先于自定时长，不改动原有片段");
        Click(player.Skip);
        await Until(() => player.LastSample is { Position: >= 15.4 and <= 15.7, Paused: true }, "手动跳过与暂停冲突");
        player.Seek(1);
        await Until(() => player.LastSample is { Position: >= .9 and <= 1.2 } && player.Skip.IsVisible, "重看未显示手动跳过");
        Check(Equals(player.Skip.Content, "跳过片头"), "拖回片头重看时不再自动跳过");
        player.AutoPlay.IsChecked = true;
        var window = Window.GetWindow(player);
        window.Width = 820;
        window.Height = 480;
        player.Seek(78);
        await Until(() => player.StopAuto.IsVisible && Equals(player.Skip.Content, "跳过片尾"), "片尾标记与连播冲突");
        await CapturePlayer(player, "credits-small");
        var stop = player.StopAuto.TranslatePoint(new Point(player.StopAuto.ActualWidth, 0), player).X;
        Check(stop <= player.BackTen.TranslatePoint(new Point(), player).X, "窄窗跳过片尾和取消连播均未遮挡播放操作");
        Click(player.StopAuto);
        Click(player.Skip);
        await Until(() => player.LastSample is { Position: >= 83.8 and < 84.3 }, "片尾恰在视频末尾不能跳过");
        await Close(player);
        Check(!player.Completed, "暂停状态跳过片尾后立即退出不会伪造自然结束");

        var auto = new PlayerView(client, new PlaybackTarget(first, source), 0) { Silent = true };
        auto.ApplySettings(options with { AutoPlay = true });
        Show(auto);
        await Ready(auto);
        await Until(() => auto.LastSample is { Position: >= 15.4 and < 18 }, "自动片头未在倒计时后跳转", 6500);
        auto.Seek(72.4);
        await Until(() => auto.Skip.IsVisible && auto.Skip.Content.ToString()!.StartsWith("保留片尾"), "未触发自动片尾倒计时");
        await Until(() => auto.CurrentId == "film6", "自动跳片尾未自然切换下一集", 9500);
        await Ready(auto);
        Check(!auto.Skip.IsVisible && auto.Timeline.Value < 4 && (await client.DetailsAsync(first.Id, None)).UserData?.Played == true,
            "片尾跳过后自然连播，下一集不沿用上集标记");
        await Close(auto);

        await CheckFastEndingAsync(client, first, options);
    }

    private static async Task CheckTransitionsAsync(string address)
    {
        using var client = new LibraryClient(new Uri(address), "windows-transitions");
        await client.LoginAsync("admin", Environment.GetEnvironmentVariable("LUMORA_TEST_PASSWORD")!, None);
        var first = await client.DetailsAsync("film3", None);
        var next = await client.DetailsAsync("film6", None);
        int early = 0;
        double[] positions = [0, .25, 1.5, 5, 17.25, 43];
        for (int i = 0; i < positions.Length * 3; i++)
        {
            double at = positions[i % positions.Length];
            var target = new PlaybackTarget(next, next.DefaultSource);
            // 新会话的占位零不会清除旧位置。归零需先有同一会话的非零进度，再明确回到开头。
            async Task Record(string path, double seconds) => await client.WriteAsync(HttpMethod.Post, path,
                new { target.ItemId, MediaSourceId = target.SourceId, PlaySessionId = target.SessionId,
                    PositionTicks = TimeSpan.FromSeconds(seconds).Ticks, IsPaused = true }, None);
            if (at == 0) await Record("Sessions/Playing/Progress", 10);
            await Record("Sessions/Playing/Progress", at);
            await Record("Sessions/Playing/Stopped", at);
            client.Recent.Clear();
            if ((await client.DetailsAsync(next.Id, None)).ResumeTicks != TimeSpan.FromSeconds(at).Ticks)
                throw new InvalidOperationException($"未能设置下一集续播点 {at:0.##} 秒");
            if (await CheckFastEndingAsync(client, first, new ViewerSettings(), at)) early++;
        }
        Console.WriteLine($"连播观测 · {positions.Length * 3} 轮，时间轴先于有效采样可用 {early} 轮");
        var last = new PlayerView(client, new PlaybackTarget(next, next.DefaultSource), 0) { Silent = true };
        last.ApplySettings(new ViewerSettings(Speed: 1.5, AutoPlay: false));
        Show(last);
        try
        {
            await Ready(last);
            await Until(() => last.PlayingPage != null && last.LastSample != null, "未读到末集所在季");
            var session = last.Target!.SessionId;
            var output = last.Engine!.Video;
            last.SetRepeat(RepeatMode.List);
            last.Seek(74);
            await Until(() => last.NextNotice?.Showing == true && last.NextNotice.Title.Text == first.Name,
                "本季末集未预告第一集");
            Check(last.NextNotice!.Badge.Text.Contains("第 1 集"), "本季循环显示真实首集序号");
            last.Seek(83);
            await Until(() => last.CurrentId == first.Id && last.LastSample is { Paused: false, Rate: 1.5 },
                "本季播完没有回到第一集");
            Check(last.PlayingPage?.View.Season == first.SeasonId && last.Repeat == RepeatMode.List &&
                last.Engine!.Video == output && last.Target!.SessionId != session,
                "本季末集自然回到第一集，重新建立会话、保留输出和倍速");
        }
        finally { await Close(last); }
    }

    private static async Task<bool> CheckFastEndingAsync(LibraryClient client, MediaItem first, ViewerSettings options,
        double? expectedStart = null)
    {
        var initial = new PlaybackTarget(first, first.DefaultSource);
        var tail = new PlayerView(client, initial, 0) { Silent = true };
        tail.ApplySettings(options with { AutoPlay = true, AutoSkipIntro = false, Speed = 3 });
        Show(tail);
        await Ready(tail);
        await Until(() => tail.NextItemButton.IsEnabled && tail.LastSample?.Rate == 3, "连播测试未就绪");
        tail.Seek(tail.Timeline.Maximum);
        await Until(() => tail.CurrentId == "film6" || tail.Error != null, "直接拖至末尾未能连播", 5500);
        await Ready(tail);
        var start = TimeSpan.FromTicks(tail.Target!.Item.ResumeTicks).TotalSeconds;
        var firstSample = tail.LastSample;
        var timeline = tail.Timeline.Value;
        var seeking = tail.Engine?.Get("seeking");
        // 续播起点可能已显示在时间轴上，内核仍在定位。必须等实际出帧并产生可上报的进度。
        await Until(() => tail.LastSample is { Rate: 3 } || tail.Error != null, "下一集未确认三倍速播放进度", 2500);
        var sample = tail.LastSample;
        Console.WriteLine($"连播核对 · 续播点 {start:F3}，时间轴 {timeline:F3}，定位 {seeking}，" +
            $"初次采样 {firstSample?.Position.ToString("F3") ?? "无"}，确认位置 {sample?.Position:F3}");
        Check(tail.CurrentId == "film6" && tail.Target.SessionId != initial.SessionId && tail.Error == null &&
            !tail.IsStopping && sample is { Rate: 3, Paused: false } && Math.Abs(sample.Position - start) < 2 &&
            (expectedStart == null ? sample.Position < 6 : Math.Abs(start - expectedStart.Value) < .01),
            "三倍速从片头直接定位到末尾，经真实结束事件切换下一集");
        await Close(tail);
        return firstSample == null;
    }
}
