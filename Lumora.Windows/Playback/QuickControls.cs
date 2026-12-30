using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;

namespace Lumora.Windows.Playback;

internal partial class PlayerView
{
    internal static string PictureLabel(double width, double height)
    {
        if (!double.IsFinite(width) || !double.IsFinite(height) || width <= 0 || height <= 0) return "原画";
        var shortest = Math.Min(width, height);
        var longest = Math.Max(width, height);
        if (longest >= 7680 && shortest >= 3200) return "8K";
        if (longest >= 3840 && shortest >= 1600) return "4K";
        return shortest > 10000 ? "原画" : $"{shortest:0}P";
    }

    private void RefreshQuality()
    {
        bool multiple = VersionButton.Visibility == Visibility.Visible;
        double width = _ready ? Engine?.Number("width") ?? 0 : 0;
        double height = _ready ? Engine?.Number("height") ?? 0 : 0;
        string label = PictureLabel(width, height);
        VersionName.Text = BarWidth < 1000 || label == "原画" ? "版本" : label;
        if (multiple && _ready)
        {
            string version = _target?.Version?.Label ?? "原画";
            VersionButton.ToolTip = $"当前版本  {version}   ·   {label}\n查看可用版本并切换（V）";
            AutomationProperties.SetName(VersionButton, $"当前 {label}，切换版本");
        }
        // 单一片源只提供画面设置，不推断转码档位，不向服务端探测其他清晰度。
        Quality.Visibility = !multiple && width > 0 && height > 0 && BarWidth >= 960
            ? Visibility.Visible : Visibility.Collapsed;
        if (Quality.Visibility != Visibility.Visible) return;
        Quality.Content = label;
        Quality.ToolTip = $"当前画面  {width:0} × {height:0}\n调整画面比例、色彩和解码";
        AutomationProperties.SetName(Quality, $"当前 {label}，画面设置");
    }

    private void OpenPicture(object sender, RoutedEventArgs e)
    {
        if (_selectedTab == PictureTab && OptionsPanel.IsVisible) HideSidePanel(sender, e);
        else ShowOptions(PictureTab);
    }

    private void ClickComments(object sender, RoutedEventArgs e)
    {
        if (_comments == null && _selectedTab == DanmakuTab && OptionsPanel.IsVisible)
            HideSidePanel(sender, e);
        else ToggleComments();
    }

    private void ConfigureComments(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        ShowOptions(DanmakuTab);
    }

    private void RefreshCommentButton()
    {
        string action = _comments == null ? "载入本地弹幕" : CommentsVisible ? "隐藏弹幕" : "显示弹幕";
        CommentButton.ToolTip = $"{action}（D）\n右键打开弹幕设置（Shift+D）";
        AutomationProperties.SetName(CommentButton, action);
        CommentState.Text = _comments == null ? "弹幕" : CommentsVisible ? "弹幕开" : "弹幕关";
        CommentButton.Foreground = CommentsVisible ? (Brush)FindResource("Accent") : Brushes.White;
        CommentBadge.Background = CommentsVisible ? (Brush)FindResource("Selected") : Brushes.Transparent;
    }
}
