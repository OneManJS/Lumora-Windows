using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Lumora.Windows;

/// <summary>竖海报保留原比例，取海报的小尺寸色样生成背景。同一张冻结图片只采样一次。</summary>
internal static class CinemaBackdrop
{
    private static readonly ConditionalWeakTable<BitmapSource, Task<Brush>> Backgrounds = new();
    internal static bool Portrait(ImageSource? image) =>
        image is BitmapSource { IsFrozen: true, PixelWidth: > 0, PixelHeight: > 0 } source &&
        source.PixelWidth < source.PixelHeight * 1.18;

    internal static Task<Brush> TintAsync(BitmapSource source) =>
        Backgrounds.GetValue(source, bitmap => Task.Run(() => Tint(bitmap)));

    private static Brush Tint(BitmapSource bitmap)
    {
        var color = Color.FromRgb(52, 116, 134);
        try
        {
            const int size = 16;
            var small = new TransformedBitmap(bitmap, new ScaleTransform(
                (double)size / bitmap.PixelWidth, (double)size / bitmap.PixelHeight));
            var rgb = new FormatConvertedBitmap(small, PixelFormats.Bgr32, null, 0);
            var pixels = new byte[rgb.PixelWidth * rgb.PixelHeight * 4];
            rgb.CopyPixels(pixels, rgb.PixelWidth * 4, 0);
            double r = 0, g = 0, b = 0, sum = 0;
            for (int p = 0; p < pixels.Length; p += 4)
            {
                int red = pixels[p + 2], green = pixels[p + 1], blue = pixels[p];
                int max = Math.Max(red, Math.Max(green, blue)), min = Math.Min(red, Math.Min(green, blue));
                if (max < 22 || min > 220) continue;
                double weight = 1 + Math.Pow((max - min) / 64d, 2);
                sum += weight;
                r += red * weight;
                g += green * weight;
                b += blue * weight;
            }
            if (sum > 0)
            {
                double scale = 160 / Math.Max(r, Math.Max(g, b));
                color = Color.FromRgb((byte)(r * scale), (byte)(g * scale), (byte)(b * scale));
            }
        }
        catch (Exception) { /* 不影响原图或播放。 */ }
        var wash = new RadialGradientBrush
        {
            Center = new Point(.78, .33), GradientOrigin = new Point(.78, .33), RadiusX = .82, RadiusY = 1
        };
        wash.GradientStops.Add(new GradientStop(color, 0));
        wash.GradientStops.Add(new GradientStop(Color.FromRgb((byte)(color.R * .51), (byte)(color.G * .51),
            (byte)(color.B * .51)), .46));
        wash.GradientStops.Add(new GradientStop(Color.FromRgb(13, 15, 22), 1));
        wash.Freeze();
        return wash;
    }
}

public partial class MainWindow
{
    private void ArrangeFeatureArt()
    {
        double width = Math.Max(560, ActualWidth - SidebarColumn.Width.Value);
        bool display = FeaturePoster.ImageSource != null;
        PosterLight.Visibility = display ? Visibility.Visible : Visibility.Collapsed;
        FeatureCopy.MaxWidth = Math.Clamp(width * .445, 392, 590);
        // 为竖向海报和超宽屏分别计算构图，轮播按钮留在画面下缘。
        ArtLayer.Margin = new Thickness(Math.Round(width * .085), 0, 0, 0);
        if (!display || FeaturePoster.ImageSource is not BitmapSource image) return;
        double ratio = (double)image.PixelWidth / image.PixelHeight;
        double available = width - FeatureCopy.MaxWidth - FeatureCopy.Margin.Left - 58;
        double shelf = FeaturePicker.Visibility != Visibility.Visible ? 20 : FeatureSteps.Visibility == Visibility.Visible ? 104 : 62;
        double height = Math.Min(Math.Min(available, width * .265) / ratio, Math.Min(345, Showcase.Height - shelf - 12));
        PosterLight.Height = height;
        PosterLight.Width = Math.Round(height * ratio);
        PosterLight.Margin = new Thickness(0, 68 + (Showcase.Height - shelf - height) * .5,
            Math.Min(available - PosterLight.Width + 28, width * .24 - PosterLight.Width / 2), 0);
    }

    private async Task ApplyFeatureArtAsync(BitmapSource? art, int revision)
    {
        if (_artRevision != revision) return;
        if (art != null && CinemaBackdrop.Portrait(art))
        {
            Landscape.ImageSource = null;
            FeaturePoster.ImageSource = art;
            FeatureTint.Background = (Brush)FindResource("Panel");
            ArrangeFeatureArt();
            var tint = await CinemaBackdrop.TintAsync(art);
            if (_artRevision == revision && ReferenceEquals(art, FeaturePoster.ImageSource)) FeatureTint.Background = tint;
        }
        else
        {
            FeaturePoster.ImageSource = null;
            FeatureTint.Background = null;
            Landscape.ImageSource = art ?? Twilight;
            ArrangeFeatureArt();
        }
    }
}
