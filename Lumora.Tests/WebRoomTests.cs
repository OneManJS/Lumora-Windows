using System.Globalization;
using System.IO;
using System.Windows;
using Lumora.Windows;
using Lumora.Windows.Playback;
using Lumora.Windows.Together;

internal static partial class Program
{
    private static async Task WebRoomsAsync(string address, string local)
    {
        var work = Path.GetDirectoryName(local)!;
        void Signal(string key, string value = "ok")
        {
            var path = Path.Combine(work, key);
            File.WriteAllText(path + ".tmp", value);
            File.Move(path + ".tmp", path);
        }
        async Task<string> Wait(string key)
        {
            var path = Path.Combine(work, key);
            await Until(() => File.Exists(path), $"未收到网页消息 {key}", 40000);
            return File.ReadAllText(path);
        }

        var main = new MainWindow(Path.Combine(work, "web.json"));
        Show(main);
        main.ServerBox.Text = address;
        main.NameBox.Text = "admin";
        main.Password.Password = Environment.GetEnvironmentVariable("LUMORA_TEST_PASSWORD")!;
        Click(main.LoginButton);
        await Until(() => main.Cards.Children.Count > 0, "登录失败");
        EventManager.RegisterClassHandler(typeof(PlayerView), FrameworkElement.LoadedEvent,
            new RoutedEventHandler((sender, _) => ((PlayerView)sender).Silent = true));
        PlayerView? Player() => main.ActivePlayer;
        Click(main.Together);
        var lobby = (RoomLobby)main.SubPage.Content;
        lobby.InviteText.Text = "错误邀请";
        Click(lobby.Enter);
        await Until(() => lobby.Status.Text.Contains("10 位"), "大厅没有报告邀请码错误");
        lobby.InviteText.Clear();
        await Until(() => lobby.Picks.Children.OfType<PosterCard>().Count(c => c.Image.Source != null) >= 5,
            "大厅选片行加载失败");
        Capture(main, "party-lobby");
        var card = lobby.Picks.Children.OfType<PosterCard>().Single(c => c.Item.Id == "7004101");
        Check(card.IsVisible, "一起看大厅校验邀请码并展示可见电影");
        Click(card);
        await Until(() => main.SubPage.Content is DetailPane, "大厅无法进入详情");
        Click(main.Back);
        await Until(() => main.SubPage.Content is RoomLobby l && l.Picks.Children.Count > 0, "详情未能退回大厅");
        lobby = (RoomLobby)main.SubPage.Content;
        Click(lobby.Picks.Children.OfType<PosterCard>().Single(c => c.Item.Id == "7004101"));
        await Until(() => main.SubPage.Content is DetailPane, "二次进详情失败");
        var pane = (DetailPane)main.SubPage.Content;
        Click(pane.TogetherButton);
        await Until(() => Player()?.Engine?.Get("vo-configured") == "yes", "详情直接建房未能就绪");
        var host = Player()!;
        Check(host.Room is { Hosting: true } && host.Engine!.Get("pause") == "yes",
            "影片详情直接开房，暂停等待网页来宾");
        Signal("invite", host.Room!.Invitation);
        await Until(() => host.Room?.Statuses.Values.Contains("ready") == true, "网页未报告就绪", 35000);
        host.RoomView.Draft.Text = "从电脑发来问候";
        Click(host.RoomView.Send);
        await Until(() => host.RoomView.Log.Children.Count == 2, "网页消息未到达");
        Click(host.RoomView.WaitAll);
        await Until(() => host.Engine!.Get("pause") == "no", "网页入房后未能等齐开播");
        await Wait("playing");
        host.Seek(21);
        host.Engine!.SetNumber("speed", 1.5);
        await Wait("web-seek");
        Click(host.PlayButton);
        var webTime = double.Parse(await Wait("web-paused"), CultureInfo.InvariantCulture);
        var difference = Math.Abs(host.Engine.Number("time-pos") - webTime);
        Check(difference < .4, $"网页跟随 Windows 开播、定位、变速及暂停，暂停位置差 {difference:0.000} 秒");
        await Close(host);
        await Until(() => main.SubPage.Content == pane, "未返回房主选片页面");
        var code = await Wait("web-code");
        Click(main.Together);
        lobby = (RoomLobby)main.SubPage.Content;
        lobby.InviteText.Text = code;
        Click(lobby.Enter);
        await Until(() => Player()?.Engine?.Get("vo-configured") == "yes", "未进入网页创建的房间");
        var guest = Player()!;
        Check(guest.Room is { Hosting: false } && !guest.PlayButton.IsEnabled,
            "通过大厅输入网页邀请加入，保留房主控制权");
        Signal("ready");
        await Until(() => guest.Engine!.Number("time-pos") >= 41 && guest.Engine.Get("pause") == "no" &&
            guest.Engine.Number("speed") > 1.15, "未跟随网页房主播放定位和倍速");
        Signal("following");
        var hostTime = double.Parse(await Wait("host-paused"), CultureInfo.InvariantCulture);
        await Until(() => guest.Engine!.Get("pause") == "yes" &&
            Math.Abs(guest.Engine.Number("time-pos") - hostTime) < .35, "未对齐网页暂停位置");
        Check(guest.RoomView.Log.Children.Count == 1, "反向跨端跟随定位、变速、暂停与房间消息");
        await CapturePlayer(guest, "party-from-web");
        Signal("finish");
        await Until(() => guest.Room == null && guest.PlayButton.IsEnabled, "网页解散后未恢复控制权");
        await Close(guest);
        await Until(() => main.SubPage.Content == lobby, "离开房间后未返回大厅");
        main.Close();
        Check(true, "双向跨端建房、解散与返回原页面");
    }
}
