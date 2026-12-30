using System.IO;
using System.Windows;
using System.Windows.Controls;
using Lumora.Windows;
using Lumora.Windows.Playback;

internal static partial class Program
{
    private static async Task CheckCaptionSwitchesAsync(string folder)
    {
        var temp = Directory.CreateTempSubdirectory("lumora-caption-switch-");
        try
        {
            var files = new List<string>();
            for (int i = 0; i < 6; i++)
            {
                string name = $"潮汐 第{i + 1}集";
                string file = Path.Combine(temp.FullName, name + ".mp4");
                File.Copy(Path.Combine(folder, "回看练习.mp4"), file);
                files.Add(file);
                string dir = i % 2 == 0 ? temp.FullName : temp.CreateSubdirectory("Subs").FullName;
                void Write(string lang, string line) => File.WriteAllText(Path.Combine(dir, $"{name}.{lang}.srt"),
                    $"1\n00:00:00,000 --> 00:01:04,000\n{line}\n\n");
                Write("en", $"Tide {i + 1}");
                Write("zh-Hans", name);
            }
            for (int run = 1; run <= 6; run++)
            {
                var player = new PlayerView(new LocalSelection(files.ToArray())) { Silent = true };
                player.ApplySettings(new ViewerSettings(SubtitleLanguage: "chs", SecondaryLanguage: "en"));
                Show(player);
                try
                {
                    await Ready(player);
                    if (run % 2 == 0) Click(player.PlayButton);
                    for (int i = 0; i < files.Count; i++)
                    {
                        if (i != 0) Click(player.NextItemButton);
                        await Until(() => player.FileIndex == i && player.LastSample?.Paused == (run % 2 == 0) &&
                            player.Controls.IsEnabled, "换片后播放状态异常");
                        var engine = player.Engine!;
                        try
                        {
                            await Until(() => engine.Get("sub-text")?.Contains($"潮汐 第{i + 1}集") == true &&
                                engine.Get("secondary-sub-text")?.Contains($"Tide {i + 1}") == true &&
                                Equals(player.SubtitleButton.Content, "双字幕"), "未选中对应集的两条字幕", 2600);
                        }
                        catch (TimeoutException)
                        {
                            Console.WriteLine($"第 {run} 轮，第 {i + 1} 集，轨道更新 {engine.TrackRevision} 次，" +
                                $"主轨 {engine.Get("sid")}，副轨 {engine.Get("secondary-sid")}，" +
                                $"已载入 {engine.Tracks("sub").Count} 条字幕，位置 {engine.Number("time-pos"):0.000}");
                            throw;
                        }
                    }
                    Check(player.Engine!.Tracks("sub").Count == 2,
                        $"第 {run} 轮，连续 6 个文件从同目录和字幕目录按语言双显，没有带入上一集的字幕");
                }
                finally { await Close(player); }
            }
        }
        finally { temp.Delete(true); }
    }

