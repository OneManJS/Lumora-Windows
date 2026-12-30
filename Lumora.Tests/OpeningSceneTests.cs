using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Lumora.Windows.Playback;
using Lumora.Windows.Server;

internal static partial class Program
{
    private static async Task CheckOpeningSceneAsync(MediaItem item)
    {
        using var client = new LibraryClient(new Uri("http://example.invalid/"), "windows-scene");
        var waiting = new TaskCompletionSource<MediaItem>(TaskCreationOptions.RunContinuationsAsynchronously);
        var player = new PlayerView(client, new PlaybackTarget(item, item.DefaultSource), 286)
        {
            Silent = true, ResolveTarget = ct => waiting.Task.WaitAsync(ct)
        };
        var host = player.Standalone();
        var art = (BitmapSource)Application.Current.FindResource("Twilight");
        var cover = new CroppedBitmap(art, new Int32Rect(200, 70, 1080, 1620));
        var scene = new CroppedBitmap(art, new Int32Rect(0, 457, 1420, 799));
        cover.Freeze();
        scene.Freeze();
        static T Find<T>(OpeningScene view, string name) where T : FrameworkElement =>
            (T)view.Template.FindName(name, view);
        static bool Inside(OpeningScene view, FrameworkElement element)
        {
            var first = element.TranslatePoint(new Point(), view);
            return element.IsVisible && element.ActualHeight > 0 && first.X >= 0 && first.Y >= 0 &&
                first.X + element.ActualWidth <= view.ActualWidth + 1 &&
                first.Y + element.ActualHeight <= view.ActualHeight + 1;
        }

        Show(host);
        try
        {
            await Until(() => player.Loading.IsVisible && player.CancelOpening.IsVisible, "等待页未出现");
            var loading = player.Loading;
            Check(Find<Grid>(loading, "Sky").IsVisible && !Find<Grid>(loading, "Cover").IsVisible &&
                loading.Header is "媒体库   ·   电影" && player.WaitTime.Text.Contains("已等待"), "缺图时显示内置风景与等待时长");
            foreach (var (width, height) in new[] { (820, 480), (924, 560), (925, 568), (1180, 760), (1600, 980) })
            {
                host.Width = width;
                host.Height = height;
                loading.Artwork = cover;
                player.Movie.Text = width == 1180 ? item.Name : string.Concat(Enumerable.Repeat("星空彼岸，沿着从未标记的航线出发。", 8));
                await Task.Delay(70);
                host.UpdateLayout();
                var poster = Find<Grid>(loading, "Cover");
                var brush = (ImageBrush)poster.Children.OfType<Viewbox>().Select(v => v.Child)
                    .OfType<System.Windows.Shapes.Rectangle>().Single().Fill;
                var scroll = Find<ScrollViewer>(loading, "Viewport");
                Check(loading.Poster && brush.ImageSource == cover && poster.IsVisible == !loading.Narrow &&
                    !Find<Grid>(loading, "Sky").IsVisible && scroll.ScrollableHeight < 1 &&
                    Inside(loading, player.CancelOpening) && Inside(loading, player.LoadingText) &&
                    Inside(loading, player.WaitTime), $"开播宽 {width} · 海报按可用区域展示，长片名不挤掉取消和等待说明");
                if (width == 1180) Capture(player, "opening-portrait");
                if (width == 820) Capture(player, "opening-long");
            }
            player.Movie.Text = item.Name;
            host.Width = 1180;
            host.Height = 760;
            loading.Artwork = scene;
            await Task.Delay(100);
            Check(!Find<Grid>(loading, "Cover").IsVisible && !loading.Poster &&
                ((ImageBrush)Find<Border>(loading, "Art").Background).ImageSource == scene,
                "已有横幅时沿用原图，同一已有素材不重复解码");
            Capture(player, "opening-landscape");

            waiting.SetException(new LibraryException("当前版本无法打开，请换一个版本或稍后重试。"));
            await Until(() => player.Recovery.IsVisible, "未进入重试页");
            foreach (int width in new[] { 1180, 925, 820 })
            {
                host.Width = width;
                host.Height = width == 1180 ? 760 : 480;
                if (width == 820) player.Movie.Text = new string('长', 140);
                await Task.Delay(75);
                var retry = player.Recovery;
                Check(retry.Artwork == scene && retry.Problem && Find<TextBlock>(retry, "Alert").IsVisible &&
                    !Find<System.Windows.Shapes.Path>(retry, "Marker").IsVisible && Inside(retry, player.RetryPlayback) &&
                    Inside(retry, player.RetryVersion) && Inside(retry, player.RetryFromStart) &&
                    Inside(retry, player.CancelPlayback) && Inside(retry, player.RetryPosition) &&
                    player.RetryPosition.Text.Contains("04:46"), $"失败页宽 {width} · 保留背景与续播点，重试、切版本和从头播放完整可用");
                if (width == 1180) Capture(player, "opening-retry");
                if (width == 820) Capture(player, "opening-retry-small");
            }
        }
        finally { await Close(player); }
    }
}
