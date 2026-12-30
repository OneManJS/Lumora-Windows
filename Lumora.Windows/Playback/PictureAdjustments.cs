using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace Lumora.Windows.Playback;

internal partial class PlayerView
{
    private int _rotation, _zoomStep;
    private static readonly (string Key, string Label)[] ColorProperties =
        [("brightness", "亮度"), ("contrast", "对比度"), ("saturation", "饱和度"), ("gamma", "伽马")];
    private static readonly (string Label, int[] Values)[] Looks =
        [("原色", [0, 0, 0, 0]), ("鲜明", [0, 7, 14, 0]), ("柔和", [1, -7, -9, 1]), ("提亮暗部", [2, -3, 0, 12])];
    private readonly int[] _tone = new int[ColorProperties.Length];
    private readonly int[] _sentTone = new int[ColorProperties.Length];
    private bool _toneChanged;
    private bool HasPicture => _ready && !_switching && !_stopping && Engine?.Number("width") > 0;
    private double Magnification => (100 + _zoomStep * 10) / 100.0;

    private void RotateVideo()
    {
        if (!HasPicture) return;
        int rotation = _rotation = (_rotation + 90) % 360;
        var engine = Engine!;
        engine.CommandWithReply(ok =>
        {
            if (ok || Engine != engine || _rotation != rotation) return;
            _rotation = (int)engine.Number("video-rotate");
            ShowAction("此画面暂不支持旋转");
        }, "set", "video-rotate", rotation.ToString(CultureInfo.InvariantCulture));
        ShowAction(rotation == 0 ? "已还原方向" : $"顺时针旋转  {rotation}°");
    }

    private void ZoomVideo(int steps)
    {
        if (!HasPicture) return;
        _zoomStep = steps == 0 ? 0 : Math.Clamp(_zoomStep + steps, -5, 20);
        // mpv 使用以 2 为底的对数，界面使用相对原始显示尺寸的百分比。
        Engine!.SetNumber("video-zoom", Math.Log2(Magnification));
        ShowAction($"画面缩放  {Magnification:0%}");
    }

    private void FitVideo(bool fill)
    {
        if (!HasPicture) return;
        _zoomStep = 0;
        Engine!.SetNumber("video-zoom", 0);
        Engine.SetNumber("panscan", fill ? 1 : 0);
    }

    private void ResetFraming()
    {
        if (!HasPicture) return;
        FitVideo(false);
        _rotation = 0;
        Engine!.SetNumber("video-rotate", 0);
        ShowAction("已还原画面比例和方向");
    }

    private void FramingOptions()
    {
        Section("画面比例", "按 R 顺时针旋转。缩放和旋转仅用于当前视频。");
        Choices(("适应窗口", () => _zoomStep == 0 && Engine!.Number("panscan") == 0, () => FitVideo(false)),
            ("裁切铺满", () => _zoomStep == 0 && Engine!.Number("panscan") > 0, () => FitVideo(true)),
            ("旋转 90°", () => _rotation != 0, RotateVideo));
        Choices(("缩小画面", () => false, () => ZoomVideo(-1)), ("还原画面", () => _zoomStep != 0 || _rotation != 0, ResetFraming),
            ("放大画面", () => false, () => ZoomVideo(1)));
        var row = (Panel)OptionRows.Children[^1];
        var reset = (Button)row.Children[1];
        reset.ToolTip = "还原画面比例和方向（Ctrl+0）";
        _optionBindings.Add(() =>
        {
            row.Children[0].IsEnabled = _zoomStep > -5;
            row.Children[2].IsEnabled = _zoomStep < 20;
            reset.Content = _rotation == 0 ? $"{Magnification:0%}" : $"{Magnification:0%}  {_rotation}°";
        });
    }

    // 仅在当前播放器保留调色。连续拖动期间每个界面采样周期最多提交每项的最后一个值。
    private void RestoreTone(MpvEngine engine)
    {
        Array.Clear(_sentTone);
        _toneChanged = true;
        FlushTone(engine);
    }

    private void FlushTone(MpvEngine engine)
    {
        if (!_toneChanged) return;
        _toneChanged = false;
        for (int i = 0; i < _tone.Length; i++)
        {
            if (_tone[i] == _sentTone[i]) continue;
            _sentTone[i] = _tone[i];
            engine.SetNumber(ColorProperties[i].Key, _tone[i]);
        }
    }

    private TextBlock ToneOptions()
    {
        var heading = Section("画面调色", "连续播放沿用当前调色。点击数值单独归零，选“原色”全部还原。");
        var sliders = new Slider[ColorProperties.Length];
        void Apply(int[] look)
        {
            for (int i = 0; i < look.Length; i++) sliders[i].Value = look[i];
        }
        Choices(Looks.Select(look => (look.Label, (Func<bool>)(() => _tone.AsSpan().SequenceEqual(look.Values)),
            (Action)(() => Apply(look.Values)))).ToArray());
        for (int index = 0; index < ColorProperties.Length; index++)
        {
            int i = index;
            var (key, name) = ColorProperties[i];
            var line = new DockPanel { Margin = new Thickness(3, 4, 0, 0) };
            line.Children.Add(new TextBlock
            {
                Text = name, FontSize = 13, Foreground = (Brush)FindResource("Quiet"), Width = 48,
                VerticalAlignment = VerticalAlignment.Center
            });
            var slider = sliders[i] = new Slider
            {
                Minimum = -50, Maximum = 50, Value = _tone[i], Tag = key,
                TickFrequency = 1, IsSnapToTickEnabled = true, IsMoveToPointEnabled = true, Focusable = false,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 5, 0)
            };
            AutomationProperties.SetName(slider, name);
            string Label() => _tone[i].ToString("+0;-0;0");
            var restore = DrawerAction(Label(), () => slider.Value = 0);
            restore.Tag = key + "-reset";
            restore.Width = 47;
            restore.Padding = new Thickness(1, 4, 1, 4);
            restore.ToolTip = $"重置{name}";
            AutomationProperties.SetName(restore, $"重置{name}");
            DockPanel.SetDock(restore, Dock.Right);
            line.Children.Add(restore);
            line.Children.Add(slider);
            slider.ValueChanged += (_, _) =>
            {
                if (_selectedTab != PictureTab || !HasPicture || !OptionRows.Children.Contains(line)) return;
                _tone[i] = (int)Math.Round(slider.Value);
                _toneChanged = true;
                restore.Content = Label();
                _optionsAt = 0;
                _responsiveUntil = Environment.TickCount64 + 320;
                _timer.Interval = TimeSpan.FromMilliseconds(24);
            };
            OptionRows.Children.Add(line);
        }
        return heading;
    }
}
