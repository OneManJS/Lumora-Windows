using System.Diagnostics;
using Lumora.Windows.Server;
using Lumora.Windows.Together;

internal static partial class Program
{
    private static async Task RoomChecksAsync(string address)
    {
        var server = new Uri(address);
        var path = new Uri("https://example.invalid/cinema/emby/");
        Check(RoomLink.Invite(path, "ABCD234567") == "https://example.invalid/cinema/watch#together=ABCD234567" &&
            RoomLink.Parse(path, "abcd2 -34567") == "ABCD234567", "保留反向代理路径，邀请不含接口前缀或令牌");
        foreach (var input in new[] { "ABCD123456", "https://other.invalid/watch#together=ABCD234567",
            "https://example.invalid/cinema/watch?api_key=xxx#together=ABCD234567" })
        {
            try { RoomLink.Parse(path, input); throw new Exception("误接受了不合法的邀请"); }
            catch (LibraryException) { }
        }
        var password = Environment.GetEnvironmentVariable("LUMORA_TEST_PASSWORD")!;
        using var hostApi = new LibraryClient(server, Guid.NewGuid().ToString("N"));
        using var guestApi = new LibraryClient(server, Guid.NewGuid().ToString("N"));
        using var noAccess = new LibraryClient(server, Guid.NewGuid().ToString("N"));
        await hostApi.LoginAsync("admin", password, None);
        await guestApi.LoginAsync("同行者", password, None);
        await noAccess.LoginAsync("无权限", password, None);
        var movies = (await hostApi.BrowseAsync(new View(Shelf.Movies, "电影"), None)).Items;
        var movie = movies[0];
        var timeline = new RoomTimeline(movie.Id, 12, true, 1.25);
        await using var host = await RoomSession.CreateAsync(hostApi, timeline, None);
        Check(host.Hosting && host.State is { Timeline.Playing: false, Members.Length: 1 }, "真实拾光建房时暂停影片");
        await DeniedAsync(noAccess, host.Invitation, "权限");
        await using var guest = await RoomSession.JoinAsync(guestApi, host.Invitation, None);
        await Until(() => host.State?.Members.Length == 2 && guest.Ping != null, "成员或心跳未送达");
        Check(!guest.Hosting && guest.State!.Timeline.Item == movie.Id && guest.State.Members.Length == 2 &&
            !guest.Sync(timeline) && !guest.Remove(host.State!.Me), "加入同一房间并限制来宾控制");
        string? notice = null;
        host.Notice += message => notice = message;
        Check(guest.Chat(" 一起出发 ") && !guest.Chat("重复发送"), "发送聊天并合并过快操作");
        await Until(() => guest.Messages.Count == 1 && host.Messages.Count == 1, "聊天未回送");
        Check(host.Messages.Single() is { Text: "一起出发", Sender.Name: "同行者" }, "聊天由服务器确认发送者");
        var sw = Stopwatch.StartNew();
        Check(host.Sync(timeline, true), "发布播放时间线");
        await Until(() => guest.State?.Timeline.Playing == true, "未收到同步播放");
        await Task.Delay(300);
        Check(Math.Abs(guest.Position(Environment.TickCount64) - timeline.Project(sw.ElapsedMilliseconds)) < .4,
            "按房主倍速推算来宾位置");
        guest.Report("playing");
        await Until(() => host.Statuses.Values.Contains("playing"), "反馈未到达房主");
        host.Sync(timeline with { Playing = false, Position = 16 }, true);
        await Until(() => !guest.State!.Timeline.Playing, "来宾未暂停");
        await Task.Delay(380);
        guest.Report("ready");
        await Until(() => host.Statuses.Values.Contains("ready"), "未收到本次暂停的就绪反馈");
        host.Sync(timeline with { Playing = false, Position = 22 }, true);
        Check(host.Statuses.Count == 0, "再次定位后丢弃上个播放位置的就绪反馈");
        var oldId = host.State!.Me;
        host.Disconnect();
        await Until(() => guest.State?.Owner == null && guest.State?.Timeline.Playing == false, "断线保护未暂停");
        await Until(() => host.Active && host.State!.Me != oldId && guest.State?.Owner?.Id == host.State.Me, "房主恢复失败");
        Check(host.Hosting && host.Sequence == 0 && host.Invitation == guest.Invitation, "房主恢复后更新身份并重置同步序号");
        var oldGuest = guest.State!.Me;
        guest.Disconnect();
        await Until(() => guest.Active && guest.State!.Me != oldGuest && host.State?.Members.Length == 2, "来宾恢复失败");
        Check(guest.Messages.Count == 1 && guest.State?.Timeline.Playing == false, "来宾重连保留当前窗口聊天并恢复暂停状态");
        Check(host.Remove(guest.State!.Me), "房主可移出成员");
        await Until(() => guest.EndReason?.Contains("移出") == true && host.State?.Members.Length == 1, "移除未生效");
        Check(guest.Messages.Count == 0 && guest.Invitation == "", "被移除后清空会话");
        await DeniedAsync(guestApi, host.Invitation, "移出");
        var invite = host.Invitation;
        await host.DisposeAsync();
        await DeniedAsync(guestApi, invite, "已结束");
        Check(notice == null, "控制通道无错误");
        await TestSynchronizedPlayback(hostApi, guestApi);
    }

    private static async Task DeniedAsync(LibraryClient client, string input, string reason)
    {
        try
        {
            await using var room = await RoomSession.JoinAsync(client, input, None);
            throw new InvalidOperationException("本次加入本应被拒绝");
        }
        catch (LibraryException ex) { Check(ex.Message.Contains(reason), $"进房校验 · {ex.Message}"); }
    }
}
