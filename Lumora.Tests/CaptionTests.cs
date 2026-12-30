using System.IO;
using System.Net;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Lumora.Windows;
using Lumora.Windows.Playback;
using Lumora.Windows.Server;

internal static partial class Program
{
    private static void CheckLanguageChoice()
    {
        Check(LanguagePreference.Normalize("zh_Hant_HK") == "cht" && LanguagePreference.Normalize("zh-Hans-CN") == "chs"
            && LanguagePreference.Normalize("zh-MO") == "cht" && LanguagePreference.Normalize("en-US") == "en"
            && LanguagePreference.Normalize("chi", "繁體中文") == "cht" && LanguagePreference.Normalize("und", "简中双语") == "chs"
            && LanguagePreference.Normalize("zh", "粵語 5.1") == "yue" && LanguagePreference.Normalize("und", "Friends") == null,
            "语言优先使用规范化标记，缺地区或语言时再读取标题");
        Track[] tracks =
        [
            new("1", "", true, 1, null, "eng", "Director Commentary", true),
            new("2", "", false, 2, null, "en-US", "English"),
            new("3", "", false, 3, null, "eng", "English 5.1", true)
        ];
        Track? Best(TrackHint preferred) => LanguagePreference.Match(tracks, preferred, TrackHint.From, t => t.Selected);
        Check(Best(new("en")) == tracks[2] && Best(TrackHint.From(tracks[0])) == tracks[0] &&
            Best(TrackHint.From(tracks[1])) == tracks[1] && Best(new("ja")) == null,
            "首选同语种默认正片，手选可明确保留评论音轨或同语种其他版本");
        var wanted = new TrackHint("chs");
        Check(wanted.Score(new("cht")) < 0 && wanted.Score(new("zh")) < wanted.Score(new("chs")) &&
            wanted.Score(new("chs", Forced: true, Default: true)) < wanted.Score(new("chs")),
            "简繁分开，同语种普通字幕优先于强制字幕");
    }

    private static void ClickEntry(ContextMenu menu, string label)
    {
        var entry = menu.Items.OfType<MenuItem>().Single(e => e.Header?.ToString()?.Contains(label) == true);
        if (!entry.IsEnabled) throw new InvalidOperationException($"{label} 不可选");
        entry.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    }

