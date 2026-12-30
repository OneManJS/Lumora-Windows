using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Lumora.Windows.Playback;
using Lumora.Windows.Server;

namespace Lumora.Windows;

internal sealed partial class SettingsPane : DockPanel
{
    private readonly StackPanel _body = new();
    private readonly StackPanel _tabs = new() { Orientation = Orientation.Horizontal };
    private readonly ScrollViewer _scroll = new();
    private readonly Border _captionSample = new() { CornerRadius = new CornerRadius(15), Margin = new Thickness(0, 6, 11, 0) };
    private StackPanel? _trackRows;
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 12, 0) };
    private readonly Dictionary<Button, StackPanel> _sections = [];
    private readonly ViewerSettings _initial;
    private ViewerSettings _edit;
    internal readonly Button General = new(), Picture = new(), Tracks = new(), Account = new();
    internal Button EffectChoice { get; private set; } = null!;
    internal Button BackendChoice { get; private set; } = null!;
    internal Button ThreadChoice { get; private set; } = null!;
    internal Button QualityChoice { get; private set; } = null!;
    internal Button DisplayChoice { get; private set; } = null!;
    internal Button CurveChoice { get; private set; } = null!;
    internal Button FieldChoice { get; private set; } = null!;
    internal CheckBox Deband { get; } = new();
    internal Button SpeedChoice { get; private set; } = null!;
    internal readonly Button Save = new() { Content = "保存设置", MinWidth = 116, Height = 40 };
    internal readonly CheckBox Rotate = new(), Continuous = new(), DirectMovie = new();
    internal readonly CheckBox SkipIntro = new(), SkipCredits = new(), PreviewFrames = new();
    private enum Retention { Off, Session, Saved }
    internal Button? TrackRetention { get; private set; }
    internal readonly Slider Volume = new()
    {
        Minimum = 0, Maximum = 100, TickFrequency = 1, IsSnapToTickEnabled = true,
        IsMoveToPointEnabled = true, Width = 130
    };

    internal SettingsPane(ViewerSettings initial, string? account, Action<ViewerSettings> save, Action? logout,
        LibraryClient? client = null, bool savedLogin = false, Action<bool>? clearMarks = null)
    {
        _initial = _edit = initial;
        Margin = new Thickness(32, 67, 24, 20);
        MaxWidth = 944;
        var top = SearchHeader();
        SetDock(top, Dock.Top);
        Children.Add(top);
        _scroll.Style = (Style)FindResource("FilmScroll");
        _scroll.Content = _body;
        var footer = new DockPanel { Margin = new Thickness(0, 14, 11, 0) };
        Save.Style = (Style)FindResource("Primary");
        Save.Click += (_, _) =>
        {
            try
            {
                if (_discardFileMarks) clearMarks?.Invoke(true);
                if (_discardLibraryMarks) clearMarks?.Invoke(false);
            }
            catch (Exception ex) when (MomentBook.StorageError(ex))
            {
                _status.Foreground = Brushes.LightPink;
                _status.Text = "未能清空全部书签，请检查目录权限和当前登录。";
                return;
            }
            try { save(ReadForm()); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _status.Foreground = Brushes.LightPink;
                _status.Text = "无法写入偏好设置，请检查本机用户目录权限。";
            }
        };
        SetDock(Save, Dock.Right);
        footer.Children.Add(Save);
        _status.VerticalAlignment = VerticalAlignment.Center;
        footer.Children.Add(_status);
        SetDock(footer, Dock.Bottom);
        Children.Add(footer);
        SetDock(_captionSample, Dock.Bottom);
        Children.Add(_captionSample);
        Children.Add(_scroll);
        GeneralPage(account != null);
        OutputPage();
        TrackPage(account != null, savedLogin);
        InputPage();
        if (client != null) CachePage(client);
        if (account != null && logout != null) AccountPage(client, account, logout);
        foreach (var toggle in new[] { Rotate, Continuous, DirectMovie, DiskImages, SkipIntro, SkipCredits,
                     ContinuousFiles, LocalResume, LocalPreview, PreviewFrames, MediaKeys, TaskbarControls, HideWindowBars, Deband })
        {
            toggle.Checked += (_, _) => MarkEdited();
            toggle.Unchecked += (_, _) => MarkEdited();
        }
        Volume.ValueChanged += (_, _) => MarkEdited();
        SwitchPage(General);
    }

    private ViewerSettings ReadForm() => _edit with
    {
        Rotate = Rotate.IsChecked == true, AutoPlay = Continuous.IsChecked == true,
        AutoSkipIntro = SkipIntro.IsChecked == true, AutoSkipCredits = SkipCredits.IsChecked == true,
        DirectMovie = DirectMovie.IsChecked == true, Volume = (int)Volume.Value,
        LocalAutoPlay = ContinuousFiles.IsChecked == true, LocalResumeId = LocalPolicy,
        LocalPreview = LocalPreview.IsChecked == true, PreviewFrames = PreviewFrames.IsChecked == true,
        Render = _edit.Render with { Deband = Deband.IsChecked == true }
    };

    private void MarkEdited()
    {
        _status.Foreground = Ink("Accent");
        _status.Text = (_discardFileMarks, _discardLibraryMarks) switch
        {
            (true, true) => "保存后清空本地文件和媒体库的所有书签",
            (true, false) => "保存后清空本地文件的所有书签",
            (false, true) => "保存后清空当前媒体库的所有书签",
            _ => ReadForm() == _initial ? "" : "有更改尚未保存"
        };
    }

    private void AccountPage(LibraryClient? client, string account, Action logout)
    {
        var page = AddPage(Account, "账号", "当前账号", "登录凭据仅供这台电脑上的当前 Windows 用户使用。");
        var profile = new DockPanel { Margin = new Thickness(1, 22, 1, 22) };
        var name = client?.User?.Name ?? account;
        var avatar = new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(name) ? "我" : System.Globalization.StringInfo.GetNextTextElement(name).ToUpperInvariant(),
            FontWeight = FontWeights.SemiBold, FontSize = 22, Foreground = Ink("OnAccent"),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        };
        profile.Children.Add(new Border
        {
            Child = avatar, Width = 58, Height = 58, CornerRadius = new CornerRadius(29),
            Background = Ink("ActionFill"), Margin = new Thickness(0, 0, 16, 0)
        });
        var exit = new Button
        {
            Content = "退出登录", Foreground = Brushes.LightPink, Background = Ink("Raised"),
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(15, 0, 0, 0)
        };
        exit.Click += (_, _) => logout();
        SetDock(exit, Dock.Right);
        profile.Children.Add(exit);
        var identity = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        identity.Children.Add(new TextBlock
        {
            Text = name, FontSize = 19, FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = account
        });
        if (client != null) identity.Children.Add(Caption(DesktopIdentity.Current.Describe(client.Address)));
        profile.Children.Add(identity);
        Group(page).Children.Add(profile);
        var update = new Button { Content = $"检查更新  ·  {LibraryClient.ClientVersion}", HorizontalAlignment = HorizontalAlignment.Left };
        update.Click += (sender, args) =>
        {
            if (Window.GetWindow(this) is MainWindow owner) owner.StartUpgrade(sender, args);
        };
        Group(page).Children.Add(update);
        RegisterSetting(Account, update, Account, "检查更新", "从当前站点获取 Windows 最新版本。", "\uE895");
        RegisterSetting(Account, profile, Account, "退出登录", "查看当前账号和服务器，管理本机登录。", "\uE77B");
        Tip(page, "退出后会移除本机保存的登录凭据、选轨记录及此账号的图片和视频缓存。通用播放偏好会保留。");
    }

    private void GeneralPage(bool signedIn)
    {
        var page = AddPage(General, "常规", signedIn ? "浏览与播放" : "本地播放",
            signedIn ? "调整媒体库的浏览方式和影片打开时的默认设置。" : "保存后对新打开的本地视频生效。");
        DirectMovie.Style = Continuous.Style = Rotate.Style = (Style)FindResource("Switch");
        DirectMovie.IsChecked = _edit.DirectMovie;
        Rotate.IsChecked = _edit.Rotate;
        Continuous.IsChecked = _edit.AutoPlay;
        SkipIntro.Style = SkipCredits.Style = (Style)FindResource("Switch");
        SkipIntro.IsChecked = _edit.AutoSkipIntro;
        SkipCredits.IsChecked = _edit.AutoSkipCredits;
        if (signedIn)
        {
            var browsing = Group(page);
            Choice(browsing, "海报大小", "仅影响海报视图", [148, 177, 215],
                n => n < 160 ? "紧凑" : n > 195 ? "大图" : "标准", _edit.PosterWidth,
                n => _edit = _edit with { PosterWidth = n }, "\uE80A");
            Row(browsing, "轮换首页推荐", "鼠标停留在推荐区时暂停轮换", Rotate, "\uE7B5");
            Row(browsing, "单击电影直接播放", "单击海报或列表行播放，右键或按 I 查看详情", DirectMovie, "\uE768");
        }
        var playback = Group(page);
        if (signedIn)
        {
            Row(playback, "连续播放本季", "本集正常结束后自动播放下一集", Continuous, "\uE893");
            Row(playback, "自动跳过片头", "按服务器标记倒计时 3 秒，可点保留。一起看时改为手动", SkipIntro, "\uE893");
            Row(playback, "自动跳过片尾", "只跳到标记结束处，保留后续彩蛋。拖回重看时不再自动跳过", SkipCredits, "\uE8B5");
        }
        var sound = new StackPanel { Orientation = Orientation.Horizontal };
        var number = new TextBlock
        {
            TextAlignment = TextAlignment.Right, Width = 50, VerticalAlignment = VerticalAlignment.Center
        };
        Volume.Foreground = Ink("Accent");
        AutomationProperties.SetName(Volume, "起始音量");
        Volume.Value = _edit.Volume;
        number.Text = $"{_edit.Volume}%";
        Volume.ValueChanged += (_, _) => number.Text = $"{Volume.Value:0}%";
        sound.Children.Add(Volume);
        sound.Children.Add(number);
        Row(playback, "起始音量", "音频直通时由功放控制音量", sound, "\uE767", focus: Volume);
        SpeedChoice = Choice(playback, "默认倍速", "0.5 至 3 倍，可微调 0.05 倍。播放中的调整只影响本次观看", SpeedPad.Presets,
            v => $"{v:0.0#}×", _edit.Speed, v => _edit = _edit with { Speed = v }, "\uE916",
            (menu, value, apply) => SpeedPad.Install(menu, "默认倍速", value, apply));
        Choice(playback, "长按加速", "按住 L 或长按倍速按钮，松开恢复。一起看和直通时停用", ViewerSettings.HoldSpeeds,
            v => $"{v:0.0#}×", _edit.HoldRate, v => _edit = _edit with { HoldRate = v }, "\uE893");
        LocalOptions(page);
        MomentOptions(page, signedIn);
    }

    private void OutputPage()
    {
        var page = AddPage(Picture, "解码与输出", "画面与声音", "下次播放时生效。播放中右键可调整当前影片的输出。");
        var group = Group(page);
        var decode = Choice(group, "视频解码", "优先使用 D3D11 或 NVDEC。旧显卡可试兼容硬解，画面异常可切换软解。", Enum.GetValues<DecoderMode>(),
            d => d switch { DecoderMode.Auto => "硬件优先", DecoderMode.CopyBack => "兼容硬解", _ => "软件解码" },
            _edit.Decoder, d => _edit = _edit with { Decoder = d }, "\uE950");
        ThreadChoice = Choice(group, "软解线程", "仅在软件解码时生效。减少线程可节省内存，高分辨率或倍速播放可能变慢。",
            Enum.GetValues<DecoderThreads>(), DecoderThreadPolicy.Name, _edit.Threads,
            value => _edit = _edit with { Threads = value }, "\uE9D9");
        ThreadChoice.ToolTip = $"手动档请求的线程数不会超过本机可用的 {Environment.ProcessorCount} 个逻辑处理器。";
        DisplayChoice = Choice(group, "画面输出", "普通屏幕可选 SDR 色调映射。使用 HDR 时，请先在 Windows 开启 HDR。",
            Enum.GetValues<PictureMode>(), OutputProfile.Name, _edit.Picture,
            mode =>
            {
                _edit = _edit with { Picture = mode };
                UpdateCurveState();
            }, "\uE7F4");
        CurveChoice = Choice(group, "HDR 转 SDR", "选择 SDR 屏幕后生效。高光细节保留亮部层次，明亮中调可提亮偏暗的画面。",
            Enum.GetValues<SdrCurve>(), OutputProfile.Name, _edit.Curve,
            curve => _edit = _edit with { Curve = curve }, "\uE706");
        Choice(group, "音频输出", "直通会独占设备，请先调低功放音量。变速播放和一起看使用 PCM。",
            Enum.GetValues<AudioMode>(), OutputProfile.Name, _edit.Audio,
            mode => _edit = _edit with { Audio = mode }, "\uE995");
        EffectChoice = Choice(group, "声音效果", "对白清晰突出人声频段，夜间模式缩小强弱音差。功放直通时停用。",
            Enum.GetValues<SoundMode>(), SoundEffects.Name, _edit.Sound,
            mode => _edit = _edit with { Sound = mode }, "\uE767");
        PreviewFrames.Style = (Style)FindResource("Switch");
        PreviewFrames.IsChecked = _edit.PreviewFrames;
        Row(group, "回看预览", "进度条显示已播画面，最多 64 张，仅保存在内存中。低性能设备建议关闭", PreviewFrames, "\uE7C5");
        Tip(page, "光纤直通支持 AC-3 和 DTS，HDMI 还支持 E-AC-3、TrueHD 和 DTS-HD。实际输出取决于设备、驱动和片源，按 I 查看当前信号。");
        RenderSettings(page, decode);
    }

    private void UpdateCurveState() =>
        CurveChoice.IsEnabled = _edit.Picture == PictureMode.Sdr && !_edit.Render.SoftwareDisplay;

    private void RenderSettings(StackPanel page, Button decode)
    {
        page.Children.Add(new TextBlock
        {
            Text = "画质与显示兼容性", FontWeight = FontWeights.SemiBold, FontSize = 19,
            Margin = new Thickness(2, 20, 0, 12)
        });
        var group = Group(page);
        QualityChoice = Choice(group, "缩放画质", "精细画质加强放大和色彩插值，低功耗设备可选流畅优先。",
            Enum.GetValues<ScaleMode>(), RenderProfile.Name, _edit.Render.Scale,
            value => _edit = _edit with { Render = _edit.Render with { Scale = value } }, "\uE91B");
        Deband.Style = (Style)FindResource("Switch");
        Deband.IsChecked = _edit.Render.Deband;
        Row(group, "去色带", "让天空和暗部的渐变更平滑，可能减少部分纹理。", Deband, "\uE790");
        FieldChoice = Choice(group, "去隔行", "电视录像出现梳齿时可尝试开启，逐行视频建议自动识别。",
            Enum.GetValues<FieldMode>(), RenderProfile.Name, _edit.Render.Fields,
            value => _edit = _edit with { Render = _edit.Render with { Fields = value } }, "\uE7F4");
        void Change(DisplayBackend value)
        {
            _edit = _edit with { Render = _edit.Render with { Backend = value } };
            decode.IsEnabled = DisplayChoice.IsEnabled = QualityChoice.IsEnabled = Deband.IsEnabled = !_edit.Render.SoftwareDisplay;
            UpdateCurveState();
        }
        BackendChoice = Choice(group, "Windows 呈现", "旧显卡闪屏可试兼容呈现。WARP 仅供排障，会临时使用软件解码、SDR 和流畅画质。",
            Enum.GetValues<DisplayBackend>(), RenderProfile.Name, _edit.Render.Backend, Change, "\uE7F8");
        Change(_edit.Render.Backend);
    }

    private void TrackPage(bool signedIn, bool savedLogin)
    {
        var page = AddPage(Tracks, "音轨与字幕", "播放语言", "影片详情中手动选择的音轨和字幕优先。");
        var group = _trackRows = Group(page);
        if (signedIn)
        {
            var hint = savedLogin ? "最近 64 部作品。重启后保留的记录由 Windows 加密，退出账号或修改首选语言后清除"
                : "最近 64 部作品。登录时勾选“在此电脑上保持登录”后可选择重启后保留";
            Retention[] modes = savedLogin ? [Retention.Off, Retention.Session, Retention.Saved] : [Retention.Off, Retention.Session];
            var selected = !_edit.RememberTracks ? Retention.Off :
                savedLogin && _edit.KeepTracks ? Retention.Saved : Retention.Session;
            TrackRetention = Choice(group, "记住手动选轨", hint, modes,
                mode => mode switch { Retention.Off => "关闭", Retention.Saved => "重启后保留", _ => "本次登录" }, selected,
                mode => _edit = _edit with { RememberTracks = mode != Retention.Off, KeepTracks = mode == Retention.Saved },
                "\uE74E");
        }
        Choice(group, "首选音轨", "没有匹配的语言时使用可用音轨", LanguagePreference.Audio,
            LanguagePreference.Name, _edit.AudioLanguage, value => _edit = _edit with { AudioLanguage = value }, "\uE720");
        Choice(group, "首选字幕", "匹配内嵌、同名和服务器外挂字幕", LanguagePreference.Subtitles,
            LanguagePreference.Name, _edit.SubtitleLanguage, value => _edit = _edit with { SubtitleLanguage = value }, "\uE7F0");
        Choice(group, "副字幕", "在画面上方显示第二条字幕，主字幕开启且有匹配轨道时生效", LanguagePreference.Secondary,
            LanguagePreference.Name, _edit.SecondaryLanguage, value => _edit = _edit with { SecondaryLanguage = value }, "\uE8D2");
        var preview = new TextBlock
        {
            Text = "夕阳落在远山之间。", FontSize = 21 * _edit.SubScale, FontWeight = FontWeights.SemiBold,
            TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 10, 0, 0), Opacity = _edit.SubtitleOpacity / 100d
        };
        Choice(group, "字幕大小", "适用于可缩放的文字字幕", ViewerSettings.Scales,
            v => $"{v:0%}", _edit.SubScale, v =>
            {
                preview.FontSize = 21 * v;
                _edit = _edit with { SubScale = v };
            }, "\uE8D2");
        Choice(group, "文字不透明度", "同时调整普通文字和描边", CaptionStyle.Opacities,
            v => $"{v}%", _edit.SubtitleOpacity, v =>
            {
                preview.Opacity = v / 100d;
                _edit = _edit with { SubtitleOpacity = v };
            }, "\uE790");
        Choice(group, "HDR 字幕亮度", "gpu-next 输出 HDR 时，调节文字字幕和屏幕提示的亮度", CaptionStyle.Peaks,
            CaptionStyle.PeakName, _edit.SubtitleHdrPeak, v => _edit = _edit with { SubtitleHdrPeak = v }, "\uE706");
        var sample = new StackPanel();
        sample.Children.Add(new TextBlock { Text = "字幕大小和不透明度示例", Opacity = .8, FontSize = 12 });
        sample.Children.Add(preview);
        // 将示例放在滚动区外，窄窗下滚动到任意选项时都能看到调整结果。
        _captionSample.Background = new ImageBrush((ImageSource)FindResource("Twilight")) { Stretch = Stretch.UniformToFill };
        _captionSample.Child = new Border
        {
            Background = new LinearGradientBrush(Color.FromArgb(78, 13, 15, 22), Color.FromArgb(220, 13, 15, 22), 90),
            Padding = new Thickness(20, 12, 20, 16), CornerRadius = _captionSample.CornerRadius, Child = sample
        };
    }
}
