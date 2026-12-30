using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Lumora.Windows;

internal static partial class Program
{
    private static async Task CheckCaptionPreferencesAsync(MainWindow main, SettingsPane pane, string settings)
    {
        static IEnumerable<T> Find<T>(DependencyObject root) where T : DependencyObject
        {
            for (int i = 0, count = VisualTreeHelper.GetChildrenCount(root); i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is T target) yield return target;
                foreach (var entry in Find<T>(child)) yield return entry;
            }
        }
        void Pick(string name, string option)
        {
            var control = Find<Button>(pane).Single(b => AutomationProperties.GetName(b).StartsWith(name + "，"));
            Click(control);
            ClickEntry(control.ContextMenu, option);
            control.ContextMenu.IsOpen = false;
        }
        Pick("文字不透明度", "80%");
        Pick("HDR 字幕亮度", "120 尼特");
        var preview = Find<TextBlock>(pane).Single(t => t.Text == "夕阳落在远山之间。");
        var scroll = Find<ScrollViewer>(pane).Single(view => view.Content is StackPanel);
        double Top(FrameworkElement element) => element.TranslatePoint(new Point(), pane).Y;
        await Task.Delay(150);
        Check(preview.IsVisible && preview.Opacity == .8 && Top(preview) > Top(scroll) + scroll.ActualHeight &&
            Top(preview) + preview.ActualHeight <= Top(pane.Save), "调整不透明度时示例同步更新并完整显示在保存按钮上方");
        Capture(main, "settings-caption-style");
        var width = main.Width;
        var height = main.Height;
        main.Width = main.MinWidth;
        main.Height = main.MinHeight;
        await Task.Delay(180);
        double before = Top(preview);
        scroll.ScrollToBottom();
        await Task.Delay(160);
        Check(scroll.VerticalOffset > 0 && Top(preview) == before && Top(preview) + preview.ActualHeight < Top(pane.Save),
            "最小窗口滚动时字幕示例保持可见，保存按钮不被覆盖");
        Capture(main, "settings-caption-small");
        main.Width = width;
        main.Height = height;
        await Task.Delay(140);
        var path = Path.Combine(Path.GetDirectoryName(settings)!, "旧版设置.json");
        File.WriteAllText(path, """{"Volume":39,"SubtitleLanguage":"en"}""");
        Check(ViewerSettings.Read(path) is { Volume: 39, SubtitleLanguage: "en", SecondaryLanguage: "off",
            SubtitleHdrPeak: 203, SubtitleOpacity: 100, RememberTracks: true, AutoSkipCredits: false, AutoSkipIntro: false },
            "旧版偏好升级保留音量与语言，新选项采用兼容默认值");
        File.WriteAllText(path, """{"SubtitleOpacity":0,"SubtitleHdrPeak":9999}""");
        Check(ViewerSettings.Read(path) is { SubtitleHdrPeak: 203, SubtitleOpacity: 100 },
            "越界配置不会隐藏字幕或意外调高 HDR 亮度");
    }
}
