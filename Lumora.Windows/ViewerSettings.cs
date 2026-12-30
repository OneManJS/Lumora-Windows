using System.IO;
using System.Text.Json;
using System.Windows;
using Lumora.Windows.Playback;
using Lumora.Windows.Server;

namespace Lumora.Windows;

internal sealed record ViewerSettings(int PosterWidth = 177, bool Rotate = true, bool AutoPlay = false,
    DecoderMode Decoder = DecoderMode.Auto, int Volume = 75, double Speed = 1, double SubScale = 1,
    PictureMode Picture = PictureMode.Automatic, AudioMode Audio = AudioMode.Automatic,
    string AudioLanguage = "auto", string SubtitleLanguage = "auto", NetworkMode Network = NetworkMode.Balanced,
    bool DirectMovie = false, bool CacheImages = true, int VideoMiB = 256,
    PrebufferMode Prebuffer = PrebufferMode.Fast, bool AutoSkipIntro = false, bool AutoSkipCredits = false,
    string SecondaryLanguage = "off", bool RememberTracks = true, int SubtitleOpacity = 100, int SubtitleHdrPeak = 203,
    double HoldRate = 2, bool LocalAutoPlay = true, Guid LocalResumeId = default, bool PreviewFrames = false,
    InputProfile? Input = null, bool LocalPreview = true, SoundMode Sound = SoundMode.Original,
    RenderProfile Render = default, SdrCurve Curve = SdrCurve.Balanced, DecoderThreads Threads = DecoderThreads.Auto)
{
    // 只由当前账号的加密文件启用，不能通过共享的 viewer.json 让其他账号默认开启。
    internal bool KeepTracks { get; init; }
    internal static readonly double[] HoldSpeeds = [1.5, 2, 2.5, 3];
    internal static readonly double[] Scales = [.75, 1, 1.25, 1.5, 2];
    internal static string DefaultPath => Path.Combine(Environment.GetFolderPath(
        Environment.SpecialFolder.LocalApplicationData), "Lumora", "viewer.json");

    public static ViewerSettings Read(string path)
    {
        try
        {
            if (File.Exists(path) && JsonSerializer.Deserialize<ViewerSettings>(File.ReadAllText(path)) is { } raw)
                return raw with
                {
                    PosterWidth = Math.Clamp(raw.PosterWidth, 145, 222), Volume = Math.Clamp(raw.Volume, 0, 100),
                    Decoder = Enum.IsDefined(raw.Decoder) ? raw.Decoder : DecoderMode.Auto,
                    Threads = Enum.IsDefined(raw.Threads) ? raw.Threads : DecoderThreads.Auto,
                    Render = raw.Render.Checked(),
                    Network = Enum.IsDefined(raw.Network) ? raw.Network : NetworkMode.Balanced,
                    Prebuffer = Enum.IsDefined(raw.Prebuffer) ? raw.Prebuffer : PrebufferMode.Fast,
                    VideoMiB = VideoCache.Sizes.Contains(raw.VideoMiB) ? raw.VideoMiB : 256,
                    Picture = Enum.IsDefined(raw.Picture) ? raw.Picture : PictureMode.Automatic,
                    Curve = Enum.IsDefined(raw.Curve) ? raw.Curve : SdrCurve.Balanced,
                    AudioLanguage = LanguagePreference.Audio.Contains(raw.AudioLanguage) ? raw.AudioLanguage : "auto",
                    SubtitleLanguage = LanguagePreference.Subtitles.Contains(raw.SubtitleLanguage) ? raw.SubtitleLanguage : "auto",
                    SecondaryLanguage = LanguagePreference.Secondary.Contains(raw.SecondaryLanguage) ? raw.SecondaryLanguage : "off",
                    SubtitleOpacity = CaptionStyle.Opacities.Contains(raw.SubtitleOpacity) ? raw.SubtitleOpacity : 100,
                    SubtitleHdrPeak = CaptionStyle.Peaks.Contains(raw.SubtitleHdrPeak) ? raw.SubtitleHdrPeak : 203,
                    Audio = Enum.IsDefined(raw.Audio) ? raw.Audio : AudioMode.Automatic,
                    Sound = Enum.IsDefined(raw.Sound) ? raw.Sound : SoundMode.Original,
                    HoldRate = HoldSpeeds.Contains(raw.HoldRate) ? raw.HoldRate : 2,
                    Input = raw.Input?.Checked(),
                    Speed = SpeedPad.Valid(raw.Speed) ? SpeedPad.Snap(raw.Speed) : 1,
                    SubScale = Scales.Contains(raw.SubScale) ? raw.SubScale : 1
                };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return new ViewerSettings();
    }

    public void Write(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(this));
            LocalBookmarks.CommitSettings(path, temp, LocalResumeId);
        }
        finally { File.Delete(temp); }
    }
}

public partial class MainWindow
{
    private ViewerSettings _viewer = new();
    private TrackMemory _tracks = new();
    private string ViewerPath => Path.Combine(Path.GetDirectoryName(_settingsPath)!, "viewer.json");
    private void LoadViewerSettings() => _viewer = ViewerSettings.Read(ViewerPath);

    private void ApplyCaching(LibraryClient client)
    {
        client.Images.Enabled = _viewer.CacheImages;
        client.Videos.CapacityMiB = _viewer.VideoMiB;
    }

    private void ShowSettings(object sender, RoutedEventArgs e)
    {
        if (Client == null) return;
        if (SubPage.Content is SettingsPane) { GoBack(sender, e); return; }
        var panel = new SettingsPane(_viewer, $"{Client.User.Name}   ·   {Identity.Describe(Client.Address)}", next =>
        {
            var reset = next.AudioLanguage != _viewer.AudioLanguage || next.SubtitleLanguage != _viewer.SubtitleLanguage ||
                next.SecondaryLanguage != _viewer.SecondaryLanguage || next.RememberTracks != _viewer.RememberTracks;
            var memory = reset ? new TrackMemory() : _tracks;
            next.Write(ViewerPath);
            SaveTrackMemory(next, memory);
            _tracks = memory;
            _viewer = next;
            ApplyCaching(Client);
            foreach (var card in CurrentCards()) UpdateMovieHint(card);
            ResizeCards();
            GoBack(this, new RoutedEventArgs());
        }, () => Logout(this, new RoutedEventArgs()), Client, _savedLogin != null, ClearMoments);
        ShowSubPage(panel, "偏好设置");
    }
}
