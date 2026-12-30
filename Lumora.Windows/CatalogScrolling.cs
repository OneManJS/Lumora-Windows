using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Lumora.Windows;

/// <summary>触摸板小步输入按像素合并。鼠标滚轮按系统行数滚动，只在最后一段位移期间订阅渲染事件。</summary>
internal sealed class CatalogScrolling
{
    private readonly ScrollViewer _scroll;
    private double _start, _end;
    private bool _running;
    private long _began;
    internal int InputRevision { get; private set; }

    internal CatalogScrolling(ScrollViewer scroll)
    {
        _scroll = scroll;
        scroll.PreviewMouseWheel += Wheel;
        scroll.PreviewMouseDown += (_, _) => { InputRevision++; Stop(); };
        scroll.PreviewKeyDown += (_, _) => { InputRevision++; Stop(); };
        scroll.Unloaded += (_, _) => Stop();
        scroll.IsVisibleChanged += (_, _) => { if (!scroll.IsVisible) Stop(); };
    }

    private void Wheel(object sender, MouseWheelEventArgs e)
    {
        InputRevision++;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) || e.Handled || _scroll.ScrollableHeight <= 0) return;
        Move(e.Delta);
        e.Handled = true;
    }

    internal void Move(int delta)
    {
        if (delta == 0 || _scroll.ScrollableHeight <= 0) return;
        int lines = SystemParameters.WheelScrollLines;
        if (lines == 0) return;
        var step = lines < 0 ? _scroll.ViewportHeight * .88 : Math.Min(_scroll.ViewportHeight * .9, lines * 34d);
        var current = _scroll.VerticalOffset;
        var amount = -delta / 120d * step;
        // 反向滚动立即生效，不需要先走完之前排队的距离。
        var baseline = _running && (_end - current) * amount > 0 ? _end : current;
        _end = Math.Clamp(baseline + amount, 0, _scroll.ScrollableHeight);
        _start = current;
        _began = Stopwatch.GetTimestamp();
        bool precise = Math.Abs(delta) < 120;
        if (precise || !SystemParameters.ClientAreaAnimation || Math.Abs(_end - current) < 2)
        {
            // 同一帧内的触摸板消息以累计位置写入，避免中间的 ScrollToVerticalOffset 尚未完成时丢步。
            _start = _end;
            _scroll.ScrollToVerticalOffset(_end);
        }
        else _scroll.ScrollToVerticalOffset(_start + (_end - _start) * .28);
        if (_running) return;
        _running = true;
        CompositionTarget.Rendering += Advance;
    }

    private void Advance(object? sender, EventArgs args)
    {
        double t = Math.Min(1, Stopwatch.GetElapsedTime(_began).TotalMilliseconds / 130);
        if (_start == _end || t >= 1 || !_scroll.IsVisible)
        {
            if (_scroll.IsVisible && _start != _end) _scroll.ScrollToVerticalOffset(_end);
            Stop();
            return;
        }
        _scroll.ScrollToVerticalOffset(_end + (_start - _end) * .72 * Math.Pow(1 - t, 3));
    }

    internal void Stop()
    {
        if (!_running) return;
        CompositionTarget.Rendering -= Advance;
        _running = false;
    }
}

public partial class MainWindow
{
    private CatalogScrolling _motion = null!;
    private bool? _clearHeader;
    private (bool Compact, bool Low)? _linkSize;

    private void UpdateHeaderBackground()
    {
        bool reveal = SubPage.Content is DetailPane pane && pane.Scroll.VerticalOffset < 25 ||
            SubPage.Content == null && Discovery.IsVisible && ListScroll.VerticalOffset < 25;
        if (_clearHeader == reveal) return;
        _clearHeader = reveal;
        TopBar.Background = reveal ? Brushes.Transparent : (Brush)FindResource("Canvas");
    }

    private (string Id, double Fraction)? FirstVisibleCard()
    {
        if (ListScroll.VerticalOffset < 1 || !Cards.IsVisible) return null;
        foreach (var card in Cards.Children.OfType<PosterCard>())
        {
            if (!card.IsVisible || card.ActualHeight < 1) continue;
            var y = card.TranslatePoint(new Point(), ListScroll).Y;
            if (y + card.ActualHeight < Math.Min(60, card.ActualHeight / 2)) continue;
            return (card.Item.Id, Math.Clamp(-y / card.ActualHeight, 0, .7));
        }
        return null;
    }

    private (string Id, double Fraction)? _pendingAnchor;
    private int _layoutRevision;

    private void KeepVisible((string Id, double Fraction)? anchor)
    {
        var revision = ++_layoutRevision;
        _pendingAnchor = anchor;
        if (anchor is not { } visible)
        {
            ListScroll.ScrollToTop();
            return;
        }
        _ = Dispatcher.InvokeAsync(() =>
        {
            if (revision != _layoutRevision) return;
            _pendingAnchor = null;
            var card = Cards.Children.OfType<PosterCard>().FirstOrDefault(c => c.Item.Id == visible.Id);
            if (card == null || !card.IsVisible) return;
            double top = card.TranslatePoint(new Point(), ListScroll).Y;
            ListScroll.ScrollToVerticalOffset(ListScroll.VerticalOffset + top + card.ActualHeight * visible.Fraction);
        }, DispatcherPriority.Loaded);
    }
}
