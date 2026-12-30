using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Lumora.Windows;

internal static partial class Program
{
    private static async Task GuestSearchAsync(MainWindow main)
    {
        var pane = (SettingsPane)main.GuestPanel.Content;
        var find = pane.FindSetting;
        var scroll = pane.Children.OfType<ScrollViewer>().Single();
        bool Send(Key key)
        {
            var e = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(main),
                Environment.TickCount, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            find.RaiseEvent(e);
            return e.Handled;
        }
        string[] Search(string query)
        {
            find.Text = query;
            main.UpdateLayout();
            return pane.Matches.Select(AutomationProperties.GetName).ToArray();
        }
        await Task.Delay(60);
        pane.Volume.Value = 24;
        scroll.ScrollToEnd();
        await Until(() => scroll.VerticalOffset > 0, "设置未滚动");
        double previous = scroll.VerticalOffset;
        Check(pane.FindShortcut(Key.F, ModifierKeys.Control) && !pane.FindShortcut(Key.F, ModifierKeys.None),
            "本地设置支持 Ctrl+F，单独输入 F 不触发快捷键");
        Check(Search("硬解") is [var decode] && decode.EndsWith("视频解码") && Search("d3d11va").Single() == decode,
            "硬解、D3D11VA 都能找到视频解码，忽略英文大小写");
        Check(Search("省内存") is [var threads] && threads.EndsWith("软解线程") &&
            Search("AV1 线程").Single() == threads && Search("threads").Single() == threads,
            "可按省内存、编码及线程术语定位软解线程");
        Check(Search("登录账号XYZ").Length == 0 && Search("退出登录").Length == 0 &&
            Search("清理缓存").Length == 0 && !Send(Key.Enter), "无结果时不接管回车，访客不显示账号和缓存设置");
        Check(Send(Key.Escape) && main.GuestSettings.IsVisible && pane.Volume.IsVisible && find.Text == "",
            "Esc 先清除设置关键字并回到原标签");
        await Observe(() => Math.Abs(scroll.VerticalOffset - previous) <= 1, "清空搜索恢复滚动位置");
        var hdr = Search("hdr");
        Check(hdr.Length >= 3 && hdr[0].EndsWith("HDR 转 SDR") && hdr[1].EndsWith("HDR 字幕亮度"),
            "HDR 先匹配设置标题，再匹配说明及选项");
        Capture(main, "settings-search-small");
        Check(Send(Key.Down) && Send(Key.Up) && Send(Key.Down) && Send(Key.Enter), "方向键选择，回车定位设置");
        await Observe(() => pane.Children.OfType<Border>().Any(x => x.Child is Border && x.IsVisible) &&
            scroll.VerticalOffset > 0 && pane.Matches.Count == 0, "小窗跨标签定位到 HDR 字幕亮度并显示字幕预览");
        Capture(main, "settings-search-caption");
        Check(Search("双语   副字幕").Single().EndsWith("副字幕") &&
            Search("高光细节 SDR").Single().EndsWith("HDR 转 SDR"), "按多个词和固定选项联合查找");
        Click(pane.Matches[0]);
        await Observe(() => find.Text == "" && pane.CurveChoice.IsVisible && !pane.CurveChoice.IsEnabled,
            "可以找到暂不可用的色调映射选项，不会擅自启用");
        main.Width = 1260;
        main.Height = 830;
        await Task.Delay(70);
        Search("HDR");
        Capture(main, "settings-search");
        for (int attempt = 0; attempt < 2; attempt++)
        {
            Check(Search("50i").Single().EndsWith("去隔行"), "搜索 50i 能定位到去隔行");
            Click(pane.Matches[0]);
            await Until(() => pane.FieldChoice.IsVisible && scroll.VerticalOffset > 0 &&
                pane.FieldChoice.TranslatePoint(new Point(), scroll).Y + pane.FieldChoice.ActualHeight <= scroll.ViewportHeight,
                "未能将去隔行滚入视口");
        }
        var located = (DockPanel)pane.FieldChoice.Parent;
        Capture(main, "settings-located");
        await Observe(() => located.Background == System.Windows.Media.Brushes.Transparent,
            "快速重复定位同一项后高亮按时恢复");
        Search("副字幕");
        Click(pane.General);
        Check(pane.Volume.Value == 24 && find.Text == "" && pane.Volume.IsVisible && pane.Matches.Count == 0,
            "手动切换标签终止搜索，保留未保存的设置");
        main.Width = main.MinWidth;
        main.Height = main.MinHeight;
    }

    private static async Task AccountSearchAsync(MainWindow main, SettingsPane pane)
    {
        double width = main.Width, height = main.Height;
        try
        {
            main.Width = main.MinWidth;
            main.Height = main.MinHeight;
            await Task.Delay(120);
            var field = pane.FindSetting;
            Check(Equals(main.SearchAction.Content, "搜片"), "设置页只有查找设置提示 Ctrl+F");
            var left = field.TranslatePoint(new Point(), pane).X;
            Check(new[] { pane.General, pane.Picture, pane.Tracks, pane.Operations, pane.Cache, pane.Account }
                .All(tab => tab.IsVisible && tab.ActualWidth > 24 && tab.TranslatePoint(new Point(), pane).X +
                    tab.ActualWidth < left - 10) && left + field.ActualWidth < pane.ActualWidth,
                "登录后最窄窗口六个设置标签与查找框互不遮挡");
            Capture(main, "settings-small");
            field.Text = "退出登录";
            main.UpdateLayout();
            Click(pane.Matches.Single());
            await Observe(() => main.Client != null && pane.Account.IsVisible && field.Text.Length == 0 &&
                !pane.Volume.IsVisible, "查找退出登录仅显示账号页");
            int purged = 0;
            pane.Purge.Click += (_, _) => purged++;
            field.Text = "清理缓存";
            main.UpdateLayout();
            Click(pane.Matches.Single());
            await Observe(() => pane.Purge.IsVisible && pane.Purge.IsEnabled && pane.Space.Text.Contains("视频") &&
                purged == 0, "搜索跳转到缓存页自动统计占用，不会触发清理");
            Capture(main, "settings-cache-small");
            Click(pane.General);
        }
        finally
        {
            main.Width = width;
            main.Height = height;
            await Task.Delay(100);
        }
    }
}
