using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace Lumora.Windows.Playback;

/// <summary>数据行仅在首次展开时创建，后续读数直接更新原文字控件，保留滚动和键盘位置。</summary>
internal sealed class SignalField : DockPanel
{
    internal string Label { get; }
    internal TextBlock Value { get; }

    internal SignalField(string label)
    {
        Label = label;
        Margin = new Thickness(0, 4, 0, 5);
        var color = label is "解码路径" or "实际输出" or "已缓冲" or "本次复用" ? (Brush)FindResource("Accent") :
            (Brush)FindResource("Ink");
        var name = new TextBlock
        {
            Text = label, Width = 80, FontSize = 13, Foreground = (Brush)FindResource("Quiet")
        };
        Value = new TextBlock
        {
            FontSize = 13, Foreground = color, TextAlignment = TextAlignment.Right,
            TextWrapping = TextWrapping.Wrap, LineHeight = 18
        };
        Typography.SetNumeralAlignment(Value, FontNumeralAlignment.Tabular);
        AutomationProperties.SetLabeledBy(Value, name);
        Children.Add(name);
        Children.Add(Value);
        var tip = label switch
        {
            "MaxCLL" => "片源标注的最大内容亮度",
            "MaxFALL" => "片源标注的最大帧平均亮度",
            "目标峰值" => "渲染器采用的目标亮度，实际效果取决于屏幕与系统设置",
            "软解线程" => "仅在使用软件解码时生效。这里显示给内核的请求，实际线程数由解码器决定。",
            "视频码率" => "根据最近两个关键帧之间的数据包估算。开播或定位后需要等待，和网络读取速度不同。",
            "音频码率" => "当前音轨最近一段的压缩数据量，按原始时间戳估算，不随倍速成倍变化。",
            "音画差值" => "内核报告的音频时钟与视频时钟之差，不包含显示器和扬声器的额外延迟。",
            "解码路径" => "当前实际使用的解码方式。切换视频轨或片源时可能变化。",
            _ => null
        };
        if (tip == null) return;
        ToolTip = tip;
        Background = Brushes.Transparent;
        AutomationProperties.SetHelpText(Value, tip);
    }
}

internal sealed class SignalGroup : Border
{
    private readonly TextBlock _empty = new() { FontSize = 13, Margin = new Thickness(0, 6, 0, 2),
        Visibility = Visibility.Collapsed };
    private readonly StackPanel _rows = new();
    internal Button? Adjust { get; }

    internal SignalGroup(string label, string icon, string? link, Action? open)
    {
        CornerRadius = new CornerRadius(12);
        Background = (Brush)FindResource("Panel");
        BorderBrush = (Brush)FindResource("Line");
        BorderThickness = new Thickness(1);
        Padding = new Thickness(12, 9, 12, 8);
        Margin = new Thickness(0, 0, 0, 11);
        var content = new StackPanel();
        Child = content;
        var header = new DockPanel { MinHeight = 28 };
        if (open != null && link != null)
        {
            Adjust = new Button
            {
                Content = link + "  ›", Foreground = (Brush)FindResource("Accent"), FontSize = 12, Focusable = true,
                Style = (Style)FindResource("PlayerTool"), Padding = new Thickness(8, 4, 8, 4), Margin = new Thickness(4, 0, -6, 0)
            };
            Adjust.Click += (_, _) => { if (IsVisible && Adjust.IsVisible) open(); };
            AutomationProperties.SetName(Adjust, link);
            DockPanel.SetDock(Adjust, Dock.Right);
            header.Children.Add(Adjust);
        }
        header.Children.Add(new TextBlock
        {
            Text = icon, FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 16,
            Margin = new Thickness(0, 1, 8, 0), Foreground = (Brush)FindResource("Accent"),
            VerticalAlignment = VerticalAlignment.Center
        });
        header.Children.Add(new TextBlock
        {
            Text = label, FontWeight = FontWeights.SemiBold, FontSize = 15, VerticalAlignment = VerticalAlignment.Center
        });
        content.Children.Add(header);
        content.Children.Add(new Border { Height = 1, Background = (Brush)FindResource("Line"), Margin = new Thickness(0, 6, 0, 5) });
        _empty.Foreground = (Brush)FindResource("Quiet");
        content.Children.Add(_empty);
        content.Children.Add(_rows);
    }

    internal TextBlock Add(string name)
    {
        var row = new SignalField(name);
        _rows.Children.Add(row);
        return row.Value;
    }

    internal void Note(string? text)
    {
        if (_empty.Text == (text ?? "")) return;
        _empty.Text = text ?? "";
        _empty.Visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
        _rows.Visibility = text == null ? Visibility.Visible : Visibility.Collapsed;
    }
}
