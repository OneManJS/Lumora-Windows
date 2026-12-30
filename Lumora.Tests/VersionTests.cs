using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Lumora.Windows;
using Lumora.Windows.Playback;
using Lumora.Windows.Server;

internal static partial class Program
{
    private sealed class VersionHandler() : DelegatingHandler(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
    {
        internal volatile string? Reject;
        internal ConcurrentQueue<(string Session, string Path, string Item, string Source, bool Ended)> Reports { get; } = new();
        internal ConcurrentQueue<string> Streams { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/stream"))
            {
                Streams.Enqueue(path);
                if (Reject != null && path.Contains($"/{Reject}/")) return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            }
            if (path.Contains("/Sessions/Playing") && request.Content != null)
            {
                using var json = JsonDocument.Parse(await request.Content.ReadAsStringAsync(ct));
                var data = json.RootElement;
                string Read(string name) => data.GetProperty(name).GetString()!;
                if (path.EndsWith("/Stopped")) await Task.Delay(350, ct);
                Reports.Enqueue((Read("PlaySessionId"), path, Read("ItemId"), Read("MediaSourceId"),
                    data.GetProperty("PlayedToCompletion").GetBoolean()));
            }
            return await base.SendAsync(request, ct);
        }
    }

    private static async Task CheckVersionsAsync(string address)
    {
        using var io = new VersionHandler();
        using var client = new LibraryClient(new Uri(address), "windows-versions", io);
        await client.LoginAsync("admin", Environment.GetEnvironmentVariable("LUMORA_TEST_PASSWORD")!, None);
        var movie = await client.DetailsAsync("film0", None);
        var versions = movie.MediaSources!;
        Console.WriteLine($"版本 · {string.Join("，", versions.Select(v => $"{v.ItemId} / {v.Type} / {v.RunTimeTicks}"))}");
        var main = versions.Single(s => s.ItemId == "film0");
        var alt = versions.Single(s => s.ItemId == "film4");
        var shortCut = versions.Single(s => s.ItemId == "film5");
        var sorted = movie with { MediaSources = [shortCut, alt, main] };
        Check(sorted.DefaultSource == main && sorted.DefaultSource.Type == "Default" &&
            shortCut.ResumeAt(29) == 0 && alt.ResumeAt(29) == 29 &&
            new PlaybackTarget(sorted, alt with { MediaStreams = null }).Streams.Length == 0,
            "播放和续播遵守服务器默认版本，列表顺序不影响选择，短版和缺失轨道不借用主版本");
        var memory = new PlaybackPositions();
        var stop = memory.Remember(new PlaybackTarget(sorted, main), new Sample(27, 85, false, 1, 80, false, 2, -1), false);
        Check(memory.Merge(sorted, 0).ResumeTicks == stop.Ticks, "默认版本排在列表末尾时仍可合并待写入的本机进度");
        using var detail = new DetailPane(client, sorted with { ImageTags = null, BackdropImageTags = null },
            null, 177, _ => { }, (_, _) => { }, ex => throw ex, () => { });
        Check(detail.SelectedSource == main, "打开详情与直接播放使用相同的默认版本");
        var shorter = sorted with
        {
            Id = shortCut.ItemId!, RunTimeTicks = shortCut.RunTimeTicks,
            UserData = new WatchState(430_000_000, false, false), ImageTags = null, BackdropImageTags = null,
            MediaSources = [shortCut with { Type = "Default" }, alt]
        };
        using var chosen = new DetailPane(client, shorter, null, 177, _ => { }, (_, _) => { }, ex => throw ex, () => { });
        Check(chosen.StartPosition == 0 && chosen.Meta.Text.Contains("12 秒"), "短版详情不提供超出片长的续播点");
        var staleAudio = chosen.TrackMenu(chosen.Audio);
        chosen.RestorePlayedVersion(new PlaybackTarget(shorter, alt));
        ((MenuItem)staleAudio.Items[1]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Check(chosen.StartPosition == 43 && chosen.Meta.Text.Contains("1 分 25 秒") && chosen.SelectedAudio == null,
            "从短版回到长版后按实际片长显示进度和时长，失效的详情选轨菜单不能写入新版本");

        var initial = new PlaybackTarget(sorted, main);
        var player = new PlayerView(client, initial, 29) { Silent = true };
        player.ApplySettings(new ViewerSettings(Prebuffer: PrebufferMode.Short, Speed: 1.25));
        Show(player);
        await Ready(player);
        Click(player.PlayButton);
        player.Volume.Value = 37;
        var mpv = player.Engine!;
        player.SelectAudio(mpv.Tracks("audio").Single(t => t.Language == "eng"));
        await Until(() => player.LastSample is { Paused: true, Audio: 2, Rate: 1.25, Volume: 37 }, "换版本前音轨和暂停未就绪");
        Check(player.VersionButton.IsVisible && player.VersionButton.IsEnabled &&
            io.Streams.All(s => s.Contains("/film0/")), "多版本才显示切换按钮，打开菜单前不探测其他视频");
        Check(!player.Quality.IsVisible && player.VersionName.Text == "360P" &&
            player.VersionButton.ToolTip!.ToString()!.Contains(main.Label),
            "多版本显示正在解码的实际清晰度和当前文件标识");
        var host = Window.GetWindow(player);
        host.Width = 820;
        host.Height = 480;
        await CapturePlayer(player, "versions-small");
        var menu = player.VersionMenu();
        MenuItem Choose(ContextMenu options, Source version) =>
            options.Items.OfType<MenuItem>().Single(e => ReferenceEquals(e.Tag, version));
        Check(Choose(menu, main).IsChecked && !Choose(menu, main).IsEnabled &&
            Choose(menu, shortCut).Header.ToString()!.Contains("从头播放"), "当前版本不可重复点击，切短版前明确提示从头播放");
        var before = player.LastSample!.Position;
        var handle = player.Video.Handle;
        Click(player.Screen);
        void Switch(ContextMenu list, Source choice) =>
            Choose(list, choice).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Switch(menu, alt);
        Switch(menu, alt);
        await Until(() => player.Target?.ItemId == alt.ItemId && player.LastSample is { Paused: true, Audio: 3 }, "切换版本未保留暂停或没有重新选轨");
        var switched = player.Target!;
        detail.RestorePlayedVersion(switched);
        Check(detail.SelectedSource == alt && detail.TrackMenu(detail.Audio).Items.Count == 4,
            "换版本返回详情后同步版本和音轨列表");
        Check(player.IsFullScreen && player.Video.Handle == handle && player.Engine != mpv &&
            player.Engine!.Video == mpv.Video && mpv.Get("path") == null &&
            switched.SessionId != initial.SessionId && Math.Abs(player.LastSample!.Position - before) < .3 &&
            player.LastSample is { Volume: 37, Rate: 1.25 }, "全屏换版本复用画面输出并重建会话，按时间接续，保留暂停、音量和倍速");
        Switch(menu, shortCut);
        Check(player.Target == switched, "旧菜单不能操作新会话");
        Click(player.Screen);
        Click(player.InfoButton);
        await CapturePlayer(player, "version-stats");
        Click(player.InfoButton);
        Switch(player.VersionMenu(), shortCut);
        await Until(() => player.Target?.ItemId == shortCut.ItemId && player.LastSample is { Paused: true, Duration: < 14, Position: < .2 },
            "短版没有从头暂停");
        await Close(player);
        var events = io.Reports.ToArray();
        var opening = events.Where(r => r.Path.EndsWith("/Playing")).ToArray();
        var ending = events.Where(r => r.Path.EndsWith("/Stopped")).ToArray();
        Check(opening.Select(r => r.Item).SequenceEqual(["film0", "film4", "film5"]) &&
            ending.Select(r => r.Session).SequenceEqual(opening.Select(r => r.Session)) &&
            events.All(r => !r.Ended && r.Source == $"mediasource_{r.Item}") &&
            Array.IndexOf(events, ending[0]) < Array.IndexOf(events, opening[1]) &&
            Array.IndexOf(events, ending[1]) < Array.IndexOf(events, opening[2]),
            "连点换版本时仅发三份开始与停止，按各自物理版本有序写入，不误报完播");

        io.Reports.Clear();
        io.Reject = "film0";
        var retry = new PlayerView(client, new PlaybackTarget(sorted, main), 23) { Silent = true };
        retry.ApplySettings(new ViewerSettings(Volume: 42), movie.MediaStreams!.Single(t => t.Index == 2));
        Show(retry);
        await Until(() => retry.Recovery.IsVisible, "未显示多版本失败页");
        Check(retry.RetryVersion.IsVisible && retry.RetryFromStart.IsVisible && retry.FailureText.Text.Contains("503") &&
            io.Reports.IsEmpty, "未出帧失败时提供换源和从头播放，不写入观看记录");
        Capture(retry, "version-recovery");
        Switch(retry.VersionMenu(), alt);
        await Until(() => retry.Target?.ItemId == alt.ItemId && retry.LastSample is { Audio: 3, Volume: 42 }, "中断后换版本未按语言恢复详情预选");
        Check(retry.LastSample!.Position is >= 23 and < 26 && retry.Error == null, "失败页直接换源，沿用进度并清除上次错误");
        await Close(retry);
        Check(io.Reports.All(r => r.Item == alt.ItemId) && io.Reports.Count(r => r.Path.EndsWith("/Playing")) == 1,
            "首次失败只上报换源后真正出帧的版本");

        var rewind = new PlayerView(client, new PlaybackTarget(sorted, main), 45) { Silent = true };
        Show(rewind);
        await Until(() => rewind.Recovery.IsVisible, "重试页未出现");
        io.Reject = null;
        Click(rewind.RetryFromStart);
        await Ready(rewind);
        Check(rewind.Timeline.Value < 3 && rewind.Target!.ItemId == main.ItemId, "恢复后可从头重试同一源");
        var stale = rewind.VersionMenu();
        Click(rewind.PartyButton);
        Click(rewind.RoomView.Create);
        await Until(() => rewind.Room?.Hosting == true, "多版本影片建房失败");
        Switch(stale, alt);
        Check(!rewind.VersionButton.IsVisible && rewind.VersionMenu().Items.Count == 0 &&
            rewind.Target!.ItemId == main.ItemId && rewind.Engine != null,
            "一起看期间隐藏换版本入口，建房前的旧菜单不能切走房间影片");
        await Close(rewind);
    }
}
