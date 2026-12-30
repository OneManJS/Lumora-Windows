using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Lumora.Windows.Server;

namespace Lumora.Windows;

public partial class MainWindow
{
    private bool _compactEpisodes;

    private void PrepareEpisodes(int? total)
    {
        EpisodeTools.Visibility = Visibility.Visible;
        int first = _view.Offset + 1, last = first + Cards.Children.Count - 1;
        EpisodeCount.Text = total >= last ? $"共 {total} 集" : Next.IsEnabled || _view.Offset > 0 ?
            $"第 {first} – {last} 项" : $"共 {last} 集";
        PickSeason.Visibility = _stack.TryPeek(out var owner) && owner.Page.Shelf == Shelf.Seasons
            ? Visibility.Visible : Visibility.Collapsed;
        PickSeason.Content = _view.Title + "   ﹀";
        EpisodeLayout(_compactEpisodes ? EpisodeGrid : EpisodeCovers, new RoutedEventArgs());
    }

    private void EpisodeLayout(object sender, RoutedEventArgs e)
    {
        if (_view.Shelf != Shelf.Episodes) return;
        _compactEpisodes = sender == EpisodeGrid;
        foreach (var choice in new[] { EpisodeCovers, EpisodeGrid })
        {
            choice.Background = choice == sender ? (Brush)FindResource("Selected") : Brushes.Transparent;
            choice.Foreground = (Brush)FindResource(choice == sender ? "Accent" : "Quiet");
        }
        EpisodeNumbers.Visibility = _compactEpisodes ? Visibility.Visible : Visibility.Collapsed;
        ShelfScroll.Visibility = _compactEpisodes ? Visibility.Collapsed : Visibility.Visible;
        if (_compactEpisodes) DrawEpisodeNumbers();
        else EpisodeNumbers.Children.Clear();
    }

    private void DrawEpisodeNumbers()
    {
        EpisodeNumbers.Children.Clear();
        foreach (var card in Cards.Children.OfType<PosterCard>())
        {
            var item = card.Item;
            var current = _nextEpisode == card;
            var row = new Grid { Width = 70, Height = 48 };
            var text = item.IndexNumber?.ToString("00") ?? item.Name;
            row.Children.Add(new TextBlock
            {
                Text = text, FontSize = 17, TextTrimming = TextTrimming.CharacterEllipsis,
                FontWeight = current ? FontWeights.SemiBold : FontWeights.Normal,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            });
            if (item.Progress > 0)
                row.Children.Add(new Border
                {
                    Height = 3, Width = 66 * item.Progress, Background = (Brush)FindResource("Accent"),
                    HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom,
                    CornerRadius = new CornerRadius(1.5)
                });
            else if (item.UserData?.Played == true)
                row.Children.Add(new TextBlock
                {
                    Text = "\uE73E", FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 10,
                    Margin = new Thickness(5), HorizontalAlignment = HorizontalAlignment.Right
                });
            var button = new Button
            {
                Content = row, Tag = item.Id, ToolTip = item.Name + "  ·  " + card.QuickPlay?.ToolTip,
                Background = (Brush)FindResource(current ? "Selected" : "Panel"), Padding = new Thickness(1),
                Foreground = current ? (Brush)FindResource("Accent") : item.UserData?.Played == true ?
                    (Brush)FindResource("Quiet") : Brushes.White, Margin = new Thickness(5)
            };
            System.Windows.Automation.AutomationProperties.SetName(button, $"第 {text} 集，{item.Name}");
            button.Click += (_, args) => QuickPlayCard(card, args);
            button.MouseRightButtonUp += (_, args) => { args.Handled = true; ShowActions(card, true, button); };
            EpisodeNumbers.Children.Add(button);
        }
    }

    private async void ListSeasons(object sender, RoutedEventArgs e)
    {
        if (!_stack.TryPeek(out var owner) || owner.Page.Shelf != Shelf.Seasons || _page == null ||
            Client is not { } client) return;
        var ct = _page.Token;
        PickSeason.IsEnabled = false;
        try
        {
            var result = await ReadPageAsync(client, owner.Page, ct);
            if (ct.IsCancellationRequested) return;
            var menu = new ContextMenu { PlacementTarget = PickSeason, Placement = PlacementMode.Bottom };
            foreach (var season in result.Items.Take(LibraryClient.PageSize))
            {
                var entry = new MenuItem { Header = season.Name, IsChecked = season.Id == _view.Season };
                entry.Click += async (_, _) =>
                {
                    if (season.Id != _view.Season && !ct.IsCancellationRequested)
                        await NavigateAsync(new View(Shelf.Episodes, season.Name, owner.Page.Id, season.Id), false);
                };
                menu.Items.Add(entry);
            }
            var all = new MenuItem { Header = "查看全部季" };
            all.Click += GoBack;
            menu.Items.Add(all);
            menu.IsOpen = true;
        }
        catch (Exception ex) { if (!ct.IsCancellationRequested) ShowError(ex); }
        finally { PickSeason.IsEnabled = true; }
    }
}
