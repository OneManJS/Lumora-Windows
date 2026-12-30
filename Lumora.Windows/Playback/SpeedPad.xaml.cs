using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Lumora.Windows.Playback;

internal partial class SpeedPad : UserControl
{
    internal const double Step = .05;
    internal static readonly double[] Presets = [.5, .75, 1, 1.1, 1.2, 1.25, 1.5, 1.75, 2, 2.25, 2.5, 3];
    private readonly ContextMenu _menu;
    private readonly Action<double> _apply;
    private readonly Func<double?>? _remaining;
    private bool _tracking, _drawing;
    private double _saved;

    internal static double Snap(double value) =>
        double.IsFinite(value) ? Math.Round(Math.Clamp(value, .5, 3) * 20, MidpointRounding.AwayFromZero) / 20 : 1;

    internal static bool Valid(double value) =>
        value is >= .5 and <= 3 && Math.Abs(Snap(value) - value) < .000001;

    internal static void Install(ContextMenu menu, string title, double initial, Action<double> apply, Func<double?>? remaining = null)
    {
        var pad = new SpeedPad(menu, title, initial, apply, remaining);
        menu.Items.Add(new MenuItem
        {
            Header = pad, Template = (ControlTemplate)pad.Resources["InlineSpeed"],
            Focusable = false, StaysOpenOnClick = true
        });
        menu.PreviewKeyDown += (_, e) =>
        {
            if (Keyboard.Modifiers != ModifierKeys.None || !menu.IsOpen) return;
            if (e.Key is Key.Left or Key.Right) pad.Move(e.Key == Key.Left ? -Step : Step);
            else if (e.Key == Key.Back && !e.IsRepeat) pad.Commit(1);
            else return;
            e.Handled = true;
        };
    }

    internal static CustomPopupPlacement[] AboveRate(Size popup, Size target, Point offset)
    {
        double x = (target.Width - popup.Width) / 2;
        return
        [
            new(new Point(x, -popup.Height - 6), PopupPrimaryAxis.Horizontal),
            new(new Point(x, target.Height + 6), PopupPrimaryAxis.Horizontal)
        ];
    }

    private SpeedPad(ContextMenu menu, string title, double initial, Action<double> apply, Func<double?>? remaining)
    {
        InitializeComponent();
        _menu = menu;
        _apply = apply;
        _remaining = remaining;
        Heading.Text = title;
        foreach (double rate in Presets)
        {
            var button = new Button
            {
                Tag = rate, Content = $"{rate:0.0#}×", Style = (Style)FindResource("PlayerTool"),
                Padding = new Thickness(2, 6, 2, 6), FontSize = 13, Margin = new Thickness(3),
                FontWeight = FontWeights.SemiBold, FontFamily = new FontFamily("Segoe UI")
            };
            AutomationProperties.SetName(button, $"播放速度 {rate:0.0#} 倍");
            button.Click += (_, _) => { Commit(rate); _menu.IsOpen = false; };
            Rates.Children.Add(button);
        }
        _saved = Snap(initial);
        Draw(_saved);
        if (_remaining != null)
        {
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            timer.Tick += (_, _) => UpdateEstimate(Rail.Value);
            menu.Opened += (_, _) => timer.Start();
            menu.Closed += (_, _) => timer.Stop();
        }
        Slower.Click += (_, _) => Move(-Step);
        Faster.Click += (_, _) => Move(Step);
        Reset.Click += (_, _) => Commit(1);
        // 拖动过程只预览数值，松开后一次交给内核和房间。单击刻度、按钮和键盘立即生效。
        Rail.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler((_, _) => _tracking = true), true);
        Rail.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, e) =>
        {
            _tracking = false;
            if (e.Canceled) Draw(_saved);
            else Commit(Rail.Value);
        }), true);
        Rail.ValueChanged += (_, e) =>
        {
            if (_drawing) return;
            if (_tracking) Draw(Snap(e.NewValue));
            else Commit(e.NewValue);
        };
    }

    private void Move(double delta) => Commit(_saved + delta);

    private void UpdateEstimate(double value)
    {
        const string tip = "← / →  微调 0.05×";
        Estimate.Text = _remaining?.Invoke() is double seconds && seconds > 0
            ? $"{tip}    ·    本片约剩 {PlayerView.Clock(Math.Ceiling(seconds / value))}" : tip;
    }

    private void Commit(double value)
    {
        if (!_menu.IsOpen) return;
        double rate = Snap(value);
        Draw(rate);
        if (_saved == rate) return;
        _saved = rate;
        _apply(rate);
    }

    private void Draw(double value)
    {
        _drawing = true;
        Rail.Value = value;
        _drawing = false;
        Current.Text = $"{value:0.0#}×";
        UpdateEstimate(value);
        Slower.IsEnabled = value > .5;
        Faster.IsEnabled = value < 3;
        Reset.IsEnabled = value != 1;
        foreach (Button button in Rates.Children)
        {
            bool selected = Equals(button.Tag, value);
            button.Foreground = (Brush)FindResource(selected ? "OnAccent" : "Ink");
            button.Background = (Brush)FindResource(selected ? "ActionFill" : "Raised");
        }
    }
}
