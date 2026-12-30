using System.Windows.Controls;
using System.Windows.Media;

namespace Lumora.Windows.Playback;

internal partial class DecoderCard : UserControl
{
    private static readonly SolidColorBrush Direct = new(Color.FromRgb(133, 231, 201));
    private static readonly SolidColorBrush Copy = new(Color.FromRgb(161, 201, 255));
    private static readonly SolidColorBrush Cpu = new(Color.FromRgb(255, 200, 135));
    private static readonly SolidColorBrush Waiting = new(Color.FromRgb(199, 206, 220));
    private SignalOverview.Decoding? _shown;

    public DecoderCard() => InitializeComponent();

    internal void Update(SignalOverview.Decoding value)
    {
        if (_shown == value) return;
        _shown = value;
        var color = value.Actual switch
        {
            null or "" => Waiting,
            "no" => Cpu,
            var method when method.EndsWith("-copy", StringComparison.Ordinal) => Copy,
            _ => Direct
        };
        Chip.Stroke = Route.Foreground = color;
        Marker.Background = new SolidColorBrush(Color.FromArgb(30, color.Color.R, color.Color.G, color.Color.B));
        Route.Text = value.Path;
        Route.ToolTip = value.PathHint;
        SizeLabel.Text = value.Definition;
        Format.Text = value.Format;
        Format.ToolTip = value.Description;
        Advice.Text = value switch
        {
            { Warp: true } => "WARP 呈现。可在偏好设置中恢复自动选择。",
            { Actual: null or "" } => "等待内核返回当前视频的解码方式。",
            { Actual: "no", Requested: not DecoderMode.Software } => "当前使用 CPU，换片后仍会尝试硬解。",
            { Actual: "no" } => "按 Ctrl+H 恢复原来的硬解设置。",
            { Actual: { } hw } when hw.EndsWith("-copy", StringComparison.Ordinal) =>
                "画面回拷到内存。按 Ctrl+H 切换软解。",
            _ => "由显卡解码。按 Ctrl+H 切换软解。"
        };
    }
}

internal partial class PlayerView
{
    private void AddDecoderCard()
    {
        if (Engine is not { } owner) return;
        var card = new DecoderCard();
        card.MoreInfo.Click += (_, e) =>
        {
            if (!_ready || _switching || _stopping || ControlsLocked || !card.IsVisible || Engine != owner) return;
            ToggleStats(card, e);
        };
        OptionRows.Children.Add(card);
        // 仅读取已订阅的属性。实际路径在换轨或片源格式切换后可能变化，不能按选中的偏好推断。
        _optionBindings.Add(() => card.Update(SignalOverview.ReadDecoder(owner, Decoder, Render.SoftwareDisplay)));
    }
}
