using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Lumora.Windows.Playback;
using Lumora.Windows.Server;

namespace Lumora.Windows;

public partial class MainWindow
{
    private static readonly View LaterView = new(Shelf.Later, "稍后看");
    private LaterList _later;
    private string[]? _removedOrder;
    private bool OnLaterShelf => Client != null && _page != null && _view.Shelf == Shelf.Later &&
        SubPage.Content == null && !_catalogBusy && Catalog.IsEnabled;

    private void ResetLaterBar()
    {
        _removedOrder = null;
        LaterBar.Visibility = LaterUndo.Visibility = LaterClean.Visibility = Visibility.Collapsed;
        LaterCount.Text = LaterHint.Text = "";
    }

    // 和“顺序播放”使用同一批可见条目与续播点。已看但没有断点时会重播，不扣除整片。
    internal static string LaterDuration(IEnumerable<MediaItem> items)
    {
        int count = 0, unknown = 0;
        decimal ticks = 0;
        foreach (var item in items)
        {
            count++;
            if (item.RunTimeTicks is long duration && duration > 0) ticks += duration - item.ResumeTicks;
            else unknown++;
        }
        string summary = $"共 {count} 项";
        if (unknown > 0) return summary + $"   ·   {unknown} 项时长未知";
        if (ticks > 0)
        {
            long seconds = (long)decimal.Ceiling(ticks / TimeSpan.TicksPerSecond);
            var clock = seconds >= 3600 ? $"{seconds / 3600}:{seconds / 60 % 60:00}:{seconds % 60:00}"
                : $"{seconds / 60:00}:{seconds % 60:00}";
            summary += $"   ·   剩余 {clock}";
        }
        return summary;
    }

    private void UpdateLaterDuration()
    {
        LaterCount.Text = LaterDuration(Cards.Children.OfType<PosterCard>().Select(card => card.Item));
        LaterCount.ToolTip = $"{LaterCount.Text}。以原速从第一项开始，按每项的续播位置估算。";
    }

    private void UpdateLaterBar()
    {
        var count = Cards.Children.Count;
        int missing = _later.Ids.Count - count;
        LaterBar.Visibility = Visibility.Visible;
        PlayLater.IsEnabled = count > 0;
        LaterUndo.Visibility = _removedOrder == null ? Visibility.Collapsed : Visibility.Visible;
        LaterClean.Content = $"移除不可用项 ({missing})";
        LaterClean.ToolTip = "部分影片可能已下架或当前账号无权访问。移除后可在此页撤销。";
        LaterClean.Visibility = missing > 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateLaterDuration();
        LaterHint.Text = _later.Persistent ? "仅保存在本机，退出登录时清除" : "仅本次登录有效";
        LaterHint.ToolTip = $"{LaterHint.Text}。最多保存 {LaterList.Limit} 项。已开始的播放沿用开始时的顺序。";
        Empty.Text = count > 0 ? "" : missing > 0 ? "清单中的影片暂不可用，请刷新或检查访问权限" :
            "将鼠标移到电影、视频或单集上，点击时钟图标加入稍后看";
        foreach (var (index, card) in Cards.Children.OfType<PosterCard>().Index())
        {
            card.Ordinal!.Text = $"{index + 1:00}";
            card.Ordinal.Foreground = (Brush)FindResource(index == 0 ? "Accent" : "Quiet");
            card.ListTools!.Children[0].IsEnabled = index > 0;
            card.ListTools.Children[1].IsEnabled = index + 1 < count;
        }
        _listArt?.Update();
    }

    private void BindLaterButton(DetailPane pane)
    {
        if (!LaterList.Supports(pane.Item))
        {
            pane.SaveLater.Visibility = Visibility.Collapsed;
            return;
        }
        void Refresh()
        {
            bool included = _later.Ids.Contains(pane.Item.Id);
            pane.SaveLater.ToolTip = included ? "从稍后看移除" : "加入稍后看";
            pane.LaterIcon.Text = included ? "\uE73E" : "\uE823";
            pane.SaveLater.Foreground = included ? (Brush)FindResource("Accent") : Brushes.White;
        }
        Refresh();
        pane.SaveLater.Click += (_, _) =>
        {
            if (pane != SubPage.Content || !pane.IsVisible) return;
            ToggleLater(pane.Item);
            Refresh();
        };
    }