    private static async Task CheckLocalCaptionsAsync(string folder)
    {
        var temp = Directory.CreateTempSubdirectory("lumora-sidecars-");
        try
        {
            string Copy(string name)
            {
                var file = Path.Combine(temp.FullName, name + ".mp4");
                File.Copy(Path.Combine(folder, "回看练习.mp4"), file);
                return file;
            }
            string Caption(string name, string words, string? subfolder = null)
            {
                var dir = subfolder == null ? temp : temp.CreateSubdirectory(subfolder);
                var file = Path.Combine(dir.FullName, name + ".srt");
                File.WriteAllText(file, $"1\n00:00:00,000 --> 00:01:03,000\n{words}\n\n");
                return file;
            }
            var one = Copy("星海 1");
            var ten = Copy("星海 10");
            var cn = Caption("星海 1.zh-Hans", "第一集，简体");
            Caption("星海 1.en", "Episode one");
            Caption("星海 10.zh-Hans", "第十集，简体", "Subs");
            Caption("星海 10.en", "Episode ten", "Subtitles");
            var tc = Caption("星海 10.zh-Hant", "第十集，繁體", "字幕");
            Caption("星海 10.en", "不应出现下一季", "其他季");
            Caption("星海 10.flower", "无关命名");
            Caption("星海 100.en", "第一百集");
            Caption("星海 10.预告", "预告", "字幕");
            var manual = Caption("独立选择.en", "Manual track", "其他季");
            var alone = await LocalFiles.ResolveAsync([manual], None);
            Check(alone.Paths.Length == 0 && alone.Notice?.Contains("先播放视频") == true,
                "单独拖入字幕有引导，不误当作视频");
            Check(LocalFiles.FileEffect(DragDropEffects.All) == DragDropEffects.Copy &&
                  LocalFiles.FileEffect(DragDropEffects.Link | DragDropEffects.Move) == DragDropEffects.Link &&
                  LocalFiles.FileEffect(DragDropEffects.Move) == DragDropEffects.None, "接收文件时绝不向资源管理器返回移动");
            var hidden = temp.CreateSubdirectory("子目录").CreateSubdirectory("字幕");
            hidden.Attributes |= FileAttributes.Hidden;
            Check(LocalFiles.SubtitleFolders(Path.Combine(hidden.Parent!.FullName, "视频.mp4")) == "" &&
                  LocalFiles.SubtitleFolders(one) == "Subs;Subtitles;字幕", "只补充本层约定的可见字幕目录");
            var player = new PlayerView(new LocalSelection([one, ten])) { Silent = true };
            player.ApplySettings(new ViewerSettings(SubtitleLanguage: "chs", SecondaryLanguage: "en"));
            Show(player);
            try
            {
                await Ready(player);
                bool Texts(string main, string extra) =>
                    player.Engine!.Get("sub-text")?.Contains(main) == true &&
                    player.Engine!.Get("secondary-sub-text")?.Contains(extra) == true;
                await Until(() => Texts("第一集，简体", "Episode one") && Equals(player.SubtitleButton.Content, "双字幕"),
                    "同名字幕未双显");
                Check(player.Engine!.Tracks("sub").Count == 2 && Equals(player.SubtitleButton.Content, "双字幕"),
                    "同目录语言后缀自动选择简中和英语两轨，未引入第十集字幕");
                player.AddCompanionFile(cn);
                await Task.Delay(360);
                Check(player.Engine.Tracks("sub").Count == 2 && Texts("第一集，简体", "Episode one"), "再次拖入已选轨道不重复载入");
                Check(player.AddCompanionFile(manual, DragDropKeyStates.ShiftKey | DragDropKeyStates.LeftMouseButton),
                    "识别 Shift 拖入的本地字幕");
                // 字幕文本直接从内核读取，轨道选择由属性事件更新，二者可能相差一轮轮询。
                await Until(() => Texts("第一集，简体", "Manual track") &&
                    player.Engine.Tracks("sub").Any(t => t.Secondary && t.ExternalFile == manual),
                    "Shift 拖入未按预期选中副字幕");
                Check(player.Engine.Tracks("sub").Single(t => t.Secondary).ExternalFile == manual &&
                      player.FileCount == 2 && File.Exists(manual), "副字幕使用手动文件，未变更原文件与队列");
                Click(player.NextItemButton);
                await Until(() => player.FileIndex == 1 && player.LastSample != null && Texts("第十集，简体", "Episode ten"),
                    "切集后未按语言重新选择相应字幕文件");
                var tenTracks = player.Engine!.Tracks("sub");
                Check(tenTracks.Count == 3 && tenTracks.All(t =>
                    Path.GetFileName(t.ExternalFile)?.StartsWith("星海 10.") == true),
                    "第十集只读取本集字幕，忽略预告、第一百集、其他季及上一集手动字幕");
                var labels = player.CaptionMenu(false).Items.OfType<MenuItem>().Select(m => m.Header!.ToString()!).ToArray();
                Check(new[] { "Subs", "Subtitles", "字幕" }.All(d => labels.Any(t => t.Contains($"本地 / {d} ·"))) &&
                      labels.All(t => !t.Contains(temp.FullName)), "菜单区分三个字幕目录且不展示完整路径");
                player.AddCompanionFile(tc, DragDropKeyStates.ShiftKey);
                await Until(() => Texts("第十集，简体", "第十集，繁體") &&
                    player.Engine.Tracks("sub").Any(t => t.Secondary && t.ExternalFile == tc), "现有繁体副字幕未选中");
                Check(player.Engine.Tracks("sub").Count == 3, "切换已扫描的副字幕不会重复导入");
                player.AddCompanionFile(tc);
                await Task.Delay(240);
                Check(Texts("第十集，简体", "第十集，繁體"), "不能把同一字幕同时选作主副轨");
                player.SwapCaptions();
                await Until(() => Texts("第十集，繁體", "第十集，简体"), "本地主副字幕互换失败");
                await CapturePlayer(player, "local-subtitles");
                player.DisableSubtitles();
                await Until(() => player.Engine.Get("sid") == "no", "无法关闭字幕");
                player.AddCompanionFile(manual, DragDropKeyStates.ShiftKey);
                await Task.Delay(250);
                Check(player.Engine.Tracks("sub").All(t => !t.Selected && !t.Secondary) &&
                      player.Engine.Tracks("sub").Count == 3, "未开启主字幕时 Shift 不会暗中加载副字幕");
                Click(player.PreviousItemButton);
                await Until(() => player.FileIndex == 0 && player.LastSample != null, "不能返回第一集");
                Check(player.Engine!.Tracks("sub").Count == 2 && player.Engine.Get("sid") == "no" &&
                      player.Engine.Tracks("sub").All(t => !t.Secondary), "本地切集保留用户的关闭选择");
                player.AddCompanionFile(cn);
                await Until(() => player.Engine.Get("sub-text")?.Contains("第一集，简体") == true, "拖入主字幕后无法显示");
                Check(player.Engine.Tracks("sub").Count == 2 && player.Engine.Tracks("sub").All(t => !t.Secondary),
                    "重新开启主字幕，副字幕保持关闭");
            }
            finally { await Close(player); }
        }
        finally { temp.Delete(true); }
    }
}
