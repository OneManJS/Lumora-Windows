using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Lumora.Windows;
using Lumora.Windows.Playback;

internal static partial class Program
{
    private static void CheckMomentStorage(string dir)
    {
        var prefs = Path.Combine(dir, "library.json");
        var path = Path.ChangeExtension(prefs, ".moments");
        void SignIn(string token) => File.WriteAllText(prefs,
            JsonSerializer.Serialize(new Preferences("设备", "http://localhost/", token)));
        var key = MomentBook.MediaKey("item", "source-1");
        var other = MomentBook.MediaKey("item", "source-2");
        var mark = new Moment(Guid.NewGuid(), 11.5, null, "海岸边的灯光");
        bool Denied(Action action)
        {
            try { action(); return false; }
            catch (Exception ex) when (MomentBook.StorageError(ex)) { return true; }
        }
        var guest = MomentBook.Library(prefs, null);
        Check(guest.Replace(key, [], [mark]) == MomentBook.Change.Saved && !File.Exists(path) &&
            guest.Load(key).Single() == mark && MomentBook.Library(prefs, null).Load(key).Length == 0,
            "不保持登录时书签只在同一会话生效");
        guest.EndLogin();
        Check(Denied(() => guest.Replace(key, [], [mark])), "登出后不接受旧窗口写入");
        SignIn("账户一");
        var a = MomentBook.Library(prefs, "账户一");
        var b = MomentBook.Library(prefs, "账户一");
        Check(a.Replace(key, [], [mark]) == MomentBook.Change.Saved && b.Load(key).Single() == mark &&
            b.Load(other).Length == 0 && b.Replace(key, [], [mark]) == MomentBook.Change.Conflict,
            "保持登录时可重新读取，隔离不同版本，旧快照写入被拒绝");
        var encrypted = File.ReadAllBytes(path);
        Check(encrypted.AsSpan().IndexOf(Encoding.UTF8.GetBytes(mark.Name)) < 0 &&
              encrypted.AsSpan().IndexOf(Encoding.UTF8.GetBytes(key)) < 0, "加密文件不含名称或键的明文");
        SignIn("账户二");
        Check(Denied(() => a.Load(key)) && Denied(() => b.Replace(key, [mark], [])), "换登录后旧会话不能读取或修改书签");
        var c = MomentBook.Library(prefs, "账户二");
        Check(Denied(() => c.Load(key)), "不同登录无法解密原有记录");
        MomentBook.ClearPrevious(prefs, "账户二");
        Check(!File.Exists(path) && c.Replace(other, [], [mark]) == MomentBook.Change.Saved, "手动登录清理旧账号记录");
        a.EndLogin();
        MomentBook.ClearPrevious(prefs, "账户一");
        Check(c.Load(other).Single() == mark, "旧窗口退出或迟到的清理指令不能删除新账号书签");
        c.EndLogin();
        Check(!File.Exists(path), "退出当前账号时清理媒体库书签文件");
        var book = MomentBook.Session();
        Check(Denied(() => book.Replace(key, [], [mark with { Start = double.NaN }])) &&
              Denied(() => book.Replace(key, [], [mark with { End = mark.Start + .1 }])) &&
              Denied(() => book.Replace(key, [], [mark with { Name = new string('字', 49) }])) &&
              Denied(() => book.Replace(key, [], [mark, mark])), "拒绝非法时间、过短片段、过长名称与重复标识");
        var batch = Enumerable.Range(1, 41).Select(i => mark with { Id = Guid.NewGuid(), Start = i }).ToArray();
        Check(Denied(() => book.Replace(key, [], batch)), "每片最多保存四十项，不自动淘汰");
        for (int i = 0; i < 26; i++) book.Replace(MomentBook.MediaKey("limit", i.ToString()), [], batch[..(i == 25 ? 24 : 40)]);
        Check(book.Replace(other, [], [mark]) == MomentBook.Change.Full && book.Load(other).Length == 0,
            "总量满一千零二十四时不覆盖已有记录");
    }

