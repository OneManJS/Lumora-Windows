using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows.Automation;
using System.Windows.Controls;
using Lumora.Windows;
using Lumora.Windows.Playback;

internal static partial class Program
{
    private static SettingsPane OpenTracks(MainWindow main)
    {
        Click(main.OpenSettings);
        var pane = (SettingsPane)main.SubPage.Content;
        Click(pane.Tracks);
        return pane;
    }

    private static void ChooseRetention(SettingsPane pane, string mode)
    {
        Click(pane.TrackRetention!);
        ClickEntry(pane.TrackRetention!.ContextMenu, mode);
        pane.TrackRetention.ContextMenu.IsOpen = false;
        Click(pane.Save);
    }

    private static async Task CheckSavedTracksAsync(string address, string file)
    {
        var root = Path.Combine(Path.GetDirectoryName(file)!, "选轨记忆");
        var settings = Path.Combine(root, "windows.json");
        var tracks = Path.ChangeExtension(settings, ".tracks");
        var viewer = Path.Combine(root, "viewer.json");
        var defaults = new ViewerSettings(AudioLanguage: "zh", SubtitleLanguage: "off");
        defaults.Write(viewer);
        async Task<MainWindow> Login(bool remember)
        {
            var window = new MainWindow(settings);
            Show(window);
            window.NameBox.Text = "admin";
            window.Password.Password = Environment.GetEnvironmentVariable("LUMORA_TEST_PASSWORD")!;
            window.ServerBox.Text = address;
            window.Remember.IsChecked = remember;
            Click(window.LoginButton);
            await Until(() => window.Client != null && window.Cards.Children.Count > 0, "选轨验收未能登录");
            return window;
        }

        var temporary = await Login(false);
        var toggle = OpenTracks(temporary).TrackRetention!;
        Click(toggle);
        Check(toggle.ContextMenu.Items.Count == 2 && toggle.ContextMenu.Items.OfType<MenuItem>()
            .All(e => !Equals(e.Header, "重启后保留")), "未保持登录时不提供跨启动选轨记忆");
        toggle.ContextMenu.IsOpen = false;
        temporary.Close();
        var main = await Login(true);
        var prefs = OpenTracks(main);
        Check(AutomationProperties.GetName(prefs.TrackRetention!).EndsWith("本次登录") && !File.Exists(tracks),
            "保持登录仍默认只在本次登录记忆，未生成选轨文件");
        ChooseRetention(prefs, "重启后保留");
        Check(File.Exists(tracks) && !File.ReadAllText(viewer).Contains("KeepTracks"),
            "跨启动记忆仅在用户选择后开启，不会写入所有账号共用的偏好");
        var owner = main.Client!;
        var item = await owner.DetailsAsync("film3", None);
        var player = main.CreatePlayer(owner, item, null);
        player.Silent = true;
        var running = main.PresentAsync(player);
        await Ready(player);
        await Until(() => player.LastSample is { Audio: 1, Subtitle: -1 }, "默认语言或关闭字幕没有生效");
        player.SelectAudio(player.Engine!.Tracks("audio").Single(t => t.Language == "eng"));
        ClickEntry(player.CaptionMenu(false), "服务器");
        await Until(() => player.LastSample is { Audio: 2, Subtitle: 4 }, "选轨记录未准备就绪");
        ClickEntry(player.CaptionMenu(true), "英语");
        await Until(() => player.Engine!.Get("secondary-sub-text")?.Contains("first star") == true, "副字幕未选择");
        player.Close();
        await running.WaitAsync(TimeSpan.FromSeconds(10));
        var connection = File.ReadAllText(settings);
        var login = JsonSerializer.Deserialize<Preferences>(connection)!.Login!;
        main.Close();
        var bytes = File.ReadAllBytes(tracks);
        var restored = TrackMemory.Unprotect(bytes, defaults, login).Recall(item);
        Check(File.ReadAllText(settings) == connection && !Encoding.UTF8.GetString(bytes).Contains("film1") &&
            restored is { Audio.Language: "en", Main.Language: "chs", Secondary.Language: "en" },
            "正常关闭只更新加密选轨文件，不改写登录凭据，保留三条语言偏好");
        Check(TrackMemory.Unprotect(bytes, defaults with { AudioLanguage = "ja" }, login).Recall(item) == null,
            "首选语言变化后不再套用上次手选记录");
        bool isolated = false;
        try { TrackMemory.Unprotect(bytes, defaults, "其他登录"); }
        catch (CryptographicException) { isolated = true; }
        Check(isolated, "同一电脑上的另一登录不能恢复原会话的选轨记录");

        // 启动干净进程，移除临时口令。跨进程验收只能使用设置文件恢复会话。
        var start = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
            ArgumentList = { typeof(Program).Assembly.Location, "--restored-tracks", settings, _output }
        };
        start.Environment.Remove("LUMORA_TEST_PASSWORD");
        using var child = Process.Start(start)!;
        var output = child.StandardOutput.ReadToEndAsync();
        var errors = child.StandardError.ReadToEndAsync();
        try { await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(45)); }
        finally { if (!child.HasExited) { child.Kill(); await child.WaitForExitAsync(); } }
        var log = await output;
        if (child.ExitCode != 0 || !log.Contains("全部验收通过")) throw new Exception("新进程恢复失败。" + await errors);
        foreach (var line in log.Split('\n').Where(line => line.StartsWith("通过 ·")))
            Console.WriteLine(line.TrimEnd());
        Check(!File.Exists(tracks) && JsonSerializer.Deserialize<Preferences>(File.ReadAllText(settings))!.Login == null,
            "退出账号清理加密选轨文件和保存的登录凭据");
    }

    private static async Task CheckRestoredTracksAsync(string settings)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        var tracks = Path.ChangeExtension(settings, ".tracks");
        async Task<MainWindow> Restore()
        {
            var window = new MainWindow(settings);
            Show(window);
            await Until(() => window.Client != null && window.Cards.Children.Count > 0, "未能恢复登录");
            return window;
        }
        var second = await Restore();
        var client = second.Client!;
        var next = await client.DetailsAsync("film6", None);
        var player = second.CreatePlayer(client, next, null);
        player.Silent = true;
        var playing = second.PresentAsync(player);
        await Ready(player);
        await Until(() => player.LastSample is { Audio: 3, Subtitle: 5 } &&
            player.Engine!.Get("secondary-sub-text")?.Contains("first star") == true, "跨进程未按语言恢复三条轨道");
        Check(player.Engine!.Get("sub-text")?.Contains("第一颗") == true,
            "全新进程自动登录后跨集重选英语音轨与中英双字幕，流索引从 2、4 变为 3、5");
        player.Close();
        await playing.WaitAsync(TimeSpan.FromSeconds(10));
        var pane = OpenTracks(second);
        await Task.Delay(220);
        Capture(second, "settings-saved-tracks");
        Check(AutomationProperties.GetName(pane.TrackRetention!).EndsWith("重启后保留"), "重启后显示当前账号选择的保留方式");
        ChooseRetention(pane, "本次登录");
        Check(!File.Exists(tracks), "改回本次登录后立即清除磁盘上的选轨记录");
        ChooseRetention(OpenTracks(second), "重启后保留");
        second.Close();
        File.WriteAllBytes(tracks, [1, 2, 3]);
        var third = await Restore();
        var recovered = OpenTracks(third);
        Check(AutomationProperties.GetName(recovered.TrackRetention!).EndsWith("本次登录"),
            "损坏的选轨文件不会影响登录，改用本次登录偏好");
        ChooseRetention(recovered, "重启后保留");
        Check(File.Exists(tracks) && new FileInfo(tracks).Length > 3, "重新开启会生成新的加密记录");
        Click(third.SignOut);
        await Until(() => third.Client == null, "选轨验收退出超时");
        third.Close();
    }
}
