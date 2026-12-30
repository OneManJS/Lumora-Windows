using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Lumora.Windows;
using Lumora.Windows.Playback;

internal static partial class Program
{
    private static async Task RenderChecksAsync(string folder)
    {
        FlowChecks();
        PaceChecks();
        Check(MpvEngine.DecoderOption(DecoderMode.Auto) == "d3d11va,d3d11va-copy,nvdec-copy" &&
            MpvEngine.DecoderOption(DecoderMode.CopyBack) == "d3d11va-copy,dxva2-copy,nvdec-copy" &&
            MpvEngine.DecoderOption(DecoderMode.Software) == "no", "硬件优先保留直解，兼容档仅回拷，两者均不重复探测 Vulkan");
        Check(SignalOverview.Depth("p412") == "12 bit" && SignalOverview.Chroma("nv24") == "4:4:4" &&
            SignalOverview.DecodePath("nvdec-copy", DecoderMode.Auto, false).Contains("NVDEC") &&
            SignalOverview.DecodePath("dxva2-copy", DecoderMode.CopyBack, false).Contains("DXVA2"),
            "播放信息区分 NVDEC 和 DXVA2 并识别高色深 4:4:4 表面");
        Check(SignalOverview.Depth("p010") == "10 bit" && SignalOverview.Depth("yuv444p10") == "10 bit" &&
            SignalOverview.Depth("nv12") == "8 bit" && SignalOverview.Depth("yuv422p12") == "12 bit" &&
            SignalOverview.Depth("d3d11") == null, "按实际像素格式判断位深，不推测未知的显卡表面");
        Check(SignalOverview.DecodePath("no", DecoderMode.Auto, false).Contains("软解") &&
            SignalOverview.DecodePath("d3d11va-copy", DecoderMode.CopyBack, false).Contains("回拷") &&
            SignalOverview.DecodePath(null, DecoderMode.Auto, false).Contains("等待"), "区分偏好、实际回拷和软件回退");
        var file = Path.Combine(folder, "回看练习.mp4");
        var settings = await ReadRenderSettingsAsync();
        var player = new PlayerView(new LocalSelection([file, file])) { Silent = true };
        player.ApplySettings(settings);
        var host = player.Standalone();
        Show(host);
        try
        {
            await Ready(player);
            Click(player.PlayButton);
            await Until(() => player.LastSample is { Paused: true }, "画质测试无法暂停");
            player.Seek(16);
            await Until(() => player.LastSample?.Position is > 15.9 and < 16.1, "无法定位测试画面");
            var engine = player.Engine!;
            var video = engine.Video;
            int request = Math.Min(Environment.ProcessorCount, 4);
            Check(engine.RequestedThreads == request && engine.Number("vd-lavc-threads", -1) == request,
                $"首项读取省内存偏好，内核返回软解线程参数 {engine.Get("vd-lavc-threads")}");
            Check(engine.Get("scale") == "ewa_lanczossharp" && engine.Get("cscale") == "ewa_lanczos" &&
                engine.Get("deinterlace") == "no" && engine.Get("deband") == "yes" && engine.Get("d3d11-flip") == "no",
                "启动即应用兼容呈现、精细缩放、去色带和去隔行偏好");
            Click(player.InfoButton);
            await Until(() => player.SignalSummary?.IsVisible == true && player.SignalSummary.Fps.Text != "—",
                "解码信息没有数据");
            var summary = player.SignalSummary!;
            TextBlock ThreadLabel() => Reading(player, "软解线程");
            Check(ThreadLabel().Text == (engine.Get("hwdec-current") == "no" ? $"请求 {request} 个" : "硬解中 · 未启用"),
                "播放信息按实际解码路径注明线程请求是否启用");
            Check(summary.Codec.Text.Contains("H.264") && summary.Codec.Text.Contains("8 bit") &&
                summary.RenderDrops.Text == engine.Get("frame-drop-count") &&
                summary.DecodeDrops.Text == engine.Get("decoder-frame-drop-count"), "解码概览显示实际编码、色深和掉帧");
            await Task.Delay(920);
            await CapturePlayer(player, "signal-overview");
            host.Width = host.MinWidth;
            host.Height = host.MinHeight;
            await Task.Delay(240);
            await CapturePlayer(player, "signal-small");
            Check(summary.Adjust.ActualWidth > 60 && summary.TranslatePoint(new Point(0, summary.ActualHeight),
                player.StatsPanel).Y <= player.StatsPanel.ViewportHeight, "最小窗口可直接查看状态并调整解码");
            Click(summary.Adjust);
            await Until(() => player.OptionsPanel.IsVisible && player.OptionScroll.VerticalOffset > 0, "未滚动到解码设置");
            var heading = player.OptionRows.Children.OfType<TextBlock>().Single(t => t.Text == "视频解码");
            double HeadingY() => heading.TranslatePoint(new Point(), player.OptionScroll).Y;
            Check(HeadingY() is >= 0 and <= 12, "小窗中调整解码直接定位到解码组首行");
            var card = player.OptionRows.Children.OfType<DecoderCard>().Single();
            var controls = player.OptionRows.Children.OfType<Panel>().Single(row =>
                row.Children.OfType<Button>().Any(b => Equals(b.Tag, "硬件优先")));
            Check(card.Route.Text == summary.PathName.Text && card.Format.Text == summary.Codec.Text &&
                card.SizeLabel.Text == summary.Definition.Text && card.MoreInfo.ActualWidth >= 56 &&
                controls.TranslatePoint(new Point(0, controls.ActualHeight), player.OptionScroll).Y <=
                    player.OptionScroll.ViewportHeight, "最小窗口同时看到实际路径、色深、解码选项和播放信息入口");
            await CapturePlayer(player, "decoder-small");
            host.Width = 1180;
            host.Height = 760;
            await Task.Delay(180);
            Check(HeadingY() is >= 0 and <= 12, "放大窗口后保留解码组标题");
            await CapturePlayer(player, "decoder-settings");
            player.ChangeDecoder(DecoderMode.Software);
            await Until(() => card.Route.Text == "软件解码" && engine.Get("hwdec-current") == "no",
                "切换到软件解码后卡片没有更新");
            Check(card.Advice.Text.Contains("Ctrl+H") && player.LastSample is { Paused: true, Position: > 15.9 and < 16.1 },
                "手选软解时给出恢复操作，暂停和进度不变");
            Click(card.MoreInfo);
            await Until(() => player.StatsPanel.IsVisible && player.SignalSummary?.PathName.Text == "软件解码",
                "未能从解码卡片核对实际解码路径");
            Check(ThreadLabel().Text == $"请求 {request} 个" && engine.Number("vd-lavc-threads", -1) == request,
                "手动切换到软解后沿用请求，不把参数当成实际线程数");
            Click(SignalLink(player, "视频"));
            await Until(() => IsReadingVisible(player, "软解线程"), "未能从概览跳转到视频解码");
            await CapturePlayer(player, "thread-stats");
            player.StatsPanel.ScrollToTop();
            Click(player.SignalSummary!.Adjust);
            await Until(() => player.OptionsPanel.IsVisible && player.OptionScroll.VerticalOffset > 0, "未重新打开解码选项");
            Click(card.MoreInfo);
            Check(player.OptionsPanel.IsVisible, "已卸载的解码卡片无法控制新面板");
            card = player.OptionRows.Children.OfType<DecoderCard>().Single();
            player.ChangeDecoder(DecoderMode.Auto);
            await Until(() => engine.Get("hwdec") == MpvEngine.DecoderOption(DecoderMode.Auto) &&
                engine.Get("hwdec-current") is { } hw && card.Route.Text == SignalOverview.DecodePath(hw, DecoderMode.Auto, false),
                "回到硬件优先后没有显示内核实际采用的路径");
            Button Action(string name) => player.OptionRows.Children.OfType<Panel>().SelectMany(p => p.Children.OfType<Button>())
                .Single(b => Equals(b.Tag, name));
            Click(Action("自动识别"));
            Click(Action("保留色阶"));
            Click(Action("流畅优先"));
            await Until(() => engine.Get("scale") == "bilinear" && engine.Get("correct-downscaling") == "no" &&
                engine.Get("deinterlace") == "auto" && engine.Get("deband") == "no", "流畅优先或关闭处理失败");
            var oldAction = Action("软件解码");
            Click(player.More);
            Click(oldAction);
            Check(player.Decoder == DecoderMode.Auto, "收起的解码按钮不能改变当前设置");
            async Task<byte[]> Pixels(string shot)
            {
                await Task.Delay(1050);
                await CapturePlayer(player, shot);
                using var input = File.OpenRead(Path.Combine(_output, $"{shot}-video.png"));
                var frame = new PngBitmapDecoder(input, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
                var pixels = new FormatConvertedBitmap(frame, PixelFormats.Bgr24, null, 0);
                var data = new byte[pixels.PixelWidth * pixels.PixelHeight * 3];
                pixels.CopyPixels(data, pixels.PixelWidth * 3, 0);
                return data;
            }
            var fast = await Pixels("quality-fast");
            player.ApplyRender(player.Render with { Scale = ScaleMode.Detail });
            await Until(() => engine.Get("scale") == "ewa_lanczossharp" && engine.Get("dscale") == "mitchell",
                "精细画质未进入图像处理流程");
            var detail = await Pixels("quality-detail");
            Check(detail.Length == fast.Length && detail.Where((b, i) => b != fast[i]).Take(1001).Count() == 1001,
                "同一暂停画面仅切换缩放算法，按实际渲染像素确认画质档生效");
            player.ApplyRender(player.Render with { Scale = ScaleMode.Normal });
            await Until(() => engine.Get("scale") == "lanczos" && engine.Get("dscale") == "hermite" &&
                string.IsNullOrEmpty(engine.Get("cscale")) && engine.Get("sigmoid-upscaling") == "no", "未复原标准画质");
            Check(player.Render.Scale == ScaleMode.Normal && player.Engine == engine &&
                player.LastSample is { Paused: true, Position: > 15.9 and < 16.1 }, "调整画质不更换内核、不改变播放位置");
            player.ChangeDecoder(DecoderMode.Software);
            await Until(() => engine.Get("hwdec") == "no" && engine.Get("hwdec-current") == "no", "软件解码未应用");
            player.ChangeDecoder(DecoderMode.CopyBack);
            Check(!player.DecoderKey(Key.H, ModifierKeys.None) && !player.DecoderKey(Key.H, ModifierKeys.Control | ModifierKeys.Shift)
                && player.DecoderKey(Key.H, ModifierKeys.Control) && player.Decoder == DecoderMode.Software &&
                player.DecoderKey(Key.H, ModifierKeys.Control) && player.Decoder == DecoderMode.CopyBack,
                "连续 Ctrl+H 恢复刚选择的回拷路径，其他组合键不受影响");
            string compatible = MpvEngine.DecoderOption(DecoderMode.CopyBack);
            await Until(() => engine.Get("hwdec") == compatible && engine.Get("vo-configured") == "yes",
                "兼容硬解未应用");
            await Task.Delay(280);
            Check(engine.Get("hwdec") == compatible && player.Decoder == DecoderMode.CopyBack,
                "旧回执未覆盖最后一次解码选择");
            player.ApplyRender(player.Render with { Scale = ScaleMode.Detail, Deband = true });
            Click(player.NextItemButton);
            await Until(() => player.FileIndex == 1 && player.LastSample?.Paused == true, "换片后未保留暂停");
            Check(player.Engine is { } next && next.Video == video && next.Get("scale") == "ewa_lanczossharp" &&
                next.Get("deband") == "yes" && next.Get("hwdec") == compatible &&
                next.Number("vd-lavc-threads", -1) == request, "换片保留解码、软解线程与画质设置，仍复用输出");
        }
        finally { await Close(player); }
        var safe = new PlayerView(file) { Silent = true };
        safe.ApplySettings(settings with { Picture = PictureMode.Hdr, Render = settings.Render with { Backend = DisplayBackend.Warp } });
        Show(safe);
        try
        {
            await Ready(safe);
            var engine = safe.Engine!;
            Check(safe.DecoderKey(Key.H, ModifierKeys.Control), "软件呈现接收解码按键并提示当前限制");
            safe.SetPicture(PictureMode.Hdr);
            Check(engine.Get("d3d11-warp") == "yes" && engine.Get("hwdec-current") == "no" &&
                safe.Decoder == DecoderMode.Software && safe.Output.Picture == PictureMode.Sdr &&
                engine.Get("scale") == "bilinear" && engine.Get("deband") == "no", "WARP 模式防止误切硬解、HDR 和高负载滤镜");
            await SaveDecodedPixelsAsync(safe, "warp-pixels");
            Click(safe.InfoButton);
            await Until(() => safe.SignalSummary?.PathName.Text.Contains("WARP") == true, "未说明当前使用 WARP");
            await CapturePlayer(safe, "warp-output");
            Click(safe.SignalSummary!.Adjust);
            await Until(() => safe.OptionsPanel.IsVisible && safe.OptionScroll.VerticalOffset > 0, "WARP 呈现未打开解码选项");
            var card = safe.OptionRows.Children.OfType<DecoderCard>().Single();
            Check(card.Route.Text.Contains("WARP") && card.Advice.Text.Contains("偏好设置") &&
                !safe.OptionRows.Children.OfType<Panel>().SelectMany(x => x.Children.OfType<Button>())
                    .Any(x => Equals(x.Tag, "硬件优先")), "兼容软件呈现不提供无法生效的硬解选项");
            Check(engine.Get("video-params/pixelformat") != null, "Windows 软件呈现可解码并输出有效画面");
        }
        finally { await Close(safe); }
        await CheckLiveFlowAsync(file);
        await CheckFlowAdviceAsync(file);
    }

    private static async Task<ViewerSettings> ReadRenderSettingsAsync()
    {
        var temp = Directory.CreateTempSubdirectory("lumora-render-");
        try
        {
            var file = Path.Combine(temp.FullName, "viewer.json");
            File.WriteAllText(file, """{"Threads":867,"Volume":31}""");
            Check(ViewerSettings.Read(file) is { Threads: DecoderThreads.Auto, Volume: 31 } &&
                DecoderThreadPolicy.Request((DecoderThreads)(-1), 32) == 0 &&
                DecoderThreadPolicy.Request(DecoderThreads.Auto, 32) == 0 &&
                DecoderThreadPolicy.Request(DecoderThreads.Moderate, 32) == 8 &&
                DecoderThreadPolicy.Request(DecoderThreads.LowMemory, 32) == 4 &&
                DecoderThreadPolicy.Request(DecoderThreads.Moderate, 2) == 2 &&
                DecoderThreadPolicy.Request(DecoderThreads.LowMemory, 1) == 1,
                "未知线程档回到自动，手动档不会超过可用处理器数");
            File.WriteAllText(file, """{"Volume":45,"Render":{"Scale":99,"Fields":-1,"Backend":8}}""");
            var settings = ViewerSettings.Read(file);
            Check(settings is { Volume: 45, Threads: DecoderThreads.Auto,
                Render: { Scale: ScaleMode.Normal, Fields: FieldMode.Auto, Backend: DisplayBackend.Automatic } },
                "未知画质值回到兼容默认值，保留原先音量");
            var main = new MainWindow(Path.Combine(temp.FullName, "windows.json"));
            Show(main);
            try
            {
                Click(main.Welcome.LocalSettings);
                var page = (SettingsPane)main.GuestPanel.Content;
                Click(page.Picture);
                await Until(() => page.BackendChoice.IsVisible, "未显示呈现偏好");
                void Choose(Button action, string value)
                {
                    Click(action);
                    ClickEntry(action.ContextMenu, value);
                    action.ContextMenu.IsOpen = false;
                }
                Choose(page.ThreadChoice, DecoderThreadPolicy.Name(DecoderThreads.LowMemory));
                main.UpdateLayout();
                Capture(main, "thread-choice");
                var size = (main.Width, main.Height);
                main.Width = main.MinWidth;
                main.Height = main.MinHeight;
                await Task.Delay(120);
                var scroll = page.Children.OfType<ScrollViewer>().Single();
                var edge = page.ThreadChoice.TranslatePoint(new Point(page.ThreadChoice.ActualWidth,
                    page.ThreadChoice.ActualHeight), scroll);
                Check(edge.X <= scroll.ViewportWidth && edge.Y <= scroll.ViewportHeight && edge.Y > 0,
                    "最小设置窗口首屏即可修改软解线程");
                Capture(main, "thread-small");
                (main.Width, main.Height) = size;
                Choose(page.FieldChoice, "关闭");
                Choose(page.QualityChoice, "精细画质");
                page.Deband.IsChecked = true;
                Choose(page.BackendChoice, "软件呈现");
                Check(!page.QualityChoice.IsEnabled && !page.Deband.IsEnabled && page.Deband.IsChecked == true &&
                    page.ThreadChoice.IsEnabled,
                    "选择软件呈现后停用冲突设置，保留原值");
                Choose(page.BackendChoice, "兼容呈现");
                scroll.ScrollToBottom();
                await Until(() => scroll.VerticalOffset > 0 && scroll.VerticalOffset == scroll.ScrollableHeight,
                    "未滚动到显示兼容性设置");
                Capture(main, "render-defaults");
                Click(page.Save);
            }
            finally { main.Close(); }
            var saved = ViewerSettings.Read(file);
            Check(saved.Render == new RenderProfile(ScaleMode.Detail, FieldMode.Off, true, DisplayBackend.Compatible) &&
                saved.Volume == 45 && saved.Threads == DecoderThreads.LowMemory, "下次启动读取保存后的画质、软解线程和呈现方式");
            return saved;
        }
        finally { temp.Delete(true); }
    }
}