    private static async Task MomentChecksAsync(string folder)
    {
        var temp = Directory.CreateTempSubdirectory("lumora-marks-");
        try
        {
            CheckMomentStorage(temp.FullName);
            var file = Path.Combine(temp.FullName, "海边的夜航.mp4");
            var next = Path.Combine(temp.FullName, "峡湾.mp4");
            File.Copy(Path.Combine(folder, "回看练习.mp4"), file);
            File.Copy(file, next);
            var path = Path.Combine(temp.FullName, "prefs", "viewer.json");
            var storeFile = Path.ChangeExtension(path, ".filemarks");
            var key = LocalBookmarks.Identity(file)!;
            var player = new PlayerView(new LocalSelection([file, next])) { Silent = true, MomentStore = MomentBook.Files(path) };
            var host = player.Standalone();
            Show(host);
            try
            {
                await Ready(player);
                Click(player.PlayButton);
                await Until(() => player.LastSample?.Paused == true && player.MarksReady, "暂停或书签加载失败");
                var engine = player.Engine!;
                Click(player.Chapters);
                var pane = player.MarksPane!;
                player.UpdateLayout();
                Check(pane is { IsVisible: true } && pane.Empty.IsVisible && pane.Privacy.Text.Contains("加密") &&
                      Equals(player.Chapters.Content, "书签"), "无章节显示书签入口，空列表可直接添加");
                async Task Jump(double t)
                {
                    player.Seek(t);
                    await Until(() => Math.Abs(player.LastSample!.Position - t) < .15 && pane.Save.IsEnabled &&
                        engine.Get("seeking") != "yes" && pane.Save.Content.ToString()!.Contains(PlayerView.Clock(t)), "未完成定位 " + t);
                }
                Button Row(int i, string? tool = null)
                {
                    pane.UpdateLayout();
                    var row = (FrameworkElement)pane.Rows.ItemContainerGenerator.ContainerFromIndex(i);
                    return VisualElements<Button>(row).Single(b => tool == null ? b.Content is StackPanel : Equals(b.ToolTip, tool));
                }
                await Jump(29);
                pane.NameEntry.Text = "渔船驶入海湾";
                SendKey(pane.NameEntry, Key.Enter);
                await Until(() => player.MarksReady && player.Marks.Count == 1, "回车保存失败");
                Check(player.Marks[0].Name == "渔船驶入海湾" && pane.NameEntry.Text == "" &&
                    player.TimelineMarks.Children.OfType<Border>().Count(b => b.Background == Brushes.Gold) == 1,
                    "命名书签保存到实际暂停帧，进度条同步标记");
                player.SetPreview(29, player.Timeline.ActualWidth * 29 / player.Timeline.Maximum);
                Check(player.PositionHint.Text.Contains("渔船驶入海湾"), "悬停在书签旁显示名称");
                Click(pane.Save);
                Check(player.Marks.Count == 1 && player.MarksReady, "拒绝重复保存同一画面");
                await Jump(9);
                Check(player.MomentKey(Key.B, ModifierKeys.Control) && !player.MomentKey(Key.B, ModifierKeys.None),
                    "Ctrl+B 快速添加，单独 B 仍是循环终点");
                await Until(() => player.MarksReady && player.Marks.Count == 2, "快速添加未写入");
                Click(Row(0, "重命名"));
                pane.NameEntry.Text = "放弃";
                SendKey(pane.NameEntry, Key.Escape);
                Check(!pane.Editing && pane.IsVisible && player.Marks[0].Name == "", "Esc 取消改名并保留书签页");
                Click(Row(0, "重命名"));
                pane.NameEntry.Text = "  初见灯塔  ";
                Click(pane.Save);
                await Until(() => player.MarksReady && player.Marks[0].Name == "初见灯塔", "重命名未保存");
                Check(player.Marks[0].Start < player.Marks[1].Start && pane.NameEntry.MaxLength == 48 &&
                    VisualElements<TextBlock>(Row(0)).Any(t => t.Text == "初见灯塔"), "按时间排序，改名即时可见，输入限制生效");
                Click(Row(1, "移除书签"));
                await Until(() => player.MarksReady && player.Marks.Count == 1 && pane.Undo.IsVisible, "移除书签失败");
                Click(pane.Undo);
                await Until(() => player.MarksReady && player.Marks.Count == 2 && !pane.Undo.IsVisible, "撤销移除失败");
                Check(player.Marks[1].Name == "渔船驶入海湾", "撤销后恢复原名称、时间和顺序");
                await Jump(18);
                SendKey(player, Key.A);
                await Jump(22);
                SendKey(player, Key.B);
                await Until(() => pane.Segment.IsEnabled && engine.Number("ab-loop-b") >= 21.9, "A–B 设点失败");
                pane.NameEntry.Text = "月光下的海浪";
                Click(pane.Segment);
                await Until(() => player.MarksReady && player.Marks.Count == 3, "循环片段未保存");
                SendKey(player, Key.C);
                await Until(() => !pane.Segment.IsEnabled && engine.Get("ab-loop-b") == "no", "未退出片段循环");
                Click(Row(2));
                await Until(() => player.LastSample is { Position: > 28.9 and < 29.2, Paused: true }, "点书签未定位或丢失暂停");
                Check(player.Marks[1].End > 21.9 && player.Marks[1].Name == "月光下的海浪", "保存区间后仍能暂停跳转单点");
                await Task.Delay(1450);
                await CapturePlayer(player, "moments");
                host.Width = host.MinWidth;
                host.Height = host.MinHeight;
                await CapturePlayer(player, "moments-small");
                Check(pane.Scroller.ViewportHeight > 60 && Row(0).ActualWidth > 125 && pane.Save.ActualWidth > 110,
                    "最小窗口可滚动列表，播放和添加按钮保持可用");
                Click(Row(1));
                await Until(() => player.LastSample is { Paused: false, Position: >= 17.9 and < 20 } &&
                    engine.Number("ab-loop-b") > 21.9, "已保存的循环片段未开始播放");
                await Until(() => player.LastSample!.Position > 21.4, "未播放到区间末尾");
                await Until(() => player.LastSample!.Position < 19, "到达终点没有循环");
                Check(player.FileIndex == 0 && engine.Number("ab-loop-a") >= 17.9, "片段自动回到起点，不触发队列切换");
                Click(player.PlayButton);
                await Until(() => player.LastSample!.Paused, "暂停复读失败");
                Click(Row(0));
                await Until(() => player.LastSample!.Position is >= 8.9 and <= 9.2 && engine.Get("ab-loop-b") == "no",
                    "单点跳转未退出片段循环");
                var stale = Row(0, "移除书签");
                Click(player.NextItemButton);
                await Until(() => player.FileIndex == 1 && player.MarksReady && player.MarksPane == null && player.LastSample != null,
                    "切换文件未关闭旧书签面板");
                Click(stale);
                Click(pane.Save);
                Check(player.Marks.Count == 0 && MomentBook.Files(path).Load(key).Length == 3, "旧面板和按钮不能改动下一项或原片书签");
                Click(player.PreviousItemButton);
                await Until(() => player.FileIndex == 0 && player.MarksReady && player.Marks.Count == 3, "队列切回未恢复三项");
                Check(player.MomentKey(Key.B, ModifierKeys.Control | ModifierKeys.Shift) && player.MarksPane!.Rows.Items.Count == 3,
                    "切回原片，Ctrl+Shift+B 恢复书签列表");
                var other = MomentBook.Files(path);
                var saved = other.Load(key);
                Check(other.Replace(key, saved, saved[..2]) == MomentBook.Change.Saved, "第二个窗口移除了最后一项");
                pane = player.MarksPane!;
                Click(Row(0, "移除书签"));
                await Until(() => player.MarksReady && player.Marks.Count == 2, "并发改动未刷新");
                Check(pane.Summary.Text.Contains("其他窗口") && other.Load(key).SequenceEqual(saved[..2]), "并发编辑冲突会刷新并提示，不覆盖");
                player.Seek(35);
                await Until(() => player.LastSample!.Position >= 34.9 && pane.Save.IsEnabled, "退出前定位失败");
                Click(pane.Save);
            }
            finally { await Close(player); }
            Check(File.Exists(storeFile) && MomentBook.Files(path).Load(key).Length == 3 &&
                !File.Exists(LocalBookmarks.Storage(path)) && !File.Exists(path), "添加后立即退出也完成保存，不启用本地续播");
            var reopened = new PlayerView(file) { MomentStore = MomentBook.Files(path), Silent = true };
            Show(reopened);
            try
            {
                await Ready(reopened);
                await Until(() => reopened.MarksReady, "重启后未读取书签");
                Check(reopened.Marks.Count == 3 && reopened.Marks[1].End >= 21.9, "重新打开后保留命名片段和单点");
            }
            finally { await Close(reopened); }
            File.SetLastWriteTimeUtc(file, File.GetLastWriteTimeUtc(file).AddHours(-2));
            Check(MomentBook.Files(path).Load(LocalBookmarks.Identity(file)!).Length == 0, "同一路径替换文件后不沿用旧书签");
            var window = new MainWindow(Path.ChangeExtension(path, ".login"));
            Show(window);
            Click(window.Welcome.LocalSettings);
            var page = (SettingsPane)window.GuestPanel.Content;
            Click(page.ClearFileMarks);
            Check(File.Exists(storeFile) && Equals(page.ClearFileMarks.Content, "撤销清空"), "点击清空不立即删除书签");
            Click(page.ClearFileMarks);
            Click(page.Save);
            Check(MomentBook.Files(path).Load(key).Length == 3, "设置页可以撤销待执行的书签清理");
            Click(window.Welcome.LocalSettings);
            page = (SettingsPane)window.GuestPanel.Content;
            Click(page.ClearFileMarks);
            Click(page.Save);
            Check(!File.Exists(storeFile) && File.Exists(file) && !File.Exists(LocalBookmarks.Storage(path)),
                "保存后清空所有本地书签，不影响原片与续播设置");
            window.Close();
            File.WriteAllBytes(storeFile, [0, 1, 2]);
            var damaged = new PlayerView(file) { MomentStore = MomentBook.Files(path), Silent = true };
            Show(damaged);
            try
            {
                await Ready(damaged);
                Click(damaged.Chapters);
                await Until(() => damaged.MarksPane?.Summary.Text.Contains("无法读取") == true, "损坏未提示");
                Check(!damaged.MarksPane!.Save.IsEnabled && damaged.LastSample!.Position > 0 && new FileInfo(storeFile).Length == 3,
                    "损坏时停止写入，保留原文件，不打断播放");
                File.Delete(storeFile);
                Click(damaged.Chapters);
                Click(damaged.Chapters);
                await Until(() => damaged.MarksReady && damaged.MarksPane!.Save.IsEnabled, "修复损坏文件后未能重试");
                Check(damaged.Marks.Count == 0, "重开面板可恢复操作");
            }
            finally { await Close(damaged); }
        }
        finally { temp.Delete(true); }
    }
}