    private static async Task CheckCaptionsAsync(LibraryClient client, string file)
    {
        var item = await client.DetailsAsync("film3", None);
        var player = new PlayerView(client, new PlaybackTarget(item, item.MediaSources!.First()), 5) { Silent = true };
        player.ApplySettings(new ViewerSettings(SubtitleLanguage: "chs", SecondaryLanguage: "en"));
        Show(player);
        await Ready(player);
        var mpv = player.Engine!;
        bool Dual() => mpv.Get("sub-text")?.Contains("第一颗") == true &&
            mpv.Get("secondary-sub-text")?.Contains("first star") == true;
        await Until(Dual, "未能同时显示服务器中文和内嵌英语字幕");
        Click(player.PlayButton);
        await Until(() => player.LastSample is { Paused: true, Subtitle: 4 }, "副字幕错误地覆盖了主字幕上报索引");
        Check(mpv.Get("sid") != mpv.Get("secondary-sid") && player.SubtitleButton.Content.ToString() == "双字幕" &&
            mpv.Tracks("sub").Count == 2 && player.CaptionMenu(true).Items.OfType<MenuItem>().Count(e => !e.IsEnabled) == 1,
            "主副字幕同时出字，阻止同轨重复选择，主字幕按服务器索引上报");
        Click(player.More);
        Click(player.CaptionTab);
        await Until(() => player.LiveSignal.Text.Contains("副"), "字幕面板缺少副字幕信息");
        await Task.Delay(950);
        await CapturePlayer(player, "dual-captions");
        Click(player.More);
        await CapturePlayer(player, "bilingual");
        await CheckScreenshotsAsync(player, Path.GetDirectoryName(file)!);
        ClickEntry(player.CaptionMenu(false), "台词本");
        await Until(() => player.Dialogue is { Live: false, Current.Text: "第一颗星星亮了。" },
            "未能复用播放中收到的服务器外挂字幕");
        Check(player.Dialogue!.Total == 1 && mpv.Tracks("sub").Count == 2, "台词本复用当前播放的服务器外挂字幕，不重复加载轨道");
        mpv.SetNumber("sub-delay", .3);
        mpv.SetNumber("secondary-sub-delay", -.2);
        mpv.SetNumber("secondary-sub-pos", 8);
        await Until(() => mpv.Number("sub-delay") == .3 && mpv.Number("secondary-sub-delay") == -.2 &&
            mpv.Number("secondary-sub-pos") == 8, "主副字幕独立校时和位置未生效");
        ClickEntry(player.CaptionMenu(true), "主副互换");
        await Until(() => mpv.Get("secondary-sub-text")?.Contains("第一颗") == true &&
            mpv.Get("sub-text")?.Contains("first star") == true && player.LastSample?.Subtitle == 3,
            "互换主副字幕后轨道或上报不正确");
        Check(mpv.Number("sub-delay") == -.2 && mpv.Number("secondary-sub-delay") == .3 && mpv.Number("secondary-sub-pos") == 8,
            "互换时延迟跟随字幕，位置仍按主副角色保留");
        await Until(() => player.Dialogue is { Live: true, Current.Text: "The first star is out." },
            "内嵌英语字幕未替代旧台词");
        Check(player.Dialogue!.Total == 1 && player.Dialogue.Summary.Text.Contains("已收录"),
            "内嵌字幕只收录已显示的文字并标明搜索范围");
        SendKey(player, Key.Escape);
        await Until(() => player.NextItemButton.IsEnabled, "选集未完成");
        var firstMenu = player.CaptionMenu(false);
        Click(player.NextItemButton);
        await Until(() => player.CurrentId == "film6" && player.Engine != null && player.Engine != mpv, "换集失败");
        await Ready(player);
        mpv = player.Engine!;
        await Until(() => mpv.Tracks("sub").Any(t => t.Secondary) &&
            mpv.Get("secondary-sub-text")?.Contains("第一颗") == true && player.LastSample?.Subtitle == 4,
            "下一集没有按语言重新载入主副字幕");
        Check(mpv.Tracks("sub").Single(c => c.Secondary).ExternalFile?.EndsWith("/5.vtt") == true &&
            mpv.Number("secondary-sub-delay") == 0 && mpv.Number("sub-delay") == 0,
            "换集后服务器外挂字幕从索引 4 改为 5，新一集不沿用旧校时");
        Check(mpv.Get("sub-color") == "#CCFFFFFF" && mpv.Number("sub-hdr-peak") == 300,
            "切集沿用播放中调节的文字不透明度和 HDR 亮度参数");
        ClickEntry(firstMenu, "关闭字幕");
        await Task.Delay(300);
        Check(mpv.Get("secondary-sub-text")?.Contains("第一颗") == true && mpv.Get("sid") == "1",
            "上一集迟到的关闭字幕操作不能清除本集两轨字幕");
        ClickEntry(player.CaptionMenu(true), "关闭副字幕");
        await Until(() => mpv.Get("secondary-sid") == "no" && mpv.Get("sid") == "1", "未能单独关闭副字幕");

        var local = Path.Combine(Path.GetDirectoryName(file)!, "校对 · 繁體中文.cht.srt");
        await File.WriteAllTextAsync(local, "1\n00:00:00,000 --> 00:01:25,000\n第一顆星星亮了。\n");
        player.AddLocalSubtitle(local, true);
        player.AddLocalSubtitle(local, true);
        await Until(() => mpv.Tracks("sub").Any(t => t.Secondary && t.ExternalFile == local) &&
            mpv.Get("secondary-sub-text")?.Contains("第一顆") == true, "未加载本地副字幕");
        Check(mpv.Tracks("sub").Count == 3 && mpv.Get("sid") == "1", "重复载入同一文件只增加一轨，主字幕不变");
        mpv.SetNumber("secondary-sub-delay", .4);
        mpv.SetNumber("secondary-sub-pos", 10);
        await Until(() => mpv.Number("secondary-sub-delay") == .4 && mpv.Number("secondary-sub-pos") == 10, "副字幕调整未确认");
        mpv.Command("stop");
        await Until(() => player.Recovery.IsVisible, "未出现字幕恢复测试的重试页");
        Click(player.RetryPlayback);
        await Ready(player);
        mpv = player.Engine!;
        await Until(() => mpv.Get("secondary-sub-text")?.Contains("第一顆") == true &&
            mpv.Get("sub-text")?.Contains("first star") == true, "重试丢失主字幕或本地副字幕");
        Check(mpv.Number("secondary-sub-delay") == .4 && mpv.Number("secondary-sub-pos") == 10,
            "新会话恢复已授权的本地副字幕和副字幕校时");
        Check(mpv.Get("sub-color") == "#CCFFFFFF" && mpv.Number("sub-hdr-peak") == 300,
            "播放中断后重试保留字幕外观");
        ClickEntry(player.CaptionMenu(false), "关闭字幕");
        await Until(() => mpv.Get("sid") == "no" && mpv.Get("secondary-sid") == "no", "关闭字幕未同时关闭两轨");
        Click(player.PreviousItemButton);
        await Until(() => player.CurrentId == "film3" && player.Engine != mpv && player.Engine != null, "返回上一集失败");
        await Ready(player);
        Check(player.Engine!.Get("sid") == "no" && player.Engine.Get("secondary-sid") == "no" &&
            player.Engine.Tracks("sub").All(c => c.ExternalFile == null), "关闭字幕后切集不额外拉取字幕或加载本地文件");
        await Close(player);
    }

