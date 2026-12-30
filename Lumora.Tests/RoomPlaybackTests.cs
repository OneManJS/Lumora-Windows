using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Input;
using Lumora.Windows.Playback;
using Lumora.Windows.Server;
using Lumora.Windows.Together;

internal static partial class Program
{
    private static async Task TestSynchronizedPlayback(LibraryClient hostApi, LibraryClient guestApi)
    {
        var series = (await hostApi.BrowseAsync(new View(Shelf.Series, "剧集"), None)).Items.Single();
        var season = (await hostApi.BrowseAsync(new View(Shelf.Seasons, "", series.Id), None)).Items.Single();
        var page = new View(Shelf.Episodes, season.Name, series.Id, season.Id);
        var episodes = (await hostApi.BrowseAsync(page, None)).Items;
        var first = await hostApi.DetailsAsync(episodes[0].Id, None);
        var host = new PlayerView(hostApi, new PlaybackTarget(first, first.MediaSources?.FirstOrDefault()),
            0, new SeasonPage(page, episodes, false)) { Silent = true };
        Show(host);
        await Ready(host);
        Click(host.PartyButton);
        Click(host.RoomView.Create);
        await Until(() => host.Room?.Hosting == true, "播放中创建房间失败");
        await Until(() => host.Engine!.Get("pause") == "yes", "房主建房没有暂停");
        var room = host.Room!;
        Check(host.RoomView.Members.Children.Count == 1, "建房成功并显示房主头像");
        Click(host.RoomView.Invite);
        Check(host.RoomView.Qr.Source != null && !room.Invitation.Contains('?'), "本机生成无登录凭据的邀请二维码");
        await CapturePlayer(host, "party-invite");
        Click(host.RoomView.Return);
        var joined = await RoomSession.JoinAsync(guestApi, room.Invitation, None);
        var id = joined.State!.Timeline.Item;
        var item = await guestApi.DetailsAsync(id, None);
        var guest = new PlayerView(guestApi, PlayerView.ResolveRoomTarget(item, id),
            joined.Position(Environment.TickCount64)) { Silent = true };
        guest.AttachRoom(joined, id);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Show(guest);
        try
        {
            await Until(() => guest.Engine?.Get("vo-configured") == "yes" && room.Statuses.Values.Contains("ready"),
                "来宾没有报告就绪");
        }
        catch (TimeoutException)
        {
            foreach (var p in new[] { host, guest })
            {
                var m = p.Engine;
                Console.WriteLine($"成员状态 · 耗时 {watch.ElapsedMilliseconds} / 连接 {p.Room?.Active} / 反馈协议 {p.Room?.State?.Feedback} / " +
                    $"成员 {p.Room?.State?.Members.Length} / 有房主 {p.Room?.State?.Owner != null} / 主持 {p.Room?.Hosting} / " +
                    $"序号 {p.Room?.Sequence} / 房间位置 {p.Room?.State?.Timeline.Position} / " +
                    $"本地位置 {m?.Number("time-pos", -1)} / 视频 {m?.Get("vo-configured")} / 暂停 {m?.Get("pause")} / " +
                    $"定位 {m?.Get("seeking")} / 缓冲 {m?.Get("paused-for-cache")} / 进度条 {p.Timeline.IsEnabled} / " +
                    $"上报 {p.Room?.Reported} / 反馈 {string.Join(',', p.Room?.Statuses.Values ?? [])} / 错误 {p.Error}");
            }
            throw;
        }
        Check(host.RoomView.Members.Children.Count == 2 && guest.RoomView.Members.Children.Count == 2 &&
              guest.Engine?.Get("pause") == "yes" && !guest.PlayButton.IsEnabled && !guest.Timeline.IsHitTestVisible &&
              !guest.Queue.IsVisible && !guest.Rate.IsEnabled, "来宾暂停入房，控制权在房主");
        var initial = host.RoomView.MemberScroll.Visibility;
        Click(host.RoomView.ToggleMembers);
        Check(host.RoomView.MemberScroll.Visibility != initial && host.RoomView.Members.Children.Count == 2,
            "切换成员列表可见性不丢失成员");
        Click(host.RoomView.ToggleMembers);
        Check(host.RoomView.MemberScroll.Visibility == initial, "恢复一起看成员列表布局");
        guest.Seek(22);
        guest.BeginScrub(new Point(400, 12), true);
        Check(!guest.Timeline.IsMouseCaptured && !guest.SeekHint.IsOpen, "来宾不能借精细拖动改变进度");
        guest.SeekKey(Key.Right, ModifierKeys.Control);
        var local = Directory.CreateTempSubdirectory("lumora-guest-cue-");
        try
        {
            var path = Path.Combine(local.FullName, "本机台词.srt");
            File.WriteAllText(path, "1\n00:00:00,000 --> 00:00:09,000\n本机第一句\n\n2\n00:00:20,000 --> 00:00:30,000\n另一句\n\n");
            guest.AddLocalSubtitle(path);
            ClickEntry(guest.CaptionMenu(false), "台词本");
            await Until(() => guest.Dialogue is { Total: 2, Current.Text: "本机第一句" }, "来宾无法浏览本地台词");
            var lines = guest.Dialogue!;
            guest.StepDialogue(1);
            Click(lines.Repeat);
            lines.Filter.Text = "另一句";
            SendKey(lines.Filter, Key.Enter);
            Check(!lines.Next.IsEnabled && !lines.Previous.IsEnabled && !lines.Repeat.IsEnabled &&
                guest.Engine!.Get("ab-loop-b") == "no", "一起看时来宾可看台词，不能复读或控制进度");
            Click(guest.PartyButton);
            Check(guest.RoomView.IsVisible && guest.Dialogue == null && lines.Total == 0, "返回房间面板清空本机台词");
        }
        finally { local.Delete(true); }
        Click(guest.PlayButton);
        var guestHost = Window.GetWindow(guest);
        Check(guestHost.TaskbarItemInfo.ThumbButtonInfos.All(button => !button.IsEnabled),
            "来宾的任务栏播放、定位和切集按钮均禁用");
        TaskbarClick(guestHost, 2);
        TaskbarClick(guestHost, 3);
        TaskbarClick(guestHost, 4);
        await Task.Delay(330);
        Check(guest.Engine!.Number("time-pos") < 6 && guest.Engine.Get("pause") == "yes", "来宾无法绕过同步控制");
        guest.MomentKey(Key.B, ModifierKeys.Control);
        guest.MomentKey(Key.B, ModifierKeys.Control | ModifierKeys.Shift);
        host.OpenSkipEditor();
        guest.OpenSkipEditor();
        Check(host.SkipPanel == null && guest.SkipPanel == null && host.RoomView.IsVisible && guest.RoomView.IsVisible,
            "一起看不启用个人片段，房主和来宾保留相同的标记");
        Check(!guest.Chapters.IsEnabled && guest.Marks.Count == 0 && guest.MarksPane == null && guest.RoomView.IsVisible,
            "来宾书签入口和快捷键不能干扰房主控制的进度");
        host.RoomView.Draft.Text = "准备好了吗？";
        Click(host.RoomView.Send);
        await Until(() => guest.RoomView.Log.Children.Count == 1, "房主消息未到达");
        guest.RoomView.Draft.Text = "到啦，一起出发！";
        var key = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(guest), Environment.TickCount,
            Key.Enter) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        guest.RoomView.Draft.RaiseEvent(key);
        await Until(() => host.RoomView.Log.Children.Count == 2 && guest.RoomView.Draft.Text.Length == 0,
            "来宾消息未送达");
        await CapturePlayer(host, "party-host");
        await CapturePlayer(guest, "party-guest");
        Click(host.RoomView.WaitAll);
        await Until(() => host.Engine?.Get("pause") == "no" && guest.Engine.Get("pause") == "no" &&
            guest.Timeline.Value > 1 && room.Statuses.Values.Contains("playing"), "等齐开播未启动");
        double Difference() => Math.Abs(host.Engine!.Number("time-pos") - guest.Engine!.Number("time-pos"));
        await Task.Delay(800);
        Check(Difference() < .65, $"等齐后同步播放，实际位置差 {Difference():0.000} 秒");
        host.Seek(28);
        await Until(() => guest.Timeline.Value >= 28 && Difference() < .65, "来宾没有跟随定位");
        host.Engine!.SetNumber("speed", 1.5);
        await Until(() => guest.Engine!.Number("speed") > 1.4 && guest.Rate.Content.ToString() == "1.5×",
            "来宾没有跟随倍速");
        Click(host.PlayButton);
        await Until(() => guest.Engine.Get("pause") == "yes" && Difference() < .14 && room.Statuses.Values.Contains("ready"),
            "同步暂停或位置校准失败");
        Check(guest.Engine.Number("speed") == 1.5, $"房主定位、倍速及暂停，位置差 {Difference():0.000} 秒");
        guest.Engine.Command("seek", "30", "absolute+exact");
        Click(guest.RoomView.Align);
        await Until(() => Difference() < .14 && guest.Engine.Get("seeking") == "no", "手动校准失败");
        guest.Volume.Value = 23;
        guest.SelectAudio(guest.Engine.Tracks("audio").Single(t => t.Language == "eng"));
        await Until(() => guest.Engine.Get("aid") == "2", "来宾音轨未切换");
        Check(host.Volume.Value != 23 && host.Engine.Get("aid") != "2", "音量和音轨保持独立");
        Click(guest.PartyButton);
        host.RoomView.Draft.Text = "下一集见。";
        Click(host.RoomView.Send);
        await Until(() => guest.PartyLabel.Text.Contains("新消息"), "侧栏收起未显示未读会话");
        Click(guest.PartyButton);
        var old = guest.Engine;
        var guestHandle = guest.Video.Handle;
        var session = guest.Target!.SessionId;
        Click(guest.FloatButton);
        await Until(() => guest.IsFloating && guest.MiniDock.IsVisible, "来宾进入桌面小窗失败");
        Click(guest.MiniPlay);
        Click(guest.MiniNext);
        guest.Seek(63);
        await Task.Delay(220);
        Check(!guest.MiniPlay.IsEnabled && !guest.MiniRail.IsHitTestVisible && !guest.MiniNext.IsVisible &&
            guest.Video.Handle == guestHandle && guest.Engine == old && guest.Target.SessionId == session &&
            guest.LastSample is { Paused: true, Position: < 36 } && guest.NextNotice?.Showing != true,
            "来宾在桌面小窗内不能单独暂停、定位、切集或触发下一集预告，原会话保留");
        Click(host.NextItemButton);
        await Until(() => guest.CurrentId == episodes[1].Id && guest.Engine != null && guest.Engine != old,
            "来宾切集失败", 22000);
        await Until(() => guest.Engine?.Get("vo-configured") == "yes" && guest.Engine.Get("aid") == "3" &&
            room.Statuses.Values.Contains("playing"), "切集后音轨或状态未恢复");
        Check(guest.Room == joined && host.Room == room && guest.Volume.Value == 23 && guest.RoomView.Log.Children.Count == 3 &&
            (await guestApi.DetailsAsync(first.Id, None)).UserData?.Played != true, "房主切集后保留房间、聊天和个人音量，不误报上集完播");
        Check(guest.IsFloating && guest.Video.Handle == guestHandle && guest.Target.SessionId != session &&
            !guest.MiniPlay.IsEnabled && !guest.MiniRail.IsHitTestVisible && guest.MiniMute.IsEnabled,
            "小窗跟随房主切集，保留原生句柄、个人声音控制并更新播放会话");
        Click(guest.MiniRestore);
        var before = room.State!.Me;
        room.Disconnect();
        await Until(() => guest.Engine!.Get("pause") == "yes", "房主断线后未冻结来宾");
        await Until(() => room.Active && room.State!.Me != before && joined.State?.Owner?.Id == room.State.Me,
            "播放中房主未能恢复", 16000);
        Check(host.Engine!.Get("pause") == "yes" && guest.Engine!.Get("pause") == "yes", "断线恢复后保持暂停等待房主");
        Click(host.PlayButton);
        await Until(() => guest.Engine!.Get("pause") == "no", "断线重连后未能继续跟随");
        host.AutoPlay.IsChecked = true;
        Click(host.PreviousItemButton);
        await Until(() => guest.CurrentId == episodes[0].Id && guest.Engine?.Get("vo-configured") == "yes" &&
            room.Statuses.Values.Contains("playing"), "房主和来宾未能回到第一集");
        host.Seek(81);
        await Until(() => guest.Timeline.Value > 80 && Difference() < .65, "片尾前未能校准位置");
        await Until(() => guest.CurrentId == episodes[1].Id && guest.Engine?.Get("vo-configured") == "yes" &&
            room.Statuses.Values.Contains("playing"), "自然播放结束后未自动跟随下一集", 22000);
        Check(host.CurrentId == episodes[1].Id && guest.Room == joined && host.Room == room,
            "片尾自然连播时来宾等待房主切集并留在原房间");
        Click(host.RoomView.Leave);
        Check(room.Active, "房主解散需要二次点击");
        Click(host.RoomView.Leave);
        await Until(() => guest.Room == null && host.Room == null && guest.Engine!.Get("pause") == "yes", "解散未让来宾暂停");
        Check(guest.PlayButton.IsEnabled && guest.RoomView.Log.Children.Count == 0 && guest.Timeline.IsHitTestVisible,
            "解散清空聊天并恢复独立播放控制");
        await Close(guest);
        await Close(host);
    }
}
