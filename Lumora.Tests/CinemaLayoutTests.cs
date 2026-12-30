using System.Windows;
using System.Windows.Media;
using Lumora.Windows;

internal static partial class Program
{
    private static async Task CheckCinemaLayoutAsync(MainWindow main)
    {
        var start = main.RenderSize;
        foreach (var size in new[] { new Size(820, 565), new Size(919, 720), new Size(920, 640),
                     new Size(998, 705), new Size(1150, 720), new Size(1540, 900) })
        {
            main.Width = size.Width;
            main.Height = size.Height;
            await Task.Delay(90);
            main.UpdateLayout();
            Rect Bounds(FrameworkElement e) => e.TransformToAncestor(main).TransformBounds(new Rect(e.RenderSize));
            Rect banner = Bounds(main.Showcase);
            var actions = Bounds(main.FeatureActions);
            var top = Bounds(main.TopBar);
            var picker = Bounds(main.FeaturePicker);
            if (!banner.Contains(actions) || actions.Right >= picker.Left)
                Console.WriteLine($"横幅 {banner}，操作 {actions}，选片 {picker}");
            Check(banner.Contains(actions) && actions.Right < picker.Left && banner.Contains(picker) &&
                banner.Top >= top.Bottom && Bounds(main.SearchArea).Right < Bounds(main.MaximizeButton).Left &&
                (!main.HomeTabs.IsVisible || Bounds(main.HomeTabs).Right <= Bounds(main.SearchArea).Left + 1),
                $"窗口 {size.Width} × {size.Height}，影片操作、轮播和搜索区分离");
            if (size.Width == 820) Capture(main, "catalog-small");
            if (size.Width == 920) Capture(main, "catalog-tight");
            if (size.Width == 1540) Capture(main, "catalog-wide");
        }
        main.Width = start.Width;
        main.Height = start.Height;
        await Task.Delay(130);
    }
}
