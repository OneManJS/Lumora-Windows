using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using Lumora.Windows;
using Lumora.Windows.Playback;
using Lumora.Windows.Server;

internal static partial class Program
{
    private sealed class StreamInterrupt : DelegatingHandler
    {
        internal volatile bool Rejected = true;
        internal ConcurrentQueue<(string Id, string Path, bool Complete, bool Failed)> Sent { get; } = new();

        internal StreamInterrupt() : base(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false }) { }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (Rejected && path.EndsWith("/stream")) return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            if (path.Contains("/Sessions/Playing") && request.Content != null)
            {
                using var body = JsonDocument.Parse(await request.Content.ReadAsStringAsync(ct));
                var data = body.RootElement;
                Sent.Enqueue((data.GetProperty("PlaySessionId").GetString()!, path,
                    data.GetProperty("PlayedToCompletion").GetBoolean(), data.GetProperty("Failed").GetBoolean()));
            }
            return await base.SendAsync(request, ct);
        }
    }

    private static async Task RecoveryAsync(string address, string localPath)
    {
        var copy = Path.Combine(Path.GetDirectoryName(localPath)!, "测试重试" + Path.GetExtension(localPath));
        var local = new PlayerView(copy) { Silent = true };
        local.ApplySettings(new ViewerSettings(Volume: 35, Speed: 1.25, SubScale: 1.5));
        Show(local);
        await Until(() => local.Recovery.IsVisible && local.Engine == null, "未提示本地文件缺失");
        Check(local.Error != null && local.RetrySoftware.IsVisible && !local.Finished.IsCompleted,
            "文件不可读时保留原播放器，可重试或切换软件解码");
        File.Copy(localPath, copy);
        Click(local.RetrySoftware);
        Click(local.RetryPlayback);
        await Ready(local);
        Check(local.Decoder == DecoderMode.Software && local.Engine!.Get("hwdec-current") is null or "no" &&
            local.Engine.Number("speed") == 1.25 && local.Engine.Number("volume") == 35 &&
            local.Engine.Number("sub-scale") == 1.5, "修复文件后软解重试保留偏好，连点不会重复打开");
        await Close(local);

        using var io = new StreamInterrupt();
        using var client = new LibraryClient(new Uri(address), "windows-recovery", io);
        await client.LoginAsync("admin", Environment.GetEnvironmentVariable("LUMORA_TEST_PASSWORD")!, None);
        var item = await client.DetailsAsync("film3", None);
        var target = new PlaybackTarget(item, item.MediaSources!.First());
        var player = new PlayerView(client, target, 19.5) { Silent = true };
        Show(player);
        await Until(() => player.Recovery.IsVisible, "未显示服务器错误");
        Check(player.FailureText.Text.Contains("503") && !player.RetrySoftware.IsVisible &&
            player.RetryPosition.Text.Contains("00:19") && io.Sent.IsEmpty, "识别 HTTP 503，出画前失败不上报进度");
        Capture(player, "recovery");
        io.Rejected = false;
        Click(player.RetryPlayback);
        Check(player.Error == null && !player.Recovery.IsVisible, "接受重试时立即清除上次错误，不等待旧内核释放");
        Click(player.RetryPlayback);
        await Ready(player);
        var active = player.Target!;
        Check(active.SessionId != target.SessionId && active.SourceId == target.SourceId &&
            player.Timeline.Value is >= 19 and < 22, "网络恢复后从同一版本原进度重开新会话");
        Click(player.PlayButton);
        player.Seek(38.5);
        player.Volume.Value = 41;
        player.Engine!.SetNumber("speed", 1.5);
        player.Engine.SetNumber("sub-delay", .6);
        await Until(() => player.LastSample is { Paused: true, Rate: 1.5, Position: > 38 and < 39, SubtitleOffset: 600 },
            "未准备好中断测试");
        // 用真实内核中断事件验证保留最后可靠采样，不能将中断上报为完播。
        player.Engine.Command("stop");
        await Until(() => player.Recovery.IsVisible, "播放中断未保留播放器");
        Check(!player.Completed && player.RetryPosition.Text.Contains("00:38"), "播放中断时保留最后进度");
        Click(player.RetryPlayback);
        await Ready(player);
        await Until(() => player.LastSample is { Rate: 1.5, SubtitleOffset: 600, Volume: 41 }, "恢复未保留音量、倍速和校时");
        Check(player.LastSample!.Position is >= 38 and < 41, "中断重试保留位置、音量、倍速和字幕校时");
        await Close(player);
        var reports = io.Sent.ToArray();
        var stopped = Array.FindIndex(reports, row => row.Id == active.SessionId && row.Path.EndsWith("/Stopped"));
        Check(stopped >= 0 && reports[stopped].Failed && !reports[stopped].Complete &&
            reports.Count(row => row.Path.EndsWith("/Playing")) == 2 &&
            Array.FindIndex(reports, row => row.Id == player.Target!.SessionId) > stopped,
            "先终结中断会话，后上报重试会话，连续点击未重复开始或误报完播");

        var cancel = new PlayerView(client, target, 0) { Silent = true };
        int attempts = 0;
        cancel.ResolveTarget = async ct =>
        {
            if (++attempts == 1) throw new LibraryException("片源暂时不可用");
            await Task.Delay(5000, ct);
            return item;
        };
        Show(cancel);
        await Until(() => cancel.Recovery.IsVisible, "片源解析失败未提供重试");
        Click(cancel.RetryPlayback);
        await Until(() => attempts == 2, "重试没有重新解析片源");
        Click(cancel.ReturnButton);
        await cancel.Finished.WaitAsync(TimeSpan.FromSeconds(2));
        Check(cancel.Error == null && cancel.Engine == null, "正在重试时返回可取消请求，不会迟到播放");
    }
}
