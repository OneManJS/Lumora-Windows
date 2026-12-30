using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using Lumora.Windows;
using Lumora.Windows.Playback;

internal static partial class Program
{
    private static async Task CheckBookmarksAsync(string samples)
    {
        var temp = Directory.CreateTempSubdirectory("lumora-local-");
        var file = Path.Combine(temp.FullName, "重启后继续 · 练习.mp4");
        var source = Path.Combine(samples, "回看练习.mp4");
        var settings = Path.Combine(temp.FullName, "viewer.json");
        string storage = LocalBookmarks.Storage(settings);
        File.Copy(source, file);
        try
        {
            var config = ViewerSettings.Read(settings);
            Check(config.LocalAutoPlay && config.LocalResumeId == Guid.Empty && !File.Exists(storage),
                "默认连播本地队列，不记录跨启动进度");
            var window = new MainWindow(Path.Combine(temp.FullName, "windows.json"));
            Show(window);
            Click(window.Welcome.LocalSettings);
            var page = (SettingsPane)window.GuestPanel.Content;
            page.ContinuousFiles.IsChecked = false;
            page.LocalResume.IsChecked = true;
            Click(page.Save);
            config = ViewerSettings.Read(settings);
            var policy = config.LocalResumeId;
            Check(!config.LocalAutoPlay && policy != Guid.Empty && !File.Exists(storage),
                "未登录也能独立关闭本地连播并开启本机进度，保存偏好未写入影片");
            await window.OpenLocalAsync([file]);
            var first = window.ActivePlayer!;
            first.Silent = true;
            await Ready(first);
            Click(first.PlayButton);
            await Until(() => first.LastSample?.Paused == true, "本地记忆前暂停失败");
            first.Seek(23.75);
            await Until(() => first.LastSample?.Position is > 23.74 and < 23.8, "记忆前跳转失败");
            Check(!first.AutoPlay.IsChecked.GetValueOrDefault() && first.Target == null, "本地连播设置已应用，未创建媒体库会话");
            first.Close();
            await window.OpenLocalAsync([file]);
            var fast = window.ActivePlayer!;
            fast.Silent = true;
            await Ready(fast);
            await Until(() => fast.LastSample != null, "立即重开未出画");
            Check(fast.LastSample!.Position is >= 23.74 and < 24.7, "返回后立即重开同一文件不丢失本地进度");
            Click(fast.PlayButton);
            await Until(() => fast.LastSample.Paused, "重开没有暂停");
            fast.Seek(23.75);
            await Until(() => fast.LastSample.Position is > 23.74 and < 23.8, "重新确认位置失败");
            await Close(fast);
            var id = LocalBookmarks.Find(settings, policy, file);
            Check(id?.Seconds is > 23.74 and < 23.8 && !Encoding.UTF8.GetString(File.ReadAllBytes(storage)).Contains("重启后继续")
                && !File.ReadAllText(settings).Contains("练习"), "退出后已加密本地位置，设置与进度文件不暴露路径");
            await ReopenProcessAsync(file);
            Check(!File.Exists(storage), "在新进程自然播完后清除上次进度");
            var point = id! with { Seconds = 18.5 };
            LocalBookmarks.Remember(settings, policy, point);
            File.SetLastWriteTimeUtc(file, File.GetLastWriteTimeUtc(file).AddMinutes(2));
            var changed = LocalBookmarks.Find(settings, policy, file)!;
            Check(changed.Id != point.Id && changed.Seconds == 0, "同名、同大小文件更新后旧进度不生效");
            LocalBookmarks.Remember(settings, policy, changed with { Seconds = 21.25 });
            File.WriteAllText(storage, "手动构造的损坏记录");
            Check(LocalBookmarks.Find(settings, policy, file)!.Seconds == 0, "损坏的进度文件降级到从头播放");
            await window.OpenLocalAsync([file]);
            var current = window.ActivePlayer!;
            current.Silent = true;
            await Ready(current);
            Check(current.LastSample?.Position < 2, "损坏记录不阻止解码和播放");
            current.Seek(14);
            await Until(() => current.LastSample?.Position is > 13.95 and < 15, "清空前位置未生效");
            await Close(current);
            Check(LocalBookmarks.Find(settings, policy, file)!.Seconds > 13.95, "下一次停止后修复损坏记录");
            var active = new PlayerView(file) { Silent = true, LocalSettingsPath = settings };
            active.ApplySettings(config);
            Show(active);
            await Ready(active);
            Click(active.PlayButton);
            await Until(() => active.LastSample?.Paused == true, "旧窗口暂停失败");
            Click(window.Welcome.LocalSettings);
            page = (SettingsPane)window.GuestPanel.Content;
            Click(page.ClearLocal);
            Check(File.Exists(storage), "只点击清空不立即修改磁盘");
            Click(page.ClearLocal);
            Click(page.Save);
            Check(ViewerSettings.Read(settings).LocalResumeId == policy && File.Exists(storage), "保存前可以撤销清空");
            Click(window.Welcome.LocalSettings);
            page = (SettingsPane)window.GuestPanel.Content;
            Click(page.ClearLocal);
            Click(page.Save);
            var newId = ViewerSettings.Read(settings).LocalResumeId;
            Check(newId != policy && newId != Guid.Empty && !File.Exists(storage), "清空记录后仍为启用状态，旧写入标识失效");
            await Close(active);
            Check(!File.Exists(storage), "旧窗口晚退出不恢复已清除的观看记录");
            await Task.WhenAll(Enumerable.Range(0, 8).Select(i => Task.Run(() =>
                LocalBookmarks.Remember(settings, newId, new LocalBookmarks.Point(i.ToString("X64"), 5)))));
            LocalBookmarks.Remember(settings, newId, changed with { Seconds = 41 });
            for (int i = 8; i < 136; i++)
                LocalBookmarks.Remember(settings, newId, new LocalBookmarks.Point(i.ToString("X64"), 7));
            Check(LocalBookmarks.Find(settings, newId, file)!.Seconds == 0 && new FileInfo(storage).Length <= 65536,
                "并发写入后仅保留最近 128 项，按上限淘汰旧记录");
            Click(window.Welcome.LocalSettings);
            page = (SettingsPane)window.GuestPanel.Content;
            page.LocalResume.IsChecked = false;
            Click(page.Save);
            Check(!File.Exists(storage) && ViewerSettings.Read(settings).LocalResumeId == Guid.Empty &&
                File.Exists(file), "关闭跨启动记忆后清除磁盘记录并保留原视频");
            window.Close();
        }
        finally
        {
            foreach (var path in new[] { file, storage, settings, Path.Combine(temp.FullName, "windows.json") })
                File.Delete(path);
            temp.Delete();
        }
    }