    private void BindLaterRow(PosterCard card)
    {
        card.Ordinal = new TextBlock
        {
            FontSize = 16, FontWeight = FontWeights.SemiBold, Foreground = (Brush)FindResource("Quiet"),
            VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Center, Width = 44
        };
        card.ListTools = new StackPanel { Orientation = Orientation.Horizontal };
        void Add(string glyph, string title, Action action)
        {
            var button = new Button
            {
                Style = (Style)FindResource("IconButton"), FontFamily = new FontFamily("Segoe MDL2 Assets"),
                Content = glyph, Width = 33, Height = 36, Padding = new Thickness(0), ToolTip = title, FontSize = 14
            };
            AutomationProperties.SetName(button, $"{title}，{card.Item.Name}");
            button.Click += (_, e) =>
            {
                e.Handled = true;
                if (OnLaterShelf && button.IsVisible && button.IsEnabled && Cards.Children.Contains(card)) action();
            };
            card.ListTools.Children.Add(button);
        }
        void Move(int delta) => MoveLater(card, Cards.Children.IndexOf(card) + delta);
        Add("\uE74A", "上移（Alt+↑）", () => Move(-1));
        Add("\uE74B", "下移（Alt+↓）", () => Move(1));
        Add("\uE711", "从稍后看移除（Delete）", () => ToggleLater(card.Item));
        card.PreviewKeyDown += (_, e) =>
        {
            if (!OnLaterShelf || !Cards.Children.Contains(card)) return;
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (Keyboard.Modifiers == ModifierKeys.Alt && key is Key.Up or Key.Down)
            {
                e.Handled = true;
                Move(key == Key.Up ? -1 : 1);
            }
            else if (Keyboard.Modifiers == ModifierKeys.None && key == Key.Delete)
            {
                e.Handled = true;
                if (!e.IsRepeat) ToggleLater(card.Item);
            }
        };
    }

    private bool SaveLaterOrder(IEnumerable<string> order)
    {
        if (Client == null || !Catalog.IsEnabled || _page == null || _quitting) return false;
        if (_later.Replace(order))
        {
            foreach (var card in CurrentCards()) card.RefreshLater(_later.Ids.Contains(card.Item.Id));
            return true;
        }
        ShowNotice("稍后看未能保存，请检查登录和文件权限，或重新打开客户端读取其他窗口的更改。");
        return false;
    }

    private void ToggleFromPoster(PosterCard card)
    {
        if (card.IsVisible && card.IsEnabled && !_catalogBusy && SubPage.Content == null &&
            _page is { IsCancellationRequested: false } && CurrentCards().Contains(card)) ToggleLater(card.Item);
    }

    private void ToggleLater(MediaItem item)
    {
        if (!LaterList.Supports(item)) return;
        var order = _later.Ids.ToList();
        bool remove = order.Remove(item.Id);
        if (!remove && order.Count >= LaterList.Limit)
        {
            ShowNotice($"稍后看最多保存 {LaterList.Limit} 项，请先移除一项。");
            return;
        }
        if (!remove) order.Add(item.Id);
        var previous = _later.Ids.ToArray();
        if (!SaveLaterOrder(order)) return;
        if (OnLaterShelf && remove && Cards.Children.OfType<PosterCard>().FirstOrDefault(c => c.Item.Id == item.Id) is { } card)
        {
            _removedOrder = previous;
            int index = Cards.Children.IndexOf(card);
            Cards.Children.Remove(card);
            UpdateLaterBar();
            if (Cards.Children.Count > 0) Cards.Children[Math.Min(index, Cards.Children.Count - 1)].Focus();
            else LaterUndo.Focus();
            return;
        }
        if (_view.Shelf == Shelf.Later) _libraryChanged = true;
        ShowNotice(remove ? "已从稍后看移除" : _later.Persistent ? "已加入稍后看" : "已加入稍后看，仅本次登录有效");
    }

    private void MoveLater(PosterCard card, int target)
    {
        if (!OnLaterShelf || !Cards.Children.Contains(card) || target < 0 || target >= Cards.Children.Count ||
            Cards.Children[target] == card) return;
        var order = _later.Ids.ToList();
        int destination = order.IndexOf(((PosterCard)Cards.Children[target]).Item.Id);
        if (destination < 0 || !order.Remove(card.Item.Id)) return;
        order.Insert(destination, card.Item.Id);
        if (!SaveLaterOrder(order)) return;
        _removedOrder = null;
        Cards.Children.Remove(card);
        Cards.Children.Insert(target, card);
        UpdateLaterBar();
        card.Focus();
        card.BringIntoView();
    }

    private void RemoveMissingLater(object sender, RoutedEventArgs e)
    {
        if (!OnLaterShelf || !LaterClean.IsVisible) return;
        var previous = _later.Ids.ToArray();
        if (!SaveLaterOrder(Cards.Children.OfType<PosterCard>().Select(card => card.Item.Id))) return;
        _removedOrder = previous;
        UpdateLaterBar();
    }

    private async void UndoLater(object sender, RoutedEventArgs e)
    {
        if (!OnLaterShelf || _removedOrder == null || !SaveLaterOrder(_removedOrder)) return;
        await NavigateAsync(LaterView, false, ListScroll.VerticalOffset);
    }

    private SeasonPage? LaterQueue(MediaItem first)
    {
        if (!OnLaterShelf || !LaterList.Supports(first)) return null;
        // 固定开始播放时的有序快照。边看边选时允许编辑清单，不改变正在播放的下一项。
        var items = Cards.Children.OfType<PosterCard>().Select(c => c.Item).ToArray();
        return items.Any(i => i.Id == first.Id) ? new SeasonPage(LaterView, items, false) : null;
    }

    private async void PlayLaterList(object sender, RoutedEventArgs e)
    {
        if (!OnLaterShelf || Client == null || Cards.Children.OfType<PosterCard>().FirstOrDefault() is not { } first) return;
        await PlaySelectionAsync(Client, first.Item, null, continuous: true);
    }
}