    private sealed class SubtitleHandler() : DelegatingHandler(new SocketsHttpHandler
    {
        AllowAutoRedirect = false, UseCookies = false
    })
    {
        internal readonly TaskCompletionSource Requested = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Allow = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal bool Reject;
        internal int Reads;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.RequestUri!.AbsolutePath.Contains("/Subtitles/"))
            {
                Interlocked.Increment(ref Reads);
                Requested.TrySetResult();
                await Allow.Task.WaitAsync(ct);
                if (Reject) return new HttpResponseMessage(HttpStatusCode.NotFound);
            }
            return await base.SendAsync(request, ct);
        }
    }

    private static async Task CheckCaptionNetworkAsync(string address)
    {
        using var io = new SubtitleHandler();
        using var client = new LibraryClient(new Uri(address), "windows-captions", io);
        await client.LoginAsync("admin", Environment.GetEnvironmentVariable("LUMORA_TEST_PASSWORD")!, None);
        var item = await client.DetailsAsync("film3", None);
        var first = new PlayerView(client, new PlaybackTarget(item, item.MediaSources![0]), 5) { Silent = true };
        first.ApplySettings(new ViewerSettings(SubtitleLanguage: "en"));
        Show(first);
        await Ready(first);
        var engine = first.Engine!;
        Check(io.Reads == 0, "已有匹配内嵌轨时不拉取未选择的外挂字幕");
        ClickEntry(first.CaptionMenu(true), "服务器");
        await io.Requested.Task.WaitAsync(TimeSpan.FromSeconds(5));
        ClickEntry(first.CaptionMenu(true), "服务器");
        first.DisableSecondary();
        io.Allow.TrySetResult();
        await Until(() => engine.Tracks("sub").Count == 2, "未收到迟到的外挂字幕轨道");
        await Task.Delay(250);
        Check(io.Reads == 1 && engine.Get("secondary-sid") == "no" && engine.Get("sid") == "1",
            "慢请求中重复选择只取一次，手动关闭后迟到字幕不会抢回显示");
        ClickEntry(first.CaptionMenu(true), "服务器");
        await Until(() => engine.Get("secondary-sid") == "2", "未复用已载入的服务器字幕");
        Check(io.Reads == 1, "再次选择已加载字幕不重复回源");
        await Close(first);

        io.Reject = true;
        var failed = new PlayerView(client, new PlaybackTarget(item, item.MediaSources![0]), 5) { Silent = true };
        failed.ApplySettings(new ViewerSettings(SubtitleLanguage: "en", SecondaryLanguage: "chs"));
        Show(failed);
        await Ready(failed);
        await Until(() => failed.Info.Text.Contains("副字幕载入失败"), "字幕请求失败没有单独提示");
        Check(failed.Engine!.Get("sid") == "1" && failed.Engine.Get("secondary-sid") == "no" &&
            !failed.Recovery.IsVisible && failed.Error == null, "外挂字幕 404 不影响主字幕和视频播放");
        await Close(failed);
    }

    private static async Task CheckTrackMemoryAsync(LibraryClient client)
    {
        var first = await client.DetailsAsync("film3", None);
        var next = await client.DetailsAsync("film6", None);
        var memory = new TrackMemory();
        var player = new PlayerView(client, new PlaybackTarget(first, first.MediaSources![0]), 4)
            { Silent = true, Memory = memory };
        var settings = new ViewerSettings(AudioLanguage: "zh", SubtitleLanguage: "off");
        player.ApplySettings(settings);
        Show(player);
        await Ready(player);
        player.SelectAudio(player.Engine!.Tracks("audio").Single(t => t.Language == "eng"));
        ClickEntry(player.CaptionMenu(false), "服务器");
        await Until(() => player.LastSample is { Audio: 2, Subtitle: 4 }, "尚未记住英语音轨和服务器字幕");
        await Close(player);
        Check(memory.Recall(next) is { Audio.Language: "en", Main.Language: "chs", Main.External: true } &&
            memory.Recall(next with { SeriesId = "other" }) == null && new TrackMemory().Recall(next) == null,
            "选轨记忆按登录窗口和剧集隔离，不依赖轨道编号");
        var reopened = new PlayerView(client, new PlaybackTarget(next, next.MediaSources![0]), 4)
            { Silent = true, Memory = memory };
        reopened.ApplySettings(settings);
        Show(reopened);
        await Ready(reopened);
        await Until(() => reopened.LastSample is { Audio: 3, Subtitle: 5 }, "新播放器没有恢复上一集手动选择");
        await Close(reopened);
        var overridePlayer = new PlayerView(client, new PlaybackTarget(next, next.MediaSources![0]), 4)
            { Silent = true, Memory = memory };
        overridePlayer.ApplySettings(settings, next.MediaSources[0].MediaStreams!.First(t => t.Type == "Audio"), subtitlesOff: true);
        Show(overridePlayer);
        await Ready(overridePlayer);
        await Until(() => overridePlayer.LastSample is { Audio: 1, Subtitle: -1 }, "详情手选没有覆盖上次偏好");
        Check(memory.Recall(next) is { Main.Language: "off", Audio.Language: "zh" },
            "详情明确指定的音轨和关闭字幕优先，并可替换旧记忆");
        await Close(overridePlayer);
        for (int i = 0; i < 64; i++)
            memory.Remember(next with { SeriesId = $"show-{i}" }, row => row with { Audio = new("ja") });
        Check(memory.Recall(next) == null && memory.Recall(next with { SeriesId = "show-0" }) != null,
            "只保留最近 64 部作品的手选记录");
    }
}
