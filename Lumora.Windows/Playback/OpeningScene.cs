using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Lumora.Windows.Server;

namespace Lumora.Windows.Playback;

/// <summary>开播与重试共用相同的画面框架。只显示本次播放已有的图片，不另外请求媒体库。</summary>
internal sealed class OpeningScene : HeaderedContentControl
{
    public static readonly DependencyProperty PosterProperty = DependencyProperty.Register(nameof(Poster),
        typeof(bool), typeof(OpeningScene));
    public static readonly DependencyProperty ArtworkProperty = DependencyProperty.Register(nameof(Artwork),
        typeof(ImageSource), typeof(OpeningScene), new PropertyMetadata(null, (element, args) =>
            element.SetValue(PosterProperty, CinemaBackdrop.Portrait((ImageSource?)args.NewValue))));
    public static readonly DependencyProperty ProblemProperty = DependencyProperty.Register(nameof(Problem),
        typeof(bool), typeof(OpeningScene));
    public static readonly DependencyProperty NarrowProperty = DependencyProperty.Register(nameof(Narrow),
        typeof(bool), typeof(OpeningScene));
    public static readonly DependencyProperty CompactProperty = DependencyProperty.Register(nameof(Compact),
        typeof(bool), typeof(OpeningScene));
    public ImageSource? Artwork { get => (ImageSource?)GetValue(ArtworkProperty); set => SetValue(ArtworkProperty, value); }
    public bool Poster => (bool)GetValue(PosterProperty);
    public bool Problem { get => (bool)GetValue(ProblemProperty); set => SetValue(ProblemProperty, value); }
    public bool Narrow => (bool)GetValue(NarrowProperty);
    public bool Compact => (bool)GetValue(CompactProperty);

    protected override void OnRenderSizeChanged(SizeChangedInfo info)
    {
        base.OnRenderSizeChanged(info);
        bool small = info.NewSize.Width < 550 || info.NewSize.Height < 255;
        bool narrow = info.NewSize.Width < 925 || info.NewSize.Height < 415;
        if (small != Compact) SetValue(CompactProperty, small);
        if (narrow != Narrow) SetValue(NarrowProperty, narrow);
    }
}

internal partial class PlayerView
{
    private ImageSource? CachedOpeningArt()
    {
        if (_client == null || _target?.Item is not { } item) return null;
        var store = ArtworkCache.For(_client);
        if (item.BackdropImageTags?.FirstOrDefault() is { Length: > 0 } backdrop &&
            store.Find(new ArtworkCache.Key(item.Id, backdrop, ArtworkKind.Backdrop)) is { } image) return image;
        if (item.ImageTag is not { Length: > 0 } tag) return null;
        return store.Find(new ArtworkCache.Key(item.Id, tag, ArtworkKind.Still)) ??
            store.Find(new ArtworkCache.Key(item.Id, tag));
    }

    private string OpeningLabel() =>
        IsLocal ? FileCount > 1 ? $"本地队列   ·   {FileIndex + 1} / {FileCount}" : "本地视频" :
        Room != null || _openingRoom ? "一起看" :
        FromLater ? "稍后看" :
        _target?.Item.Type switch { "Movie" => "媒体库   ·   电影", "Episode" => "媒体库   ·   剧集", _ => "媒体库" };

    private string FailureLabel() => _relay?.VideoError switch
    {
        401 or 403 => "账号与权限",
        404 or 410 => "找不到片源",
        -1 or 408 or 504 => "连接中断",
        >= 400 => "媒体服务异常",
        _ when _tryWarp => "画面输出异常",
        _ when _last != null => "播放中断",
        _ => "无法播放"
    };
}
