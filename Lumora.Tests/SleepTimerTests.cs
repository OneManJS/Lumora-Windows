using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Lumora.Windows;
using Lumora.Windows.Playback;
using Lumora.Windows.Server;

internal static partial class Program
{
    private sealed class TimerClock : TimeProvider
    {
        private long _ticks;
        internal void Advance(TimeSpan span) => Interlocked.Add(ref _ticks, span.Ticks);
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow.AddTicks(Interlocked.Read(ref _ticks));
    }

    private sealed record ClockState(string SleepTimerMode, DateTimeOffset? SleepTimerEndTime,
        bool IsPaused, int VolumeLevel, bool IsMuted, int SubtitleOffset);

    private sealed class TimerHandler(TimerClock clock) : DelegatingHandler(new SocketsHttpHandler
        { AllowAutoRedirect = false, UseCookies = false })
    {
        internal readonly ConcurrentQueue<ClockState> Seen = new();
        internal readonly ConcurrentQueue<string> Opened = new();
        internal volatile string? ExpireDuring;
        internal volatile string? ReadError;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var uri = request.RequestUri!;
            if (uri.AbsolutePath.EndsWith("/stream"))
            {
                Opened.Enqueue(uri.AbsolutePath);
                if (ExpireDuring is { } id && uri.AbsolutePath.Contains("/" + id + "/"))
                {
                    ExpireDuring = null;
                    clock.Advance(TimeSpan.FromHours(2));
                }
            }
            var response = await base.SendAsync(request, ct);
            if (!uri.AbsolutePath.Contains("/Sessions/Playing") || uri.AbsolutePath.EndsWith("/Stopped")) return response;
            // 用独立读取验证临时服务端的真实播放状态，不以发出的 JSON 自证。
            try
            {
                using var get = new HttpRequestMessage(HttpMethod.Get, new Uri(uri, "/Sessions?DeviceId=windows-clock"));
                get.Headers.Add("X-Emby-Token", request.Headers.GetValues("X-Emby-Token"));
                using var actual = await base.SendAsync(get, ct);
                actual.EnsureSuccessStatusCode();
                using var json = JsonDocument.Parse(await actual.Content.ReadAsStringAsync(ct));
                foreach (var session in json.RootElement.EnumerateArray())
                    if (session.TryGetProperty("NowPlayingItem", out var item) && item.ValueKind == JsonValueKind.Object &&
                        session.TryGetProperty("PlayState", out var state)) Seen.Enqueue(state.Deserialize<ClockState>()!);
            }
            catch (Exception ex) { ReadError = ex.Message; }
            return response;
        }
    }

    private static Button TimerButton(PlayerView player, string label) =>
        player.OptionRows.Children.OfType<Panel>().SelectMany(row => row.Children.OfType<Button>())
            .Single(b => Equals(b.Tag, label));

    private static async Task OpenTimer(PlayerView player, string label)
    {
        SendKey(player, Key.Z);
        await Until(() => player.OptionScroll.VerticalOffset > 0 && TimerButton(player, label).IsVisible,
            "按 Z 未定位定时暂停");
        Click(TimerButton(player, label));
    }

    private static async Task CheckTimerAsync(string address, string file)
    {
        var clock = new TimerClock();
        using var io = new TimerHandler(clock);
        using var client = new LibraryClient(new Uri(address), "windows-clock", io);
        await client.LoginAsync("admin", Environment.GetEnvironmentVariable("LUMORA_TEST_PASSWORD")!, None);
        var first = await client.DetailsAsync("film3", None);
        var options = new ViewerSettings(AutoPlay: true, Speed: 1.25);
        var player = new PlayerView(client, new PlaybackTarget(first, first.DefaultSource), 10)
            { SleepClock = clock, Silent = true };
        player.ApplySettings(options);
        Show(player);
        try
        {
            await Ready(player);
            await Until(() => player.LastSample != null && (io.Seen.Count != 0 || io.ReadError != null), "未读到服务器会话");
            if (io.ReadError != null) throw new InvalidOperationException(io.ReadError);
            Check(player.LastSample!.SleepTimerMode == "None" && io.Seen.Last().SleepTimerMode == "None", "开播未默认启用定时");
            Click(player.PlayButton);
            await Until(() => io.Seen.Last().IsPaused, "未上报暂停");
            await OpenTimer(player, "15 分钟");
            await Until(() => io.Seen.Last().SleepTimerMode == "AtTime", "服务器未收到定时", 2200);
            var end = player.LastSample!.SleepTimerEndTime!.Value;
            Check(Math.Abs((end - clock.GetUtcNow()).TotalMinutes - 15) < .08 &&
                Math.Abs((end - io.Seen.Last().SleepTimerEndTime!.Value).TotalMilliseconds) < 1,
                "暂停期间从真实会话读回带时区的截止时间");
            await CapturePlayer(player, "sleep-clock");
            var custom = player.OptionRows.Children.OfType<DockPanel>().SelectMany(row => row.Children.OfType<TextBox>())
                .Single(t => AutomationProperties.GetName(t) == "自定义暂停分钟数");
            foreach (var invalid in new[] { "", "0", "241", "-1", "1.5", "五" })
            {
                custom.Text = invalid;
                SendKey(custom, Key.Enter);
            }
            await Task.Delay(230);
            Check(player.LastSample.SleepTimerEndTime == end, "无效分钟数保留既有定时");
            custom.Text = "240";
            SendKey(custom, Key.Enter);
            await Until(() => (player.LastSample.SleepTimerEndTime - clock.GetUtcNow())?.TotalMinutes > 239, "自定义时间未生效");
            Click(TimerButton(player, "取消定时"));
            await Until(() => io.Seen.Last() is { SleepTimerMode: "None", SleepTimerEndTime: null }, "服务器未清除定时");
            Check(player.LastSample is { Paused: true, SleepTimerEndTime: null }, "取消不改变暂停状态");
            int reported = io.Seen.Count;
            for (int volume = 16; volume <= 48; volume++) player.Volume.Value = volume;
            Click(player.Mute);
            await Until(() => io.Seen.Last() is { VolumeLevel: 48, IsMuted: true }, "调音量末值丢失", 2000);
            Check(io.Seen.Count - reported is >= 1 and <= 2, "暂停时连续调音量 33 次合并上报并同步静音");
            var sample = player.LastSample;
            var adjusted = sample with { SubtitleOffset = -200 };
            Check(!adjusted.ShouldSend(sample, sample, 349) && adjusted.ShouldSend(adjusted, sample, 350) &&
                !adjusted.ShouldSend(adjusted, adjusted, 4999) && adjusted.ShouldSend(adjusted, adjusted, 5000),
                "字幕偏移合并后仍发末值，静止时保留五秒心跳");
            Click(TimerButton(player, "30 分钟"));
            await Until(() => io.Seen.Last().SleepTimerMode == "AtTime", "重设计时未生效");
            double before = player.LastSample.Position;
            clock.Advance(TimeSpan.FromMinutes(31));
            await Until(() => io.Seen.Last().SleepTimerMode == "None", "挂起后计时未到期");
            Check(player.LastSample is { Paused: true } && player.LastSample.Position == before, "到点时原本暂停不误播、不跳转");
            Click(player.PlayButton);
            await Until(() => player.LastSample is { Paused: false }, "恢复后没有播放");
            Click(TimerButton(player, "60 分钟"));
            await Until(() => player.LastSample.SleepTimerMode == "AtTime", "再次设置倒计时失败");
            clock.Advance(TimeSpan.FromMinutes(59) + TimeSpan.FromSeconds(58.8));
            SendKey(player, Key.L);
            await Until(() => player.LastSample.Rate == 2, "长按倍速无效");
            await Until(() => player.LastSample is { Rate: 1.25, Paused: true, SleepTimerMode: "None" }, "到点时临时倍速未还原");
            SendKey(player, Key.L, true);
            Check(player.PlaybackStatus.Text == "定时已暂停" && !player.Completed, "截止时暂停，恢复原倍速，不误报完播");
            Click(player.PlayButton);
            await Until(() => player.LastSample is { Paused: false } && player.NextItemButton.IsEnabled, "无法手动继续");
            Click(TimerButton(player, "播完本集就停"));
            await Until(() => io.Seen.Last() is { SleepTimerMode: "AfterItem", SleepTimerEndTime: null }, "按集停止状态未同步");
            player.Seek(82);
            await Until(() => player.LastSample.Position >= 82, "未跳到片尾");
            Check(!player.StopAuto.IsVisible && player.AutoPlay.IsChecked == true, "播完就停屏蔽本次连播，保留用户连播偏好");
            await player.Finished.WaitAsync(TimeSpan.FromSeconds(8));
            Check(player.Completed && player.Error == null && player.CurrentId == "film3" && io.Opened.All(p => !p.Contains("/film6/")),
                "自然结束如实完播，未打开下一集或创建下一集播放");
        }
        finally { await Close(player); }
        await CheckTimerSwitches(client, clock, io, first, file);
    }

    private static async Task CheckTimerSwitches(LibraryClient client, TimerClock clock, TimerHandler io,
        MediaItem first, string file)
    {
        var next = new PlayerView(client, new PlaybackTarget(first, first.DefaultSource), 46)
            { SleepClock = clock, Silent = true };
        next.ApplySettings(new ViewerSettings(AutoPlay: true, Prebuffer: PrebufferMode.Stable,
            Input: new InputProfile(Minimize: MinimizeAction.PauseAndResume)));
        Show(next);
        try
        {
            await Ready(next);
            await Until(() => next.NextItemButton.IsEnabled, "选集未就绪");
            await OpenTimer(next, "15 分钟");
            await Until(() => next.LastSample?.SleepTimerMode == "AtTime", "计时未开启");
            io.ExpireDuring = "film6";
            Click(next.NextItemButton);
            await Until(() => next.CurrentId == "film6" && next.LastSample != null, "手动切集失败");
            var at = next.LastSample!.Position;
            await Task.Delay(550);
            Check(io.ExpireDuring == null && next.LastSample is { Paused: true, SleepTimerMode: "None" } &&
                Math.Abs(next.LastSample.Position - at) < .05, "切到下一集时到点，首帧保留暂停，预缓冲不能误播");
            await OpenTimer(next, "播完本集就停");
            Click(next.PartyButton);
            Click(next.RoomView.Create);
            await Until(() => next.Room?.Hosting == true && next.LastSample.SleepTimerMode == "None", "一起看没有清除定时");
            SendKey(next, Key.Z);
            Check(next.RoomView.IsVisible && !next.OptionsPanel.IsVisible && next.LastSample.SleepTimerMode == "None",
                "创建房间取消个人定时，房主不能重新设置");
            Click(next.PlayButton);
            await Until(() => next.LastSample is { Paused: false }, "房主开播失败");
            var host = Window.GetWindow(next)!;
            host.WindowState = WindowState.Minimized;
            double before = next.LastSample.Position;
            await Task.Delay(600);
            host.WindowState = WindowState.Normal;
            Check(!next.LastSample.Paused && next.LastSample.Position > before + .2, "房主最小化窗口不暂停同步播放");
        }
        finally { await Close(next); }
        var movie = await client.DetailsAsync("film0", None);
        var versions = new PlayerView(client, new PlaybackTarget(movie, movie.DefaultSource), 8)
            { SleepClock = clock, Silent = true };
        Show(versions);
        try
        {
            await Ready(versions);
            await OpenTimer(versions, "30 分钟");
            await Until(() => versions.LastSample?.SleepTimerMode == "AtTime", "设置跨版本定时失败");
            var due = versions.LastSample!.SleepTimerEndTime;
            var item = versions.VersionMenu().Items.OfType<MenuItem>().Single(b => b.Tag is Source { ItemId: "film4" });
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await Until(() => versions.Target?.ItemId == "film4" && versions.LastSample is { Paused: false }, "快速开播切版本后没继续");
            Check(versions.LastSample.SleepTimerEndTime == due, "快速开播切版本保留原截止时间并正常出画");
        }
        finally { await Close(versions); }
        var copy = Path.Combine(Path.GetDirectoryName(file)!, "本地队列-第二个" + Path.GetExtension(file));
        File.Copy(file, copy);
        var local = new PlayerView(new LocalSelection([file, copy])) { Silent = true, SleepClock = clock };
        Show(local);
        try
        {
            await Ready(local);
            await OpenTimer(local, "播完当前文件就停");
            await Until(() => local.LastSample?.SleepTimerMode == "AfterItem", "本地定时未生效");
            Click(local.NextItemButton);
            await Until(() => local.FileIndex == 1 && local.LastSample != null, "本地切换失败");
            Check(local.LastSample!.SleepTimerMode == "None", "手动换文件清除只针对上一条的设置");
            await OpenTimer(local, "15 分钟");
            await Until(() => local.LastSample.SleepTimerMode == "AtTime", "本地倒计时未启用");
            var due = local.LastSample.SleepTimerEndTime;
            Click(local.PreviousItemButton);
            await Until(() => local.FileIndex == 0 && local.LastSample is { Paused: false }, "本地返回失败");
            Check(local.LastSample.SleepTimerEndTime == due, "本地队列所设倒计时跨文件持续");
            await OpenTimer(local, "播完当前文件就停");
            local.Seek(local.Timeline.Maximum - 1.8);
            await local.Finished.WaitAsync(TimeSpan.FromSeconds(7));
            Check(local.Completed && local.FileIndex == 0, "本地队列播完就停不打开下个文件");
        }
        finally { await Close(local); }
    }
}