    private static async Task ReopenProcessAsync(string file)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
            ArgumentList = { typeof(Program).Assembly.Location, "--file-reopen", file, _output }
        };
        start.Environment.Remove("LUMORA_TEST_PASSWORD");
        using var child = Process.Start(start)!;
        var output = child.StandardOutput.ReadToEndAsync();
        var errors = child.StandardError.ReadToEndAsync();
        try { await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(40)); }
        finally { if (!child.HasExited) { child.Kill(); await child.WaitForExitAsync(); } }
        var log = await output;
        if (child.ExitCode != 0 || !log.Contains("全部验收通过"))
            throw new InvalidOperationException("独立进程恢复失败。" + log + await errors);
        Console.WriteLine(log.Replace("全部验收通过", "").Trim());
    }

    private static async Task CheckFileReopenAsync(string file)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        string settings = Path.Combine(Path.GetDirectoryName(file)!, "viewer.json");
        var player = new PlayerView(file) { Silent = true, LocalSettingsPath = settings };
        player.ApplySettings(ViewerSettings.Read(settings));
        Show(player);
        await Ready(player);
        await Until(() => player.LastSample != null, "重启后没有有效采样");
        var initial = player.LastSample!.Position;
        Console.WriteLine($"本地重启 · 保存 23.750，首次采样 {initial:F3}");
        // 新版续播操作在画面左下方，顶栏保留给编码信息。核对提示位置和真实操作。
        await Until(() => player.JumpNotice?.Showing == true, "重启后没有提供续播操作");
        var notice = player.JumpNotice!;
        Check(initial is >= 23.74 and <= 24.75 && notice.Note.Text == "已续播至 00:23" &&
            notice.Act.Content as string == "从头播放", "独立进程恢复到原文件位置，并提示从头播放入口");
        Click(player.PlayButton);
        await Until(() => player.LastSample.Paused, "续播后暂停失败");
        var before = player.LastSample.Position;
        Click(notice.Act);
        await Until(() => player.LastSample is { Position: < .1, Paused: true } && notice.Showing &&
            notice.Act.Content as string == "返回原处", "续播提示未能从头播放");
        Click(notice.Act);
        await Until(() => player.LastSample.Paused && Math.Abs(player.LastSample.Position - before) < .06,
            "未能撤销从头播放");
        Check(!notice.Showing && !player.UseReturnPoint(true), "本地续播可从头看、撤销到原暂停帧，撤销仅生效一次");
        Click(player.PlayButton);
        await Until(() => !player.LastSample.Paused, "撤销后没有继续播放");
        player.Seek(player.Timeline.Maximum);
        await player.Finished.WaitAsync(TimeSpan.FromSeconds(6));
        Check(player.Completed && player.Error == null, "重开文件自然结束");
    }
}
