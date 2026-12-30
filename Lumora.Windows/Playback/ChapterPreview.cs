using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using Lumora.Windows.Server;

namespace Lumora.Windows.Playback;

internal partial class PlayerView
{
    private sealed record PreviewSource(int Index, string Tag, double Start);
    private readonly Dictionary<double, PreviewSource> _previews = [];
    private readonly OrderedDictionary<PreviewSource, BitmapSource> _pictures = [];
    private CancellationTokenSource? _thumbnail;
    private PreviewSource? _preview;
    private double _pointerX;
    private string? _measuredHint;
    private Visibility _measuredPicture;
    private bool _measuredDrag;

    private void PreviewClosed(object sender, EventArgs e)
    {
        HoverMark.Visibility = Visibility.Collapsed;
        CancelPreview();
    }

    private void CancelPreview()
    {
        _thumbnail?.Cancel();
        _thumbnail?.Dispose();
        _thumbnail = null;
        _preview = null;
        _localWanted = null;
        PreviewPicture.Visibility = Visibility.Collapsed;
        ChapterStill.Source = null;
    }

    private void AlignPreview()
    {
        // 浮层尚未挂到可视树时，子元素的尺寸变化不会及时传到外框。
        // 显式失效两层容器，避免文字切到图片后仍裁成上一条时间提示的宽高。
        if (_measuredHint != PositionHint.Text || _measuredPicture != PreviewPicture.Visibility ||
            _measuredDrag != (_scrub != null))
        {
            _measuredDrag = _scrub != null;
            _measuredHint = PositionHint.Text;
            _measuredPicture = PreviewPicture.Visibility;
            PreviewCard.Child.InvalidateMeasure();
            PreviewCard.InvalidateMeasure();
        }
        PreviewCard.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var width = PreviewCard.DesiredSize.Width;
        SeekHint.HorizontalOffset = Math.Clamp(_pointerX - width / 2, 0, Math.Max(0, Timeline.ActualWidth - width));
        SeekHint.VerticalOffset = -PreviewCard.DesiredSize.Height - 5;
    }

    private int ChapterAt(double seconds)
    {
        int low = 0, high = _chapters.Count;
        while (low < high)
        {
            int mid = low + (high - low) / 2;
            if (_chapters[mid].Time <= seconds) low = mid + 1;
            else high = mid;
        }
        return low - 1;
    }

    internal void SetPreview(double time, double x)
    {
        int index = ChapterAt(time);
        var label = index < 0 ? "" : _chapters[index].Name;
        if (_segments.FirstOrDefault(s => s.Contains(time) && s.Destination(Timeline.Maximum) != null) is { } part)
            label = string.IsNullOrWhiteSpace(label) ? part.Name : $"{part.Name} · {label}";
        if (NearbyMoment(time) is { } mark) label = "书签 · " + mark.Label;
        _pointerX = x;
        HoverOffset.X = Math.Clamp(x, 6, Math.Max(6, Timeline.ActualWidth - 6)) - 1.5;
        HoverMark.Visibility = _dragging ? Visibility.Collapsed : Visibility.Visible;
        var stamp = _scrub is { Fine: true } ? PreciseClock(time) : Clock(time);
        var text = string.IsNullOrWhiteSpace(label) ? stamp : $"{stamp}   {label}";
        if (PositionHint.Text != text) PositionHint.Text = text;
        // 媒体库的章节图没有视频轨标识，多机位文件只显示本次实际画面或所选轨道的本地预览。
        var wanted = index < 0 || Engine?.VideoAngles.Count > 1 ? null : _previews.GetValueOrDefault(_chapters[index].Time);
        if (ShowRecentFrame(time, index, wanted)) return;
        if (PreviewLocal(time, index)) return;
        if (_localWanted != null) CancelPreview();
        if (wanted != _preview || wanted == null && ChapterStill.Source != null)
        {
            CancelPreview();
            if (_client != null && _target != null && wanted != null && !_stopping)
            {
                _preview = wanted;
                if (_pictures.TryGetValue(wanted, out var image)) ShowStill(wanted, image);
                else
                {
                    _thumbnail = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
                    _thumbnail.CancelAfter(TimeSpan.FromSeconds(6));
                    _ = FetchStillAsync(_client, _target.ItemId, wanted, _thumbnail.Token);
                }
            }
        }
        AlignPreview();
    }

    private void ShowStill(PreviewSource preview, BitmapSource image)
    {
        ChapterCaption.Text = $"章节起点  {Clock(preview.Start)}";
        ChapterStill.Source = image;
        PreviewPicture.Visibility = Visibility.Visible;
        AlignPreview();
    }

    private async Task FetchStillAsync(LibraryClient client, string id, PreviewSource preview, CancellationToken ct)
    {
        try
        {
            // 快速扫过和离开不取图。只读取服务器已标记的当前章节，不对整个时间轴预取或本机另开解码器。
            await Task.Delay(220, ct);
            var bytes = await client.ChapterAsync(id, preview.Index, preview.Tag, ct);
            var picture = await Task.Run(() =>
            {
                using var input = new MemoryStream(bytes);
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.DecodePixelWidth = 320;
                image.StreamSource = input;
                image.EndInit();
                image.Freeze();
                return image;
            }, ct);
            if (ct.IsCancellationRequested || _stopping || _preview != preview) return;
            if (_pictures.Count >= 12) _pictures.RemoveAt(0);
            _pictures[preview] = picture;
            ShowStill(preview, picture);
        }
        catch (Exception) { /* 资源未生成或网络不可用时仍提供精确时间和章节名。 */ }
    }
}
